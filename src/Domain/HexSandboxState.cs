namespace Cultivation.Domain;

public sealed record MonsterPopulation(string Id, string Species, HexCoord Cell, long Count, long Capacity);
public sealed record EliteMonster(string Id, string Species, HexCoord Cell, long Health);
public sealed record PopulationCombat(string PopulationId, long Count);
public sealed record HexEcologySnapshot(IReadOnlyList<MonsterPopulation> Populations,
    IReadOnlyList<EliteMonster> Individuals, IReadOnlyDictionary<string, PopulationCombat> ActiveCombat,
    IReadOnlyList<string> ResolvedCombat);

public enum HexWorldNodeKind { MonsterDen, OrganizationSite }
public sealed record HexWorldNode(string Id, HexWorldNodeKind Kind, HexCoord Anchor, string SourceId,
    string? OwnerId, long CreatedAt, string CreationEvent, long? ClosedAt = null, string? ClosureEvent = null);

public readonly record struct LocalCell(int X, int Y);
public sealed record LocalBlueprint(string Id, string DefinitionId, HexCoord Worksite, LocalCell Entry,
    IReadOnlyList<LocalCell> Footprint);
public sealed record LocalConstructionSnapshot(string SiteId, LocalCell Entrance,
    IReadOnlyList<LocalCell> Walkable, IReadOnlyList<LocalBlueprint> Blueprints);
public sealed record LocalConstructionOffer(LocalBlueprint Blueprint, double ExpectedBenefit);
public sealed record SiteConstructionOffer(string SiteId, LocalConstructionOffer Offer);
