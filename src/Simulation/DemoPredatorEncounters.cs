using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class DemoPredatorEncounters
{
    internal static bool IsBoundWolf(WorldState world, CharacterState character)
    {
        if (world.HexMap is not { DemoWildlifeDanger.HuntEncounter: not null, EcologyCombatants: { } bindings, Ecology: { } ecology } ||
            character.MonsterKind != MonsterKind.Wolf || character.HexPosition is not { } cell ||
            character.Id != "hunt-wolf:" + cell || !bindings.TryGetValue(character.Id, out var populationId) ||
            populationId != DemoPredatorEncounterRules.PopulationId(cell))
            return false;
        return ecology.Populations.Any(population => population.Id == populationId && population.Cell == cell &&
            population.Species == "wolf" && population.Capacity == 1);
    }

    internal static bool ValidRank(WorldState world, CharacterState character)
    {
        if (character.DemoWolfRank == 0) return true;
        int rank = character.DemoWolfRank;
        return world.HexMap?.DemoWildlifeDanger?.HuntEncounter is { SpiritWolf: { } spirit } rules &&
            rank > 0 && rank <= spirit.MaximumRank && IsBoundWolf(world, character) &&
            character.BaseAttack == rules.WolfAttack + rank * spirit.AttackPerRank &&
            character.BaseDefense == rules.WolfDefense + rank * spirit.DefensePerRank &&
            character.Health <= rules.WolfHealth + rank * spirit.HealthPerRank;
    }

    internal static void AfterFailedHunt(WorldState world, ActionIntent hunt, CharacterState actor, HexTile tile) =>
        TryEncounter(world, hunt, actor, tile, travel: false);

    internal static bool AfterTravelArrival(WorldState world, ActionIntent travel)
    {
        if (world.HexMap is not { DemoWildlifeDanger.HuntEncounter.TravelMaximumChancePercent: not null } map)
            return false;
        var actor = world.Characters.Single(person => person.Id == travel.ActorId);
        if (actor.Stamina is { Unconscious: true }) return false;
        var tile = map.Tiles.Single(item => item.Coord == HexNavigation.Position(map, actor));
        return TryEncounter(world, travel, actor, tile, travel: true);
    }

    internal static int LocalChance(WorldState world, HexMapState map, HexTile tile,
        DemoPredatorEncounterRules rules, bool travel)
    {
        if (tile.Terrain != HexTerrain.Plains || map.Sites.Any(site => site.Anchor == tile.Coord)) return 0;
        int chance = rules.Chance(DemoWildlifeDanger.At(world, tile) ?? 0, travel);
        if (chance == 0) return 0;
        string animalId = "hunt-wolf:" + tile.Coord;
        return world.Characters.Any(character => character.Id == animalId && character.Health == 0) ? 0 : chance;
    }

    private static bool TryEncounter(WorldState world, ActionIntent activity, CharacterState actor, HexTile tile, bool travel)
    {
        if (world.HexMap is not { DemoWildlifeDanger.HuntEncounter: { } rules } map ||
            world.CombatRules is not { } combat || actor.SeverelyInjured || actor.Health < combat.MinimumEngageHealth ||
            rules.WolfHealth < combat.MinimumEngageHealth || world.BoardBattle is { Phase: BoardBattlePhase.Active } ||
            world.Time is not { } time || TimeActions.Budget(world, actor.Id).Remaining < time.Rules.BattleActionPoints)
            return false;
        int chance = LocalChance(world, map, tile, rules, travel);
        if (chance == 0) return false;
        string animalId = "hunt-wolf:" + tile.Coord;
        var defender = world.Characters.SingleOrDefault(character => character.Id == animalId);
        var random = new SeededRandom(world.RandomState);
        int roll = (int)((ulong)random.NextUInt32() * 100 >> 32);
        world.RandomState = random.State;
        if (roll >= chance) return false;

        if (defender is null)
        {
            defender = AddWolf(world, map, tile.Coord, actor.RegionId, actor.DemoLocationId, rules, useLocalSpirit: travel);
        }

        var encounter = new ActionIntent(activity.Id + ":predator", actor.Id, defender.Id, "combat", 1, 0,
            activity.Source, ActionKind.Engage, travel ? "抵達危險野地時遇到掠食動物。" : "狩獵失手後遭遇當地掠食動物。");
        if (CombatActions.Validate(world, encounter) is not null) return false;
        ActionExecutor.Emit(world, encounter.Id, travel ? "TravelPredatorEncounter" : "HuntPredatorEncounter",
            $"{actor.Id}:{defender.Id}:{chance}:{roll}");
        CombatActions.Execute(world, encounter);
        return true;
    }

    internal static CharacterState AddWolf(WorldState world, HexMapState map, HexCoord cell,
        string regionId, string placeId, DemoPredatorEncounterRules rules, bool useLocalSpirit)
    {
        string id = "hunt-wolf:" + cell;
        string populationId = DemoPredatorEncounterRules.PopulationId(cell);
        var spirit = rules.SpiritWolf;
        int rank = useLocalSpirit && spirit is not null && map.DemoSpiritField is { } field && world.Time is { } time
            ? Math.Min(spirit.MaximumRank,
                SpiritualEnergy.ReadField(field, cell, world.Clock.Tick / time.Rules.TicksPerDay).EffectiveLevel)
            : 0;
        var defender = new CharacterState(id, rank > 0 ? $"妖狼（{rank}階）" : "野狼")
        {
            MonsterKind = MonsterKind.Wolf, DemoWolfRank = rank, Hostile = true,
            Health = rules.WolfHealth + rank * (spirit?.HealthPerRank ?? 0),
            BaseAttack = rules.WolfAttack + rank * (spirit?.AttackPerRank ?? 0),
            BaseDefense = rules.WolfDefense + rank * (spirit?.DefensePerRank ?? 0), HexPosition = cell,
            RegionId = regionId, DemoLocationId = placeId, Mindset = world.MindsetRules?.Initial,
            Stamina = world.StaminaRules is { } stamina ? new(stamina.Maximum) : null
        };
        var ecology = map.Ecology ?? new HexEcology([], []).Snapshot();
        ecology = ecology with { Populations = [.. ecology.Populations, new MonsterPopulation(populationId, "wolf", cell, 1, 1)] };
        map.Ecology = new HexEcology(ecology).Snapshot();
        (map.EcologyCombatants ??= new(StringComparer.Ordinal)).Add(id, populationId);
        world.Characters.Add(defender);
        TimeActions.Refresh(world);
        return defender;
    }
}
