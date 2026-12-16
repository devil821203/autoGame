using Cultivation.Domain;
using System.Text.Json;

namespace Cultivation.Simulation;

public sealed partial class SimulationEngine
{
    public string? FoundIndependentOrganization(HexCoord position, OrganizationKind kind, string name, string? surname = null,
        IReadOnlyList<string>? creedIds = null)
    {
        lock (gate)
        {
            string founder = state.ControlledCharacterId;
            if (PlayerControl.NeedsSelection(state)) return "須先選擇可操控的人物。";
            if (DemoOrganizationFounding.Validate(state, founder, position, kind, name, surname, creedIds) is { } error) return error;
            var draft = WorldCodec.Clone(state);
            DemoOrganizationFounding.Apply(draft, founder, position, kind, name, surname, creedIds);
            WorldIntegrity.Validate(draft);
            state = draft;
            return null;
        }
    }

    public bool EstablishHexSite(SceneSite site, string eventId, string actorId)
    {
        lock (gate)
        {
            if (state.HexMap is not { } map) return false;
            var nodes = new HexWorldNodes(map.NodeHistory);
            if (!nodes.EstablishOrganizationSite(state, site, eventId, actorId)) return false;
            map.NodeHistory = nodes.Snapshot();
            return true;
        }
    }

    public string? CloseHexSite(string siteId, string eventId, string actorId)
    {
        lock (gate) return new HexWorldNodes(state.HexMap?.NodeHistory)
            .CloseOrganizationSite(state, siteId, eventId, actorId);
    }

    public string? TransferHexControl(HexControlTransfer transfer)
    {
        lock (gate) return new HexTerritoryState().TransferControl(state, transfer);
    }

    public static HexControlTransfer? PendingHexTransfer(WorldState world, HexCoord cell) =>
        world.Events.Where(e => e.Kind == "HexControlOffered")
            .Select(e => JsonSerializer.Deserialize<HexControlTransfer>(e.Detail))
            .LastOrDefault(offer => offer?.Cell == cell &&
                !world.Events.Any(e => e.ActionId == offer.Id &&
                    e.Kind is "HexControlTransferred" or "HexControlDeclined"));

    public string? OfferHexTransfer(HexCoord cell, string recipientId)
    {
        lock (gate)
        {
            var source = state.HexMap?.Tiles.SingleOrDefault(t => t.Coord == cell)?.LocalOrganizationId;
            var recipient = state.Organizations.SingleOrDefault(o => o.Id == recipientId);
            if (source is null || recipient?.LeaderId is not { } receiver || PendingHexTransfer(state, cell) is not null)
                return "沒有可用的領地移交對象，或已有待確認移交。";
            var transfer = new HexControlTransfer("hex-offer:" + state.NextSequence, cell, source, recipientId,
                state.ControlledCharacterId, receiver);
            if (new HexTerritoryState().ValidateTransfer(state, transfer) is { } rejection) return rejection;
            ActionExecutor.Emit(state, transfer.Id, "HexControlOffered", JsonSerializer.Serialize(transfer));
            return null;
        }
    }

    public string? RespondToHexTransfer(HexCoord cell, bool accept)
    {
        lock (gate)
        {
            var transfer = PendingHexTransfer(state, cell);
            if (transfer is null || (accept ? state.ControlledCharacterId != transfer.ToLeaderId :
                state.ControlledCharacterId != transfer.FromLeaderId && state.ControlledCharacterId != transfer.ToLeaderId))
                return "目前角色無權回覆這筆移交。";
            if (accept) return new HexTerritoryState().TransferControl(state, transfer);
            ActionExecutor.Emit(state, transfer.Id, "HexControlDeclined", state.ControlledCharacterId);
            return null;
        }
    }
}
