using Cultivation.Domain;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Cultivation.Simulation;

public sealed record IntelligenceOffer(int Version, IntelligenceField Field, long ObservedAt, long Price,
    bool AlreadyKnown, IntelligenceObservation? PublicDetails);
public sealed record IntelligenceReport(int Version, IntelligenceField Field, HexCoord Cell, long ObservedAt, long Reward,
    bool UpdatesTownRecord);

public static partial class ExplorationIntelligence
{
    public const int PlayerSight = 3;
    internal const string ReportPayment = "IntelligenceReportReward";
    internal const string PurchasePayment = "IntelligencePurchase";
    private static readonly ConditionalWeakTable<List<HexTile>, TileSightIndex> SightIndexes = new();

    public static void Enable(WorldState world, GameConfiguration configuration)
    {
        if (world.ExplorationIntelligence is not null || world.HexMap is not { } map || world.Time?.DiscreteEvents is null)
            return;
        world.ExplorationIntelligence = new() { Policy = configuration.Read<IntelligencePolicy>(IntelligencePolicy.ConfigurationPath) };
        foreach (var center in world.Settlements)
        {
            if (map.Sites.FirstOrDefault(site => site.Id == center.SiteId) is not { } site) continue;
            var archive = Archive(world.ExplorationIntelligence, center.Id);
            var region = RegionGeometry.At(map, site.Anchor)?.Id;
            foreach (var tile in map.Tiles.Where(tile => tile.Coord.DistanceTo(site.Anchor) <= world.ExplorationIntelligence.Policy.TownSurveyRadius &&
                         RegionGeometry.At(map, tile.Coord)?.Id == region))
            {
                var observation = Geography(world, tile, center.OrganizationId);
                archive[Key(tile.Coord, IntelligenceField.Geography)] = observation.Id;
            }
        }
        var tiles = map.Tiles.ToDictionary(tile => tile.Coord);
        var visited = HexTravelKnowledge.PastArrivals(world).ToLookup(arrival => arrival.ActorId, arrival => arrival.Cell);
        foreach (var actor in world.Characters.Where(actor => actor.MonsterKind == MonsterKind.None))
        {
            var at = HexNavigation.Position(map, actor);
            ObserveGeography(world, actor.Id, visited[actor.Id].Distinct().Select(cell => tiles.GetValueOrDefault(cell)).OfType<HexTile>(),
                terrainOnly: true);
            var visible = actor.Id == world.ControlledCharacterId ? map.Tiles.Where(tile => tile.Coord.DistanceTo(at) <= PlayerSight) :
                at.Neighbors().Append(at).Select(cell => tiles.GetValueOrDefault(cell)).OfType<HexTile>();
            ObserveGeography(world, actor.Id, visible);
        }
    }

    public static long Now(WorldState world) => world.Time?.DiscreteEvents?.WorldTime ?? 0;
    private static string Key(HexCoord cell, IntelligenceField field) => $"{cell}/{field}";
    private static IntelligenceObservation? Find(ExplorationIntelligenceState state, int version) =>
        version > 0 && version <= state.Observations.Count ? state.Observations[version - 1] : null;

    public static IEnumerable<IntelligenceObservation> Known(WorldState world, string actorId, IntelligenceField field)
    {
        if (world.ExplorationIntelligence is not { } state || !state.People.TryGetValue(actorId, out var knowledge)) yield break;
        foreach (var reference in knowledge.Values)
            if (Find(state, reference.ObservationId) is { } observation && observation.Field == field) yield return observation;
    }

    public static IntelligenceObservation? Known(WorldState world, string actorId, HexCoord cell, IntelligenceField field) =>
        world.ExplorationIntelligence is { } state && Reference(world, actorId, cell, field) is { } reference
            ? Find(state, reference.ObservationId) : null;

    public static IntelligenceReference? Reference(WorldState world, string actorId, HexCoord cell, IntelligenceField field) =>
        world.ExplorationIntelligence is { } state && state.People.TryGetValue(actorId, out var knowledge)
            ? knowledge.GetValueOrDefault(Key(cell, field)) : null;

    public static bool IsStale(WorldState world, IntelligenceObservation observation) =>
        observation.Field != IntelligenceField.Geography &&
        Now(world) - observation.ObservedAt >= world.ExplorationIntelligence!.Policy.FreshnessSeconds;

    public static SettlementState? LocalCenter(WorldState world, CharacterState actor)
    {
        if (world.HexMap is not { } map || map.Journeys.Any(journey => journey.ActorId == actor.Id)) return null;
        var at = HexNavigation.Position(map, actor);
        return world.Settlements.FirstOrDefault(settlement => map.Sites.Any(site => site.Id == settlement.SiteId && site.Anchor == at));
    }

    public static HexCoord? CommissionTarget(WorldState world, string centerId)
    {
        if (world.ExplorationIntelligence is not { } state ||
            world.Settlements.FirstOrDefault(center => center.Id == centerId) is not { } center ||
            SettlementDailyEconomy.Available(world, center, center.OrganizationId, "spirit-stone") < state.Policy.ReportReward)
            return null;
        var path = CommissionPath(world, centerId);
        return path.Count == 0 ? null : path[^1];
    }

    private static List<HexCoord> CommissionPath(WorldState world, string centerId)
    {
        if (world.ExplorationIntelligence is not { } state || !state.Centers.TryGetValue(centerId, out var archive) ||
            world.Settlements.FirstOrDefault(center => center.Id == centerId) is not { } center ||
            world.HexMap?.Sites.FirstOrDefault(site => site.Id == center.SiteId) is not { } site) return [];
        var geography = archive.Values.Select(id => Find(state, id)).OfType<IntelligenceObservation>()
            .Where(fact => fact.Field == IntelligenceField.Geography).ToArray();
        var passable = geography.Where(fact => CanWalk(fact.Geography)).Select(fact => fact.Cell).ToHashSet();
        var tree = RouteTree(site.Anchor, passable);
        bool NeedsSurvey(HexCoord cell, IntelligenceField field) =>
            !archive.TryGetValue(Key(cell, field), out int id) || IsStale(world, state.Observations[id - 1]);
        var destination = geography
            .Where(fact => fact.Geography is { Terrain: not (HexTerrain.Ocean or HexTerrain.Lake), Mountain: false, SiteName: null } &&
                fact.Cell != site.Anchor && tree.ContainsKey(fact.Cell) && NeedsSurvey(fact.Cell, IntelligenceField.Food) &&
                NeedsSurvey(fact.Cell, IntelligenceField.Herbs) && NeedsSurvey(fact.Cell, IntelligenceField.Wildlife))
            .OrderBy(fact => fact.Geography!.HasLandmark).ThenByDescending(fact => fact.Geography!.Forest)
            .ThenBy(fact => fact.Cell.DistanceTo(site.Anchor))
            .ThenBy(fact => fact.Cell.Q).ThenBy(fact => fact.Cell.R).FirstOrDefault();
        if (destination is null) return [];
        return Path(site.Anchor, destination.Cell, tree);
    }

    private static List<HexCoord> Path(HexCoord origin, HexCoord destination, IReadOnlyDictionary<HexCoord, HexCoord> previous)
    {
        if (!previous.ContainsKey(destination)) return [];
        var path = new List<HexCoord>();
        for (var step = destination; step != origin; step = previous[step]) path.Add(step);
        path.Reverse();
        return path;
    }

    private static bool CanWalk(ObservedGeography? geography) => geography is { Mountain: false, Terrain: not (HexTerrain.Ocean or HexTerrain.Lake) };
    private static bool CommissionField(IntelligenceField field) =>
        field is IntelligenceField.Food or IntelligenceField.Herbs or IntelligenceField.Wildlife;

    private static Dictionary<HexCoord, HexCoord> RouteTree(HexCoord origin, IReadOnlySet<HexCoord> passable,
        Func<HexCoord, HexCoord, bool>? allows = null, Dictionary<HexCoord, int>? distances = null)
    {
        var previous = new Dictionary<HexCoord, HexCoord> { [origin] = origin };
        distances?.Add(origin, 0);
        var todo = new Queue<HexCoord>();
        todo.Enqueue(origin);
        while (todo.TryDequeue(out var from))
            foreach (var neighbor in from.Neighbors())
                if (passable.Contains(neighbor) && !previous.ContainsKey(neighbor) &&
                    (allows is null || allows(from, neighbor)))
                {
                    previous.Add(neighbor, from);
                    if (distances is not null) distances.Add(neighbor, distances[from] + 1);
                    todo.Enqueue(neighbor);
                }
        return previous;
    }

    public static IReadOnlyList<IntelligenceOffer> Catalog(WorldState world, CharacterState actor, string centerId)
    {
        if (world.ExplorationIntelligence is not { } state || LocalCenter(world, actor)?.Id != centerId ||
            !state.Centers.TryGetValue(centerId, out var archive)) return [];
        return archive.Values.Select(id => state.Observations[id - 1]).OrderBy(fact => fact.Id)
            .Select(fact => new IntelligenceOffer(fact.Id, fact.Field, fact.ObservedAt, Price(state, fact),
                !AddsKnowledge(world, actor.Id, fact), fact.Field == IntelligenceField.Geography ? fact : null)).ToArray();
    }

    public static IReadOnlyList<IntelligenceReport> Reports(WorldState world, CharacterState actor, string centerId)
    {
        if (world.ExplorationIntelligence is not { } state || LocalCenter(world, actor)?.Id != centerId ||
            !state.People.TryGetValue(actor.Id, out var known)) return [];
        return known.Values.Where(reference => reference.Source == IntelligenceSource.Direct)
            .Select(reference => state.Observations[reference.ObservationId - 1])
            .Where(fact => CanReport(world, state, actor.Id, centerId, fact))
            .OrderBy(fact => fact.Id).Select(fact => new IntelligenceReport(fact.Id, fact.Field, fact.Cell, fact.ObservedAt,
                state.Policy.ReportReward, state.Centers.GetValueOrDefault(centerId)?.ContainsKey(Key(fact.Cell, fact.Field)) == true)).ToArray();
    }

    private static int Price(ExplorationIntelligenceState state, IntelligenceObservation fact) =>
        fact.Field == IntelligenceField.Geography ? 0 : state.Policy.DetailPrice;

    private static bool AddsKnowledge(WorldState world, string actorId, IntelligenceObservation fact) =>
        Known(world, actorId, fact.Cell, fact.Field) is not { } existing || existing.Id != fact.Id &&
        (existing.ObservedAt < fact.ObservedAt || existing.ObservedAt == fact.ObservedAt && existing.Id < fact.Id) &&
        (fact.Field == IntelligenceField.Geography ? existing.Geography != fact.Geography :
            existing.Amount != fact.Amount || existing.SmallGame != fact.SmallGame || existing.Wolves != fact.Wolves ||
            existing.Bandits != fact.Bandits || IsStale(world, existing));

    private static bool CanReport(WorldState world, ExplorationIntelligenceState state, string actorId, string centerId,
        IntelligenceObservation fact)
    {
        if (fact.Observer != actorId || fact.Field == IntelligenceField.Geography || IsStale(world, fact) ||
            Known(world, actorId, fact.Cell, fact.Field)?.Id != fact.Id ||
            state.Receipts.Any(receipt => receipt.Report && receipt.ObservationId == fact.Id)) return false;
        return !state.Centers.TryGetValue(centerId, out var archive) || !archive.TryGetValue(Key(fact.Cell, fact.Field), out int id) ||
            state.Observations[id - 1] is { } prior && prior.ObservedAt < fact.ObservedAt &&
            (prior.Amount != fact.Amount || prior.SmallGame != fact.SmallGame || prior.Wolves != fact.Wolves ||
                prior.Bandits != fact.Bandits || IsStale(world, prior));
    }

    internal static void ObserveArrival(WorldState world, CharacterState actor)
    {
        if (world.ExplorationIntelligence is null || world.HexMap is not { } map || actor.MonsterKind != MonsterKind.None) return;
        var at = HexNavigation.Position(map, actor);
        int radius = actor.Id == world.ControlledCharacterId ? PlayerSight : 1;
        ObserveGeography(world, actor.Id, VisibleTiles(map.Tiles, at, radius));
        if (RegionGeometry.At(map, at)?.Resource == at && world.ExplorationIntelligence is { } state)
        {
            int amount = HerbsAt(world, at);
            if (Known(world, actor.Id, at, IntelligenceField.Herbs) is not { } known || known.Amount != amount || IsStale(world, known))
                Remember(state, actor.Id, Add(state, new(state.Observations.Count + 1, at, IntelligenceField.Herbs,
                    Now(world), actor.Id, Amount: amount)), Now(world), IntelligenceSource.Direct);
        }
    }

    private static IEnumerable<HexTile> VisibleTiles(List<HexTile> tiles, HexCoord at, int radius)
    {
        var positions = PublishedPositions(tiles);
        var sight = new List<int>();
        for (long q = (long)at.Q - radius; q <= (long)at.Q + radius; q++)
            for (long r = (long)at.R - radius; r <= (long)at.R + radius; r++)
            {
                if (q is < int.MinValue or > int.MaxValue || r is < int.MinValue or > int.MaxValue) continue;
                var candidate = new HexCoord((int)q, (int)r);
                if (candidate.DistanceTo(at) <= radius && positions.TryGetValue(candidate, out int index)) sight.Add(index);
            }
        sight.Sort();
        return sight.Select(index => tiles[index]);
    }

    internal static IReadOnlyDictionary<HexCoord, int> PublishedPositions(List<HexTile> tiles)
    {
        var index = SightIndexes.GetValue(tiles, static source => new(source));
        index.IncludePublishedTiles(tiles);
        return index.ByCell;
    }

    private sealed class TileSightIndex
    {
        public Dictionary<HexCoord, int> ByCell { get; }

        public TileSightIndex(List<HexTile> tiles)
        {
            ByCell = new(tiles.Count);
            IncludePublishedTiles(tiles);
        }

        public void IncludePublishedTiles(List<HexTile> tiles)
        {
            // Frontier publication appends tiles. Territory changes replace a tile at the same coordinate.
            for (int index = ByCell.Count; index < tiles.Count; index++) ByCell.Add(tiles[index].Coord, index);
        }
    }

    private static void ObserveGeography(WorldState world, string actorId, IEnumerable<HexTile> tiles, bool terrainOnly = false)
    {
        var state = world.ExplorationIntelligence!;
        var known = state.People.GetValueOrDefault(actorId);
        Dictionary<string, IntelligenceReference>? updated = null;
        foreach (var tile in tiles)
        {
            // Legacy arrivals record a visited coordinate but never captured its site or resources.
            var details = terrainOnly ? new ObservedGeography(tile.Terrain, tile.Mountain, tile.Forest, null, null) { TerrainOnly = true }
                : Describe(world.HexMap!, tile);
            string key = Key(tile.Coord, IntelligenceField.Geography);
            if (known is not null && known.TryGetValue(key, out var reference) && Find(state, reference.ObservationId)?.Geography == details)
                continue;
            updated ??= CopyKnowledge(known);
            updated[key] = new(Geography(world, tile, actorId, details).Id, Now(world), IntelligenceSource.Direct);
        }
        if (updated is not null) state.People[actorId] = updated;
    }

    private static ObservedGeography Describe(HexMapState map, HexTile tile)
    {
        var site = map.Sites.Where(site => site.Anchor == tile.Coord)
            .OrderByDescending(site => site.Kind is SiteKind.Town or SiteKind.City)
            .ThenByDescending(site => site.Kind == SiteKind.Village).ThenBy(site => site.Id, StringComparer.Ordinal).FirstOrDefault();
        return new(tile.Terrain, tile.Mountain, tile.Forest, site?.Name, site?.Kind, site?.Id)
        {
            HasLandmark = tile.PlaceId is not null || site is not null,
            HasRoad = RegionGeometry.HasRoad(map, tile),
            HerbGroveLandmark = tile.Forest && tile.PlaceId is { } place &&
                (place == "grove" || place.StartsWith("region:", StringComparison.Ordinal) && place.EndsWith(":grove", StringComparison.Ordinal)),
            HerbGroveTrail = IsOnHerbGroveTrail(map, tile)
        };
    }

    private static bool IsOnHerbGroveTrail(HexMapState map, HexTile tile)
    {
        if (!HexNavigation.Passable(tile) || RegionGeometry.At(map, tile.Coord) is not { } region) return false;
        // Regional generation clears a corridor in Q first, then R, between the existing town and grove.
        var cell = tile.Coord;
        return cell.R == region.Town.R && Between(cell.Q, region.Town.Q, region.Resource.Q) ||
            cell.Q == region.Resource.Q && Between(cell.R, region.Town.R, region.Resource.R);

        static bool Between(int value, int first, int last) => value >= Math.Min(first, last) && value <= Math.Max(first, last);
    }

    private static IntelligenceObservation Geography(WorldState world, HexTile tile, string observer, ObservedGeography? details = null)
    {
        var state = world.ExplorationIntelligence!;
        if (state.SharedGeography.Count == 0)
            foreach (var fact in state.Observations)
                if (fact.Field == IntelligenceField.Geography) state.SharedGeography[fact.Cell] = fact.Id;
        details ??= Describe(world.HexMap!, tile);
        if (state.SharedGeography.TryGetValue(tile.Coord, out int id) && Find(state, id) is { } existing && existing.Geography == details)
            return existing;
        var observation = Add(state, new(state.Observations.Count + 1, tile.Coord, IntelligenceField.Geography, Now(world), observer, details));
        state.SharedGeography[tile.Coord] = observation.Id;
        return observation;
    }

    private static IntelligenceObservation Add(ExplorationIntelligenceState state, IntelligenceObservation observation)
    {
        state.Observations.Add(observation);
        return observation;
    }

    private static Dictionary<string, int> Archive(ExplorationIntelligenceState state, string centerId)
    {
        var archive = state.Centers.TryGetValue(centerId, out var existing)
            ? new Dictionary<string, int>(existing, StringComparer.Ordinal) : new(StringComparer.Ordinal);
        state.Centers[centerId] = archive;
        return archive;
    }

    private static void Remember(ExplorationIntelligenceState state, string actorId, IntelligenceObservation observation, long time,
        IntelligenceSource source, string? centerId = null)
    {
        var known = CopyKnowledge(state.People.GetValueOrDefault(actorId));
        known[Key(observation.Cell, observation.Field)] = new(observation.Id, time, source, centerId);
        state.People[actorId] = known;
    }

    private static Dictionary<string, IntelligenceReference> CopyKnowledge(Dictionary<string, IntelligenceReference>? known) =>
        known is null ? new(StringComparer.Ordinal) : new(known, StringComparer.Ordinal);

    private static void GrantPublicRoute(WorldState world, ExplorationIntelligenceState state, string actor, string centerId,
        IEnumerable<HexCoord> path)
    {
        var archive = state.Centers[centerId];
        Dictionary<string, IntelligenceReference>? updated = null;
        long acquiredAt = Now(world);
        foreach (var cell in path)
        {
            string key = Key(cell, IntelligenceField.Geography);
            if (!archive.TryGetValue(key, out int id) || Find(state, id) is not { } geography ||
                !AddsKnowledge(world, actor, geography)) continue;
            updated ??= CopyKnowledge(state.People.GetValueOrDefault(actor));
            updated[key] = new(id, acquiredAt, IntelligenceSource.Public, centerId);
        }
        if (updated is not null) state.People[actor] = updated;
    }

    internal static void ValidateSnapshot(WorldState world, IReadOnlySet<string> actors, IReadOnlySet<string> processed)
    {
        if (world.ExplorationIntelligence is not { } state) return;
        if (world.Time?.DiscreteEvents is null || world.HexMap is null || state.Policy is not
            { FreshnessSeconds: > 0 and <= 31536000, ReportReward: > 0 and <= 100000, DetailPrice: > 0 and <= 100000, TownSurveyRadius: > 0 and <= 8 })
            throw new InvalidDataException($"{IntelligencePolicy.ConfigurationPath}: invalid intelligence policy or clock");
        long now = Now(world);
        var centers = world.Settlements.ToDictionary(center => center.Id, StringComparer.Ordinal);
        var owners = world.Organizations.Select(organization => organization.Id).ToHashSet(StringComparer.Ordinal);
        var cells = world.HexMap.Tiles.Select(tile => tile.Coord).ToHashSet();
        var surveys = world.Events.Where(entry => entry.Kind == "IntelligenceSurveyed").ToLookup(entry => entry.ActionId);
        for (int index = 0; index < state.Observations.Count; index++)
        {
            var fact = state.Observations[index];
            if (fact.Id != index + 1 || !Enum.IsDefined(fact.Field) || fact.ObservedAt < 0 || fact.ObservedAt > now ||
                !cells.Contains(fact.Cell) || fact.SmallGame is < 0 ||
                fact.SmallGame is not null && fact.Field is not (IntelligenceField.Food or IntelligenceField.Wildlife) ||
                BadWildlifeBreakdown(fact) ||
                (fact.Field == IntelligenceField.Geography ?
                    fact.Geography is null || fact.Geography is { HerbGroveLandmark: true } and ({ Forest: false } or { TerrainOnly: true }) ||
                    fact.Geography is { HerbGroveTrail: true, TerrainOnly: true } ||
                    fact.Amount is not null || fact.SurveyActionId is not null || !actors.Contains(fact.Observer) && !owners.Contains(fact.Observer) :
                    fact.Geography is not null || fact.Amount is not >= 0 || !actors.Contains(fact.Observer)))
                throw new InvalidDataException("Invalid intelligence observation");
            if (fact.SurveyActionId is { } proof && (!processed.Contains(proof) || surveys[proof].Count() != 1 ||
                surveys[proof].Single().Detail != $"{fact.Observer}:{fact.Cell}:{fact.Field}:{fact.Amount}"))
                throw new InvalidDataException("Missing direct survey evidence");
        }

        var purchases = state.Receipts.Where(receipt => !receipt.Report && receipt.Amount > 0)
            .Select(receipt => (receipt.ActorId, receipt.CenterId, receipt.ObservationId, receipt.SettledAt)).ToHashSet();
        foreach (var (actor, knowledge) in state.People)
        {
            if (!actors.Contains(actor)) throw new InvalidDataException("Unknown intelligence holder");
            foreach (var (key, reference) in knowledge)
                if (Find(state, reference.ObservationId) is not { } fact || key != Key(fact.Cell, fact.Field) ||
                    reference.AcquiredAt < fact.ObservedAt || reference.AcquiredAt > now || !Enum.IsDefined(reference.Source) ||
                    (reference.Source == IntelligenceSource.Direct ? reference.CenterId is not null ||
                        fact.Field != IntelligenceField.Geography && fact.Observer != actor :
                        reference.CenterId is null || !centers.ContainsKey(reference.CenterId)) ||
                    reference.Source == IntelligenceSource.Purchased &&
                    !purchases.Contains((actor, reference.CenterId!, reference.ObservationId, reference.AcquiredAt)))
                    throw new InvalidDataException("Invalid personal intelligence reference");
        }

        foreach (var (center, archive) in state.Centers)
            if (!centers.ContainsKey(center) || archive.Any(entry => Find(state, entry.Value) is not { } fact ||
                entry.Key != Key(fact.Cell, fact.Field))) throw new InvalidDataException("Invalid intelligence archive");
        foreach (var (actor, commission) in state.Commissions)
            if (!actors.Contains(actor) || !centers.ContainsKey(commission.CenterId) || !cells.Contains(commission.Target) ||
                commission.AcceptedAt < 0 || commission.AcceptedAt > now) throw new InvalidDataException("Invalid exploration commission");

        var payments = world.Ledger.Where(entry => entry.Reason is ReportPayment or PurchasePayment).ToLookup(entry => entry.ActionId);
        var actionIds = new HashSet<string>(StringComparer.Ordinal);
        var reported = new HashSet<int>();
        int paid = 0;
        foreach (var receipt in state.Receipts)
        {
            if (!actionIds.Add(receipt.ActionId) || !processed.Contains(receipt.ActionId) || !actors.Contains(receipt.ActorId) ||
                !centers.TryGetValue(receipt.CenterId, out var center) || Find(state, receipt.ObservationId) is not { } fact ||
                receipt.SettledAt < fact.ObservedAt || receipt.SettledAt > now ||
                (receipt.Report && (!reported.Add(fact.Id) || fact.Observer != receipt.ActorId || fact.Field == IntelligenceField.Geography)) ||
                (!receipt.Report && receipt.Commission) || receipt.Amount != (receipt.Report ? state.Policy.ReportReward : Price(state, fact)))
                throw new InvalidDataException("Invalid intelligence transaction");
            if (receipt.Amount > 0) paid++;
            var entries = payments[receipt.ActionId];
            if (entries.Count() != (receipt.Amount == 0 ? 0 : 1) || entries.Any(entry =>
                entry.ResourceId != "spirit-stone" || entry.Quantity != receipt.Amount ||
                entry.From != (receipt.Report ? center.OrganizationId : receipt.ActorId) ||
                entry.To != (receipt.Report ? receipt.ActorId : center.OrganizationId) ||
                entry.Reason != (receipt.Report ? ReportPayment : PurchasePayment)))
                throw new InvalidDataException("Intelligence receipt disagrees with the ledger");
        }
        if (payments.Count != paid) throw new InvalidDataException("Unbacked intelligence payment");
    }

    private static bool BadWildlifeBreakdown(IntelligenceObservation fact)
    {
        if (fact.Wolves is null && fact.Bandits is null) return false;
        return fact.Field != IntelligenceField.Wildlife || fact.Wolves is not >= 0 || fact.Bandits is not >= 0 ||
            (long)fact.Wolves.Value + fact.Bandits.Value > fact.Amount;
    }
}
