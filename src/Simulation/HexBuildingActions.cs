using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class HexBuildingActions
{
    private static string ReservationId(string actionId, string resource) => resource == "spirit-stone"
        ? actionId + ":building-funds" : actionId + ":building-material:" + resource;
    private static IEnumerable<(string Resource, long Amount)> Costs(BuildingDefinition definition)
    {
        yield return ("spirit-stone", definition.Cost);
        if (definition.Materials is not { } materials) yield break;
        foreach (var (resource, amount) in materials.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            yield return (resource, amount);
    }
    private static bool Tracked(WorldState w, string actionId) => w.Time?.ActionRuntime?.Actions.ContainsKey(actionId) == true;

    internal static bool Handles(ActionKind kind) => kind is ActionKind.ConstructBuilding or ActionKind.CancelBuilding;
    internal static bool HasService(WorldState w, string actorId, string service)
    {
        if (w.HexMap is not { } map) return false;
        var actor = w.Characters.Single(c => c.Id == actorId);
        return map.Buildings.Any(b => b.Status == BuildingStatus.Complete && b.OrganizationId == actor.OrganizationId &&
            b.Coord == HexNavigation.Position(map, actor) && map.BuildingDefinitions.Any(d => d.Id == b.DefinitionId && d.Service == service));
    }
    private static bool Owns(WorldState w, HexBuilding b) => w.HexMap!.Tiles.Any(t => t.Coord == b.Coord && t.LocalOrganizationId == b.OrganizationId);
    internal static HexBuilding? CompletedMine(WorldState w, ActionIntent intent) =>
        intent.Kind == ActionKind.Gather && intent.ResourceId == "mineral" && w.HexMap is { } map
            ? map.Buildings.SingleOrDefault(b => b.Id == intent.TargetId && b.Status == BuildingStatus.Complete &&
                map.BuildingDefinitions.Any(d => d.Id == b.DefinitionId && d.Service == "mine"))
            : null;

    internal static bool CanMine(WorldState w, ActionIntent intent)
    {
        if (CompletedMine(w, intent) is not { } mine)
            return false;
        var actor = w.Characters.Single(c => c.Id == intent.ActorId);
        return mine.OrganizationId == actor.OrganizationId && actor.HexPosition == mine.Coord && Owns(w, mine);
    }
    internal static string? Validate(WorldState w, ActionIntent i)
    {
        var map = w.HexMap; var actor = w.Characters.Single(c => c.Id == i.ActorId);
        var org = w.Organizations.SingleOrDefault(o => o.Id == i.OrganizationId);
        if (map is null || org is null || org.LeaderId != actor.Id || actor.OrganizationId != org.Id || actor.RegionId != org.RegionId ||
            i.ResourceId != "spirit-stone" || i.DurationTicks != 0) return "須由所屬組織首領操作，並使用組織錢財";
        if (i.Kind == ActionKind.CancelBuilding)
        {
            var building = map.Buildings.SingleOrDefault(b => b.Id == i.TargetId && b.OrganizationId == org.Id);
            return i.Quantity == 1 && i.MissionId is null && building is not null && building.Status is BuildingStatus.Constructing or BuildingStatus.Suspended &&
                Costs(map.BuildingDefinitions.Single(d => d.Id == building.DefinitionId))
                    .All(cost => InventoryCapacity.CanReceive(w, org.Id, cost.Resource, cost.Amount))
                ? null : "僅可取消尚未完工的己方建築，且組織須能收回退款";
        }
        var def = map.BuildingDefinitions.SingleOrDefault(d => d.Id == i.MissionId);
        if (def is null || def.Kind != org.Kind || i.Quantity != def.Cost || HexNavigation.Resolve(map, i.TargetId) is not { } coord ||
            !map.Tiles.Any(t => t.Coord == coord && t.LocalOrganizationId == org.Id && HexNavigation.Passable(t)) ||
            map.Buildings.Any(b => b.Coord == coord && b.Status != BuildingStatus.Cancelled) ||
            map.ConstructionOffers is { } offers && offers.Any(o=>o.Offer.Blueprint.Worksite==coord) &&
                !offers.Any(o=>o.Offer.Blueprint.Id==i.Id) ||
            w.Scheduled.Any(t => t.Intent.ActorId == actor.Id) || def.Ticks > long.MaxValue - w.Clock.Tick ||
            Costs(def).Any(cost => Inventory.Balance(w, org.Id, cost.Resource) < cost.Amount) ||
            def.Materials is { Count: > 0 } && (w.Time?.ActionRuntime is null || !WorldPeriodEvents.Enabled(w)))
            return "建築類型、領地或槽位不符，或角色忙碌／組織建材不足";
        if (map.ConstructionOffers?.SingleOrDefault(o => o.Offer.Blueprint.Id == i.Id) is { } offer)
        {
            var blueprint = offer.Offer.Blueprint;
            if (map.LocalSites?.SingleOrDefault(s => s.SiteId == offer.SiteId) is not { } layout ||
                !map.Sites.Any(s => s.Id == offer.SiteId && s.OrganizationId == org.Id) ||
                blueprint.DefinitionId != def.Id || blueprint.Worksite != coord)
                return "施工指令與已保存藍圖不符";
            if (new LocalConstruction(w, layout).Preview(w, blueprint) is { } error) return error;
        }
        return null;
    }
    internal static void Execute(WorldState w, ActionIntent i)
    {
        var map = w.HexMap!;
        if (i.Kind == ActionKind.CancelBuilding)
        {
            int index = map.Buildings.FindIndex(b => b.Id == i.TargetId);
            var b = map.Buildings[index]; var d = map.BuildingDefinitions.Single(d => d.Id == b.DefinitionId);
            var original = w.Scheduled.SingleOrDefault(t => t.Intent.Id == b.IntentId)?.Intent ??
                new ActionIntent(b.IntentId!, i.ActorId, b.Coord.ToString(), "spirit-stone", d.Cost, 0, i.Source, ActionKind.ConstructBuilding);
            if (Tracked(w, b.IntentId!))
            {
                ActionLifecycle.RequireRunning(w, b.IntentId!);
                foreach (var (resource, amount) in Costs(d))
                    ReservationService.Settle(w, ReservationId(b.IntentId!, resource), amount, false, b.OrganizationId, "BuildingRefund");
                ActionLifecycle.Finish(w, b.IntentId!, ActionPhase.Cancelled, "建造取消，原預留全額退回");
            }
            else ActionExecutor.Transfer(w, original, ActionExecutor.Escrow(b.IntentId!), b.OrganizationId, "BuildingRefund");
            w.Scheduled.RemoveAll(t => t.Intent.Id == b.IntentId);
            map.Buildings[index] = b with { Status = BuildingStatus.Cancelled };
            ActionExecutor.Emit(w, i.Id, "BuildingCancelled", b.Id); return;
        }
        var definition = map.BuildingDefinitions.Single(d => d.Id == i.MissionId);
        var coord = HexNavigation.Resolve(map, i.TargetId)!.Value;
        if (Tracked(w, i.Id))
            foreach (var (resource, amount) in Costs(definition))
                ReservationService.Reserve(w, i with { ResourceId = resource, Quantity = amount }, ReservationId(i.Id, resource),
                    i.OrganizationId!, ActionExecutor.Escrow(i.Id), "BuildingReserved");
        else ActionExecutor.Transfer(w, i, i.OrganizationId!, ActionExecutor.Escrow(i.Id), "BuildingReserved");
        long due = checked(w.Clock.Tick + definition.Ticks);
        map.Buildings.Add(new(i.Id, definition.Id, i.OrganizationId!, coord, BuildingStatus.Constructing, due, i.Id));
        if (map.ConstructionOffers?.SingleOrDefault(o => o.Offer.Blueprint.Id == i.Id) is { } offer)
        {
            int layoutIndex = map.LocalSites!.FindIndex(site => site.SiteId == offer.SiteId);
            var local = new LocalConstruction(w, map.LocalSites[layoutIndex]);
            if (!local.Register(w, offer.Offer.Blueprint))
                throw new InvalidOperationException("Accepted blueprint could not be registered.");
            map.LocalSites[layoutIndex] = local.Snapshot();
            map.ConstructionOffers.Remove(offer);
        }
        w.Scheduled.Add(new(w.NextSequence++, due, i));
        ActionExecutor.Emit(w, i.Id, "BuildingStarted", definition.Name);
    }
    internal static void Complete(WorldState w, ActionIntent i)
    {
        var map = w.HexMap!; int index = map.Buildings.FindIndex(b => b.Id == i.Id); var b = map.Buildings[index];
        if (Tracked(w, i.Id)) ActionLifecycle.RequireRunning(w, i.Id);
        if (!Owns(w, b))
        {
            map.Buildings[index] = b with { Status = BuildingStatus.Suspended };
            // Keep the reservation represented by a future task until cancellation.
            w.Scheduled.Add(new(w.NextSequence++, checked(w.Clock.Tick + 1), i));
            ActionExecutor.Emit(w, i.Id, "BuildingSuspended", "Territory unavailable"); return;
        }
        if (Tracked(w, i.Id))
        {
            var definition = map.BuildingDefinitions.Single(d => d.Id == b.DefinitionId);
            foreach (var (resource, amount) in Costs(definition))
                ReservationService.Settle(w, ReservationId(i.Id, resource), amount, true, "consumed", "BuildingConsumed");
            ActionLifecycle.Checkpoint(w, i.Id);
            ActionLifecycle.Finish(w, i.Id, ActionPhase.Completed, "建造完成");
        }
        else ActionExecutor.Transfer(w, i, ActionExecutor.Escrow(i.Id), "consumed", "BuildingConsumed");
        map.Buildings[index] = b with { Status = BuildingStatus.Complete,DueTick=w.Time?.IndependentScheduledEvents==true?w.Clock.Tick:b.DueTick };
        ActionExecutor.Emit(w, i.Id, "BuildingCompleted", b.DefinitionId);
    }
    internal static void ValidateWorld(WorldState w)
    {
        var map = w.HexMap!;
        if (map.BuildingDefinitions.Select(d => d.Id).Distinct().Count() != map.BuildingDefinitions.Count ||
            map.BuildingDefinitions.Any(d => string.IsNullOrWhiteSpace(d.Id) || string.IsNullOrWhiteSpace(d.Name) || !Enum.IsDefined(d.Kind) || d.Cost <= 0 || d.Ticks <= 0 || d.Ticks > 100000 || d.Service is not ("grove" or "alchemy" or "mine")))
            throw new InvalidDataException("Invalid building definitions");
        if (map.BuildingDefinitions.Any(d => d.Materials?.Any(m => m.Value <= 0 || m.Key == "spirit-stone" ||
            !w.Items.Any(item => item.Id == m.Key && item.Category == "material")) == true))
            throw new InvalidDataException("Invalid construction materials.");
        if (map.Buildings.Select(b => b.Id).Distinct().Count() != map.Buildings.Count ||
            map.Buildings.Where(b => b.Status != BuildingStatus.Cancelled).Select(b => b.Coord).Distinct().Count() != map.Buildings.Count(b => b.Status != BuildingStatus.Cancelled))
            throw new InvalidDataException("Duplicate building or slot");
        foreach (var b in map.Buildings)
        {
            var d = map.BuildingDefinitions.SingleOrDefault(d => d.Id == b.DefinitionId);
            if (d is null || !Enum.IsDefined(b.Status) || !w.Organizations.Any(o => o.Id == b.OrganizationId && o.Kind == d.Kind) ||
                !map.Tiles.Any(t => t.Coord == b.Coord && HexNavigation.Passable(t))) throw new InvalidDataException("Invalid hex building");
            if (b.IntentId is null)
            {
                if (b.Status != BuildingStatus.Complete || b.DueTick != 0 || !Owns(w, b)) throw new InvalidDataException("Invalid initial building");
                continue;
            }
            var entries = w.Ledger.Where(e => e.ActionId == b.IntentId).ToArray();
            var costs = Costs(d).ToArray();
            string escrow = ActionExecutor.Escrow(b.IntentId);
            if (!w.ProcessedIntentIds.Contains(b.IntentId) || entries.Count(e => e.Reason == "BuildingReserved") != costs.Length ||
                costs.Any(cost => entries.Count(e => e.From == b.OrganizationId && e.To == escrow &&
                    e.ResourceId == cost.Resource && e.Quantity == cost.Amount && e.Reason == "BuildingReserved") != 1))
                throw new InvalidDataException("Missing building payment");
            bool pending = b.Status is BuildingStatus.Constructing or BuildingStatus.Suspended;
            if (Tracked(w, b.IntentId) && costs.Any(cost =>
                !w.Time!.ActionRuntime!.Reservations.TryGetValue(ReservationId(b.IntentId, cost.Resource), out var reservation) ||
                reservation.ActionId != b.IntentId || reservation.OwnerId != b.OrganizationId || reservation.Account != escrow ||
                reservation.ResourceId != cost.Resource || reservation.Amount != cost.Amount ||
                pending && reservation.Remaining != cost.Amount ||
                b.Status == BuildingStatus.Complete && reservation.Consumed != cost.Amount ||
                b.Status == BuildingStatus.Cancelled && reservation.Released != cost.Amount))
                throw new InvalidDataException("Invalid tracked construction materials.");
            var tasks = w.Scheduled.Where(t => t.Intent.Id == b.IntentId).ToArray();
            if (costs.Any(cost => Inventory.Balance(w, escrow, cost.Resource) != (pending ? cost.Amount : 0)) ||
                tasks.Length != (pending ? 1 : 0) || pending &&
                (tasks[0].Intent.Kind != ActionKind.ConstructBuilding || tasks[0].Intent.MissionId != d.Id || tasks[0].Intent.OrganizationId != b.OrganizationId || tasks[0].Intent.Quantity != d.Cost || tasks[0].Intent.ResourceId != "spirit-stone" ||
                HexNavigation.Resolve(map, tasks[0].Intent.TargetId) != b.Coord || tasks[0].Intent.DurationTicks != 0 || b.Status == BuildingStatus.Constructing && tasks[0].DueTick != b.DueTick))
                throw new InvalidDataException("Invalid building reservation");
            string? settlement = b.Status == BuildingStatus.Complete ? "BuildingConsumed" :
                b.Status == BuildingStatus.Cancelled ? "BuildingRefund" : null;
            string destination = b.Status == BuildingStatus.Complete ? "consumed" : b.OrganizationId;
            if (b.Status == BuildingStatus.Complete && b.DueTick > w.Clock.Tick ||
                settlement is not null && (entries.Count(e => e.Reason == settlement) != costs.Length ||
                    costs.Any(cost => entries.Count(e => e.From == escrow && e.To == destination &&
                        e.ResourceId == cost.Resource && e.Quantity == cost.Amount && e.Reason == settlement) != 1)))
                throw new InvalidDataException("Invalid construction settlement");
        }
        if (w.Scheduled.Any(t => t.Intent.Kind == ActionKind.ConstructBuilding && !map.Buildings.Any(b => b.IntentId == t.Intent.Id && b.Status is BuildingStatus.Constructing or BuildingStatus.Suspended)))
            throw new InvalidDataException("Orphaned construction task");
    }
}
