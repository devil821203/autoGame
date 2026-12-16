using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoOrganizationFounding
{
    internal const string Fee = "OrganizationFoundingPayment";
    private static readonly (OrganizationKind Kind, SiteKind Site, string Name)[] Templates =
    [
        (OrganizationKind.Sect, SiteKind.Sect, "宗門"),
        (OrganizationKind.MerchantGuild, SiteKind.MerchantGuild, "商會"),
        (OrganizationKind.Gang, SiteKind.Gang, "幫派"),
        (OrganizationKind.School, SiteKind.School, "門派"),
        (OrganizationKind.Stronghold, SiteKind.Stronghold, "山寨"),
        (OrganizationKind.Clan, SiteKind.Clan, "世家")
    ];

    public static IEnumerable<(OrganizationKind Kind, string Name)> Choices => Templates.Select(item => (item.Kind, item.Name));

    public static bool CanOffer(WorldState world, HexCoord selection) =>
        world.DemoAttributes is not null && world.OrganizationSiteRules is not null &&
        world.Characters.FirstOrDefault(actor => actor.Id == world.ControlledCharacterId) is
            { OrganizationId: null, Health: > 0, Hostile: false, HexPosition: { } position } && position == selection &&
        world.HexMap?.Tiles.Any(tile => tile.Coord == selection && tile.LocalOrganizationId is null &&
            tile.PlaceId is null && tile.Settlement is null && HexNavigation.Passable(tile)) == true;

    public static string? Validate(WorldState world, string actorId, HexCoord position, OrganizationKind kind, string? name,
        string? surname = null, IReadOnlyList<string>? creedIds = null)
    {
        if (world.DemoAttributes is null || world.HexMap is not { NodeHistory: not null } map ||
            world.OrganizationSiteRules is not { } rules || !Templates.Any(item => item.Kind == kind))
            return "此組織模板尚無法在獨立據點創立。";
        var actor = world.Characters.FirstOrDefault(item => item.Id == actorId);
        if (actor is not { OrganizationId: null, Position: OrganizationPosition.None, Health: > 0,
                Hostile: false, MonsterKind: MonsterKind.None, SeverelyInjured: false } ||
            DemoNaturalDeath.IsDead(actor) || !SceneSites.IsAt(map, actor, position) ||
            !BoardTechniques.CanReconfigure(world, actorId) || world.Scheduled.Any(task => task.Intent.ActorId == actorId) ||
            world.MortalTrainingWork.Any(task => task.Intent.ActorId == actorId) ||
            world.LifeSystem?.Work.Any(task => task.Intent.ActorId == actorId || task.Service?.ClientId == actorId) == true)
            return "創立者須為可行動、無現任任職的當地人物。";
        if (kind == OrganizationKind.Sect && actor.MortalCultivation is null or { Stage: CultivationStage.Mortal })
            return "創立宗門須先完成首次突破。";
        if (kind == OrganizationKind.Clan && (!DemoClanLineage.ValidSurname(surname) ||
            world.ClanPeople?.Any(person => person.CharacterId == actorId) == true))
            return "須指定家姓，且創立者目前沒有已登記的世家族籍。";
        if (creedIds is { Count: > 0 })
        {
            if (world.DemoCreeds is not { } catalog) return "此存檔未啟用組織信條。";
            if (catalog.SelectionError(kind, creedIds, actor.Reputation) is { } creedError) return creedError;
        }
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 32 || name.Any(char.IsControl))
            return "請輸入 1 至 32 字的組織名稱。";
        if (map.Tiles.FirstOrDefault(tile => tile.Coord == position) is not { LocalOrganizationId: null, PlaceId: null, Settlement: null } land ||
            !HexNavigation.Passable(land) || !SceneSites.AllowsIndependentCenter(position, map.Sites.Select(site => site.Anchor)) ||
            world.Settlements.Any(settlement => settlement.Territory.Contains(position)) ||
            map.Buildings.Any(building => building.Coord == position && building.Status != BuildingStatus.Cancelled))
            return "須使用無主可通行地塊，距獨立據點中心至少三格，且無其他合法用地。";
        return Inventory.Balance(world, actorId, "spirit-stone") < rules.ConstructionStones ||
            Inventory.Balance(world, actorId, "wood") < rules.ConstructionWood
            ? $"創立須備妥 {rules.ConstructionStones} 錢財與 {rules.ConstructionWood} 木材。" : null;
    }

    internal static void Apply(WorldState world, string actorId, HexCoord position, OrganizationKind kind, string name, string? surname,
        IReadOnlyList<string>? creedIds)
    {
        var map = world.HexMap!;
        var rules = world.OrganizationSiteRules!;
        var template = Templates.Single(item => item.Kind == kind);
        string action = "organization-founded:" + world.NextSequence;
        string owner = "organization:" + world.NextSequence;
        string siteId = "site:" + owner;
        string region = RegionGeometry.At(map, position)!.Id;
        var receipt = new OrganizationFoundingReceipt(action, actorId, siteId, position, world.Clock.Tick);
        var clan = kind == OrganizationKind.Clan ? new DemoClanIdentity("family:" + owner, surname!.Trim()) : null;
        world.Organizations.Add(new(owner, name.Trim(), actorId, region, kind)
        {
            Founding = receipt, ClanIdentity = clan, CreedIds = creedIds is { Count: > 0 } ? creedIds.ToArray() : null
        });
        if (clan is not null) DemoClanLineage.CreateRoot(world, clan, actorId);
        int index = world.Characters.FindIndex(actor => actor.Id == actorId);
        world.Characters[index] = world.Characters[index] with { OrganizationId = owner, Position = OrganizationPosition.Leader };
        int tileIndex = map.Tiles.FindIndex(tile => tile.Coord == position);
        map.Tiles[tileIndex] = map.Tiles[tileIndex] with { LocalOrganizationId = owner };
        var headquarters = rules.Sites.Single(item => item.Kind == OrganizationSiteKind.Headquarters);
        var slots = Enumerable.Range(1, Math.Min(24, headquarters.BaseBuildingCapacity))
            .Select(number => new SiteSlot(number.ToString(System.Globalization.CultureInfo.InvariantCulture), rules.InitialLevel)).ToList();
        map.Sites.Add(new(siteId, name.Trim(), template.Site, position, template.Name + "總舵", rules.InitialLevel, slots, owner));
        var nodes = new HexWorldNodes(map.NodeHistory);
        if (!nodes.RegisterSite(world, siteId, action)) throw new InvalidOperationException("The validated foundation could not register its site.");
        foreach (var (item, count) in new[] { ("spirit-stone", rules.ConstructionStones), ("wood", rules.ConstructionWood) })
            world.Ledger.Add(new(world.NextSequence++, world.Clock.Tick, action, actorId, "consumed", item, count, Fee));
        ActionExecutor.Emit(world, action, "OrganizationFounded", owner);
        EventDecisions.OrganizationChanged(world, owner);
    }

    internal static IReadOnlySet<string> ValidateHistory(WorldState world, Func<ILookup<string, LedgerEntry>> ledgerByAction)
    {
        var founders = world.Organizations.Where(org => org.Founding is not null).ToArray();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (founders.Length == 0) return ids;
        if (world.OrganizationSiteRules is not { } rules || world.HexMap?.NodeHistory is not { } nodes)
            throw new InvalidDataException("Organization founding lacks its site rules.");
        foreach (var org in founders)
        {
            var receipt = org.Founding!;
            var node = nodes.SingleOrDefault(item => item.Id == receipt.SiteId);
            var payments = ledgerByAction()[receipt.ActionId];
            if (!ids.Add(receipt.ActionId) || !Templates.Any(item => item.Kind == org.Kind) || !world.Characters.Any(actor => actor.Id == receipt.FounderId) ||
                node is not { Kind: HexWorldNodeKind.OrganizationSite } || node.OwnerId != org.Id || node.Anchor != receipt.Position ||
                node.CreatedAt != receipt.Tick || node.CreationEvent != receipt.ActionId ||
                payments.Count() != 2 || !Paid("wood", rules.ConstructionWood) || !Paid("spirit-stone", rules.ConstructionStones))
                throw new InvalidDataException("Organization founding lacks a paid, registered original site.");

            bool Paid(string item, long count) => payments.Any(entry => entry.From == receipt.FounderId && entry.To == "consumed" &&
                entry.ResourceId == item && entry.Quantity == count && entry.Tick == receipt.Tick && entry.Reason == Fee);
        }
        return ids;
    }
}
