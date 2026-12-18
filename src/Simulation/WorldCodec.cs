using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class WorldCodec
{
    public static string Serialize(WorldState world) => JsonSerializer.Serialize(world);
    public static WorldState Deserialize(string json) =>
        JsonSerializer.Deserialize<WorldState>(json) ?? throw new InvalidDataException("Empty world.");
    public static WorldState DeserializeSnapshot(Stream payload) => WorldEventText.Read(payload);
    private static readonly JsonSerializerOptions CloneOptions = CreateCloneOptions();

    private static JsonSerializerOptions CreateCloneOptions()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == typeof(EventDecisionState))
            {
                foreach (var property in info.Properties)
                    if (property.Name is nameof(EventDecisionState.Ready) or nameof(EventDecisionState.Traces)
                        or nameof(EventDecisionState.MarketKnowledge))
                        property.ShouldSerialize = static (_,_) => false;
                return;
            }
            if (info.Type == typeof(DiscreteEventState))
            {
                foreach (var property in info.Properties)
                    if (property.Name is nameof(DiscreteEventState.ConsumedEventIds) or nameof(DiscreteEventState.Pending)
                        or nameof(DiscreteEventState.Versions) or nameof(DiscreteEventState.ActionSequences))
                        property.ShouldSerialize = static (_,_) => false;
                return;
            }
            if (info.Type == typeof(HexMapState))
            {
                foreach (var property in info.Properties)
                    if (property.Name is nameof(HexMapState.Tiles) or nameof(HexMapState.RiverNetwork))
                        property.ShouldSerialize = static (_, _) => false;
                return;
            }
            if (info.Type == typeof(MarketOrderState))
            {
                foreach (var property in info.Properties)
                    if (property.Name is nameof(MarketOrderState.Orders) or nameof(MarketOrderState.Fills))
                        property.ShouldSerialize = static (_, _) => false;
                return;
            }
            if (info.Type == typeof(DemoWildHuntingState) || info.Type == typeof(DemoForageState))
            {
                string history = info.Type == typeof(DemoWildHuntingState) ? nameof(DemoWildHuntingState.Hunts) : nameof(DemoForageState.Harvests);
                info.Properties.Single(property => property.Name == history).ShouldSerialize = static (_,_) => false;
                return;
            }
            if (info.Type == typeof(ActionRuntimeState) || info.Type == typeof(WorldTimeState))
            {
                string collection = info.Type == typeof(ActionRuntimeState) ? nameof(ActionRuntimeState.Actions) : nameof(WorldTimeState.Charges);
                info.Properties.Single(property => property.Name == collection).ShouldSerialize = static (_,_) => false;
                if (info.Type == typeof(WorldTimeState))
                    info.Properties.Single(property => property.Name == nameof(WorldTimeState.Budgets))
                        .ShouldSerialize = static (_,_) => false;
                else
                    info.Properties.Single(property => property.Name == nameof(ActionRuntimeState.Reservations))
                        .ShouldSerialize = static (_,_) => false;
                return;
            }
            if (info.Type != typeof(WorldState)) return;
            foreach (var property in info.Properties)
                if (property.Name is nameof(WorldState.Events) or nameof(WorldState.Ledger) or nameof(WorldState.ProcessedIntentIds) or nameof(WorldState.Characters) or nameof(WorldState.ExplorationIntelligence))
                    property.ShouldSerialize = static (_,_) => false;
        });
        return new JsonSerializerOptions { TypeInfoResolver = resolver };
    }

    public static WorldState Clone(WorldState world) => Clone(world, shareTerminalActions: false);

    internal static WorldState CloneForAdvance(WorldState world) => Clone(world, shareTerminalActions: true);

    // A Demo day appends several thousand events. Leave bounded room in a large
    // transaction copy so the first append does not reallocate the entire history.
    private const int AdvanceEventReserve = 16 * 1024;

    private static List<WorldEvent> CloneEvents(List<WorldEvent> events, bool willAdvance)
    {
        if (!willAdvance || events.Count < 4 * AdvanceEventReserve)
            return new(events);
        int capacity = events.Count + Math.Min(AdvanceEventReserve, Array.MaxLength - events.Count);
        var copy = new List<WorldEvent>(capacity);
        copy.AddRange(events);
        return copy;
    }

    private static WorldState Clone(WorldState world, bool shareTerminalActions)
    {
        // These lists hold immutable records or strings. Each snapshot owns its list.
        var clone = JsonSerializer.Deserialize<WorldState>(JsonSerializer.SerializeToUtf8Bytes(world,CloneOptions))
            ?? throw new InvalidDataException("Empty world.");
        clone.Events = world.Events is null ? null! : CloneEvents(world.Events, shareTerminalActions);
        WorldEventText.Share(world, clone);
        clone.Ledger = world.Ledger is null ? null! : new(world.Ledger);
        clone.ProcessedIntentIds = world.ProcessedIntentIds is null ? null! : new(world.ProcessedIntentIds);
        if (world.ExplorationIntelligence is { } intelligence)
        {
            var copy = new ExplorationIntelligenceState
            {
                Policy = intelligence.Policy,
                Observations = new(intelligence.Observations),
                // Intelligence writes replace each owner index. Only private advance copies share those indexes.
                People = intelligence.People.ToDictionary(pair => pair.Key, pair => shareTerminalActions ? pair.Value :
                    new Dictionary<string, IntelligenceReference>(pair.Value, StringComparer.Ordinal), StringComparer.Ordinal),
                Centers = intelligence.Centers.ToDictionary(pair => pair.Key, pair => shareTerminalActions ? pair.Value :
                    new Dictionary<string, int>(pair.Value, StringComparer.Ordinal), StringComparer.Ordinal),
                Commissions = new(intelligence.Commissions, StringComparer.Ordinal),
                Receipts = new(intelligence.Receipts)
            };
            foreach (var pair in intelligence.SharedGeography) copy.SharedGeography.Add(pair.Key, pair.Value);
            clone.ExplorationIntelligence = copy;
        }

        clone.Characters = world.Characters is null ? null! : world.Characters.Select(CloneCharacter).ToList();
        if (world.Time is { } time)
        {
            clone.Time!.Charges = time.Charges is null ? null! : new(time.Charges);
            clone.Time.Budgets = time.Budgets is null ? null! : new(time.Budgets);
            if (time.DiscreteEvents is { } events)
            {
                var clonedEvents = clone.Time.DiscreteEvents!;
                clonedEvents.ConsumedEventIds = events.ConsumedEventIds is null ? null! : new(events.ConsumedEventIds);
                clonedEvents.Pending = events.Pending is null ? null! : new(events.Pending);
                clonedEvents.Versions = events.Versions is null ? null! : new(events.Versions, StringComparer.Ordinal);
                clonedEvents.ActionSequences = events.ActionSequences is null ? null! : new(events.ActionSequences, StringComparer.Ordinal);
            }
            if (time.EventDecisions is { } decisions)
            {
                var decisionCopy = clone.Time.EventDecisions!;
                decisionCopy.Ready = decisions.Ready?.ToDictionary(pair => pair.Key, pair => pair.Value is { } request
                    ? request with { Reasons = request.Reasons is null ? null! : new(request.Reasons) }
                    : null!, StringComparer.Ordinal)!;
                decisionCopy.MarketKnowledge = decisions.MarketKnowledge?.ToDictionary(pair => pair.Key, pair =>
                    pair.Value is null ? null! : new Dictionary<string, KnownMarketFact>(pair.Value, StringComparer.Ordinal),
                    StringComparer.Ordinal)!;
                decisionCopy.Traces = decisions.Traces?.ToDictionary(pair => pair.Key,
                    pair => pair.Value is { } trace ? trace with
                    {
                        Reasons = trace.Reasons?.ToArray()!,
                        Candidates = trace.Candidates?.ToArray()!,
                        Knowledge = trace.Knowledge?.ToArray()!,
                        LocalKnowledge = trace.LocalKnowledge?.ToArray()!
                    } : null!, StringComparer.Ordinal)!;
            }
            if (time.ActionRuntime is { } runtime)
            {
                var runtimeCopy = clone.Time.ActionRuntime!;
                runtimeCopy.Actions = runtime.Actions?.ToDictionary(pair => pair.Key, pair =>
                {
                    var action = pair.Value;
                    if (action is null || shareTerminalActions && ActionLifecycle.Terminal(action.Phase)) return action!;
                    return action with { Transitions = action.Transitions is null ? null! : new(action.Transitions) };
                }, StringComparer.Ordinal)!;
                runtimeCopy.Reservations = runtime.Reservations?.ToDictionary(pair => pair.Key,
                    pair => pair.Value is { } reservation ? reservation with { } : null!, StringComparer.Ordinal)!;
            }
            if (time.MarketOrders is { } market)
            {
                var marketCopy = clone.Time.MarketOrders!;
                marketCopy.Orders = market.Orders?.ToDictionary(pair => pair.Key, pair => pair.Value?.Copy()!, StringComparer.Ordinal)!;
                marketCopy.Fills = market.Fills is null ? null! : new(market.Fills);
            }
        }
        if (world.HexMap is { } map)
        {
            clone.HexMap!.Tiles = map.Tiles is null ? null! : new(map.Tiles);
            clone.HexMap.RiverNetwork = map.RiverNetwork;
            if (map.DemoWildHunting is { } hunting)
                clone.HexMap.DemoWildHunting = new()
                {
                    Rules = clone.HexMap.DemoWildHunting!.Rules,
                    Hunts = hunting.Hunts is null ? null! : new(hunting.Hunts)
                };
            if (map.DemoForage is { } forage)
                clone.HexMap.DemoForage = new()
                {
                    Rules = clone.HexMap.DemoForage!.Rules,
                    Harvests = forage.Harvests is null ? null! : new(forage.Harvests)
                };
        }
        return clone;
    }

    private static CharacterState CloneCharacter(CharacterState actor)
    {
        if (actor is null) return null!;
        var cultivation=actor.MortalCultivation;
        return actor with
        {
            AutonomousPriorities = actor.AutonomousPriorities?.ToArray(),
            InventoryGoals = actor.InventoryGoals?.ToArray(),
            AdditionalEquipment = actor.AdditionalEquipment is null ? null : new(actor.AdditionalEquipment),
            ProtectedEquipment = actor.ProtectedEquipment?.ToArray(),
            MedicineShortcuts = actor.MedicineShortcuts is null ? null : new(actor.MedicineShortcuts),
            ConfiguredBoardTechniques = actor.ConfiguredBoardTechniques?.ToArray(),
            CurrentAttributeModifiers=actor.CurrentAttributeModifiers?.ToDictionary(pair=>pair.Key,
                pair=>pair.Value is null ? null! : new Dictionary<MortalAttribute,long>(pair.Value),StringComparer.Ordinal)!,
            MortalCultivation=cultivation is null ? null : cultivation with
            {
                Experience=cultivation.Experience is null ? null! : new(cultivation.Experience),
                AttributeGrowth=cultivation.AttributeGrowth is null ? null! : new(cultivation.AttributeGrowth),
                BaseAttributes=cultivation.BaseAttributes is null ? null! : new(cultivation.BaseAttributes)
            },
            DemoRole = actor.DemoRole is { } role ? role with
            {
                Stock = role.Stock is null ? null : new(role.Stock, StringComparer.Ordinal),
                PriorityFocus = role.PriorityFocus?.ToArray()
            } : null
        };
    }
    private static readonly JsonSerializerOptions DigestOptions = CreateDigestOptions();

    private static JsonSerializerOptions CreateDigestOptions()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type != typeof(EventDecisionState)) return;
            // Restoring a dictionary compacts removed entries. The queue's persisted sequence defines its order.
            var ready = info.Properties.Single(property => property.Name == nameof(EventDecisionState.Ready));
            ready.Get = obj => ((EventDecisionState)obj).Ready?.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        });
        return new JsonSerializerOptions { TypeInfoResolver = resolver };
    }

    public static string Digest(WorldState world)
    {
        using var hash=SHA256.Create();
        using var stream=new CryptoStream(Stream.Null,hash,CryptoStreamMode.Write);
        JsonSerializer.Serialize(stream,world,DigestOptions);
        stream.FlushFinalBlock();
        return Convert.ToHexString(hash.Hash!);
    }
}

public interface IRandomSource
{
    ulong State { get; }
    uint NextUInt32();
}

// Explicit state and algorithm; independent of System.Random/runtime implementation.
public sealed class SeededRandom(ulong seed) : IRandomSource
{
    public ulong State { get; private set; } = seed == 0 ? 1 : seed;
    public uint NextUInt32()
    {
        var value = State;
        value ^= value << 13;
        value ^= value >> 7;
        value ^= value << 17;
        State = value;
        return (uint)(value >> 32);
    }
}
