using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class EcologyCombat
{
    internal static string? Validate(WorldState world, ActionIntent intent, CharacterState target)
    {
        if (world.HexMap is not { EcologyCombatants: { } bindings } map ||
            !bindings.TryGetValue(target.Id, out var populationId)) return null;
        var actor = world.Characters.Single(c => c.Id == intent.ActorId);
        var ecology = new HexEcology(map.Ecology!);
        var population = ecology.Population(populationId);
        return HexNavigation.Position(map, actor) == population.Cell && target.HexPosition == population.Cell &&
            ecology.ReserveCombat(intent.Id, populationId, 1) ? null : "No unreserved local monster is available.";
    }

    internal static void Start(WorldState world, string id, string defender)
    {
        if (world.HexMap is not { EcologyCombatants: { } bindings } map ||
            !bindings.TryGetValue(defender, out var population)) return;
        var ecology = new HexEcology(map.Ecology!);
        if (!ecology.ReserveCombat(id, population, 1)) throw new InvalidOperationException("Ecology reservation was lost.");
        map.Ecology = ecology.Snapshot();
        ActionExecutor.Emit(world, id, "EcologyCombatReserved", population);
    }

    internal static void Finish(WorldState world, string id, string defender, bool defeated)
    {
        var map = world.HexMap;
        if (map?.Ecology?.ActiveCombat.ContainsKey(id) != true ||
            map.EcologyCombatants?.ContainsKey(defender) != true) return;
        var ecology = new HexEcology(map.Ecology);
        if (!ecology.ResolveCombat(id, defeated ? 1 : 0)) throw new InvalidOperationException("Ecology settlement failed.");
        map.Ecology = ecology.Snapshot();
        ActionExecutor.Emit(world, id, "EcologyCombatSettled", defeated ? "1" : "0");
        if (defeated && map.Regional?.Frontier is not null &&
            map.EcologyCombatants.TryGetValue(defender,out var population) && ecology.Population(population).Count==0 &&
            map.NodeHistory?.SingleOrDefault(n => n.Kind == HexWorldNodeKind.MonsterDen && n.SourceId == population && n.ClosedAt is null) is { } den)
        {
            var history = new HexWorldNodes(map.NodeHistory);
            if (history.Close(world,den.Id,id+":den-closed"))
                ActionExecutor.Emit(world,id,"MonsterDenClosed",den.Id);
        }
    }
}
