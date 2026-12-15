using System.Text.Json;
using Cultivation.Domain;

namespace Cultivation.Simulation;

public sealed record HexInfluence(string OrganizationId, long Value, long UpdatedAt);
public sealed record HexControl(string? OrganizationId, string Source, long UpdatedAt);
public sealed record HexControlTransfer(string Id, HexCoord Cell, string FromOrganizationId,
    string ToOrganizationId, string FromLeaderId, string ToLeaderId);

public sealed class HexTerritoryState
{
    public const int MaximumDistanceFromOriginalCenter = 3;
    private const string TransferEvent = "HexControlTransferred";
    private readonly Dictionary<(HexCoord Cell, string Organization), HexInfluence> influence = [];

    public IReadOnlyList<HexInfluence> InfluenceAt(HexCoord cell) => influence
        .Where(entry => entry.Key.Cell == cell).Select(entry => entry.Value)
        .OrderBy(entry => entry.OrganizationId, StringComparer.Ordinal).ToArray();

    public bool RecordInfluence(WorldState world, HexCoord cell, string organizationId, long value)
    {
        if (value < 0 || !world.Organizations.Any(o => o.Id == organizationId) ||
            world.HexMap?.Tiles.Any(t => t.Coord == cell) != true) return false;
        var key = (cell, organizationId);
        if (influence.TryGetValue(key, out var previous) && world.Clock.Tick < previous.UpdatedAt) return false;
        if (value == 0) influence.Remove(key);
        else influence[key] = new(organizationId, value, world.Clock.Tick);
        return true;
    }

    public static HexControl? ReadControl(WorldState world, HexCoord cell)
    {
        var tile = world.HexMap?.Tiles.SingleOrDefault(t => t.Coord == cell);
        if (tile is null) return null;
        var change = world.Events.LastOrDefault(e => e.Kind == TransferEvent &&
            JsonSerializer.Deserialize<HexControlTransfer>(e.Detail) is { } transfer &&
            transfer.Cell == cell && transfer.ToOrganizationId == tile.LocalOrganizationId);
        return change is null
            ? new(tile.LocalOrganizationId, "hex-map", world.Clock.Tick)
            : new(tile.LocalOrganizationId, change.ActionId, change.Tick);
    }

    public string? ValidateTransfer(WorldState world, HexControlTransfer transfer)
    {
        if (world.HexMap is not { } map || string.IsNullOrWhiteSpace(transfer.Id) ||
            world.Events.Any(e => e.ActionId == transfer.Id && e.Kind == TransferEvent))
            return "Control transfer is unavailable or has already been committed.";
        var tile = map.Tiles.SingleOrDefault(tile => tile.Coord == transfer.Cell);
        if (tile is null || transfer.FromOrganizationId == transfer.ToOrganizationId ||
            tile.LocalOrganizationId != transfer.FromOrganizationId)
            return "The expected current controller no longer controls this cell.";
        if (!IsLeader(world, transfer.FromOrganizationId, transfer.FromLeaderId) ||
            !IsLeader(world, transfer.ToOrganizationId, transfer.ToLeaderId))
            return "Both current leaders must approve the transfer.";
        if (tile.PlaceId is not null || tile.Settlement is not null || map.Sites.Any(s => s.Anchor == tile.Coord) ||
            map.Buildings.Any(b => b.Coord == tile.Coord && b.Status != BuildingStatus.Cancelled) ||
            world.Settlements.Any(s => s.Territory.Contains(tile.Coord)))
            return "The independent scenario transfers only land without site or building claims.";
        if (world.DemoAttributes is not null &&
            (!HexNavigation.Passable(tile) || OriginalCenter(map, transfer.ToOrganizationId) is not { } center ||
                tile.Coord.DistanceTo(center) > MaximumDistanceFromOriginalCenter))
            return "受讓土地必須可通行，且位於受讓組織原始據點三格內。";
        return null;
    }

    private static HexCoord? OriginalCenter(HexMapState map, string organizationId)
    {
        var published = map.NodeHistory?.Where(node =>
            node.Kind == HexWorldNodeKind.OrganizationSite && node.OwnerId == organizationId).ToArray() ?? [];
        var addedIds = published.Select(node => node.SourceId).ToHashSet(StringComparer.Ordinal);
        return map.Sites.Where(site => site.OrganizationId == organizationId && !addedIds.Contains(site.Id))
            .OrderBy(site => site.Id, StringComparer.Ordinal).FirstOrDefault()?.Anchor
            ?? published.OrderBy(node => node.CreatedAt).ThenBy(node => node.Id, StringComparer.Ordinal).FirstOrDefault()?.Anchor;
    }

    public string? TransferControl(WorldState world, HexControlTransfer transfer)
    {
        if (ValidateTransfer(world, transfer) is { } error) return error;
        var map = world.HexMap!;
        int index = map.Tiles.FindIndex(tile => tile.Coord == transfer.Cell);
        var tile = map.Tiles[index];
        var updated = tile with { LocalOrganizationId = transfer.ToOrganizationId };
        var draft = WorldCodec.Clone(world);
        draft.HexMap!.Tiles[index] = updated;
        string detail = JsonSerializer.Serialize(transfer);
        ActionExecutor.Emit(draft, transfer.Id, TransferEvent, detail);
        try { WorldIntegrity.Validate(draft); }
        catch (InvalidDataException) { return "Existing world references prevent the transfer."; }
        map.Tiles[index] = updated;
        ActionExecutor.Emit(world, transfer.Id, TransferEvent, detail);
        return null;
    }

    private static bool IsLeader(WorldState world, string organizationId, string leaderId) =>
        world.Organizations.Any(o => o.Id == organizationId && o.LeaderId == leaderId) &&
        world.Characters.Any(c => c.Id == leaderId && c.OrganizationId == organizationId && c.Health > 0);
}
