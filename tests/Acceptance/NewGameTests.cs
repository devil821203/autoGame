using Cultivation.Domain;
using Cultivation.Simulation;

internal static class NewGameTests
{
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("New game reconstructs every known scenario and never mutates the current world", () =>
        {
            Func<WorldState>[] scenarios = [() => DemoWorld.Create(), () => AutonomousWorld.Create(count: 30),
                () => MissionScenario.Create(), () => AdvancementScenario.Create(), () => CombatScenario.Create(),
                () => SocialScenario.Create(), () => PlayerDemoScenario.Create("新行者"), () => SectEconomyScenario.Create("新行者")];
            foreach (var create in scenarios)
            {
                var initial = create(); var engine = new SimulationEngine(initial);
                for (int n = 0; n < 12; n++) engine.Step(true);
                var progressed = engine.Snapshot();
                progressed.Pending.Add(new(progressed.NextSequence++, new("old-pending", "player", "sect", "spirit-stone", 1, 0, DecisionSource.Player)));
                string before = WorldCodec.Digest(progressed);
                var fresh = NewGameFactory.CreateLike(progressed, "新行者");
                initial.Characters[0] = initial.Characters[0] with { Name = "新行者" };
                if (WorldCodec.Digest(fresh) != WorldCodec.Digest(initial) || WorldCodec.Digest(progressed) != before)
                    throw new Exception("Scenario did not fully reset or original world mutated");
                if (fresh.Clock.Tick != 0 || fresh.Pending.Count != 0 || fresh.Scheduled.Count != 0 || fresh.Events.Count != 0)
                    throw new Exception("Runtime state leaked into new game");
            }
        }),
        ("Invalid new game name leaves the current world unchanged", () =>
        {
            var original = SectEconomyScenario.Create(); string digest = WorldCodec.Digest(original);
            bool rejected = false;
            try { NewGameFactory.CreateLike(original, " "); } catch (ArgumentException) { rejected = true; }
            if (!rejected || WorldCodec.Digest(original) != digest) throw new Exception("Invalid new game changed original world");
        }),
        ("S09 optional starting appearance survives serialization and new game while older worlds retain their default", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var legacy = PlayableDemoScenario.Create("行者", 73419, role);
            legacy.DemoNpcAppearancePool = null;
            legacy.DemoAppearanceVariants = null;
            legacy.Characters = legacy.Characters.Select(actor => actor with { DemoAppearanceId = null, DemoAppearanceParts = null }).ToList();
            string legacyJson = WorldCodec.Serialize(legacy);
            var legacyRestored = WorldCodec.Deserialize(legacyJson);
            CharacterState Player(WorldState world) => world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
            if (legacyJson.Contains(@"""DemoAppearanceId""", StringComparison.Ordinal) ||
                legacyJson.Contains(@"""DemoAppearanceParts""", StringComparison.Ordinal) || Player(legacyRestored).DemoAppearanceId is not null ||
                WorldCodec.Digest(legacy) != WorldCodec.Digest(legacyRestored))
                throw new InvalidOperationException("An older appearance-free world changed across serialization");
            const string appearance = "wanderer_female_travel_outfit";
            var selected = PlayableDemoScenario.Create("行者", 73419, role, appearanceId: appearance);
            var restored = WorldCodec.Deserialize(WorldCodec.Serialize(selected));
            var restarted = NewGameFactory.CreateLike(restored, "新行者");
            IEnumerable<(string Id, string? Appearance, string? Parts)> Residents(WorldState world) => world.Characters
                .Where(actor => actor.Id != world.ControlledCharacterId && actor.MonsterKind == MonsterKind.None)
                .Select(actor => (actor.Id, actor.DemoAppearanceId, actor.DemoAppearanceParts is { } outfit
                    ? string.Join(",", outfit.PartIds) : null));
            var expected = Residents(selected).ToArray();
            if (Player(restored).DemoAppearanceId != appearance || Player(restarted).DemoAppearanceId != appearance ||
                !Residents(restored).SequenceEqual(expected) || !Residents(restarted).SequenceEqual(expected) ||
                expected.Select(item => item.Appearance).Distinct(StringComparer.Ordinal).Count() < 2 ||
                expected.Any(item => item.Appearance is null || !selected.DemoNpcAppearancePool!.Contains(item.Appearance)) ||
                !expected.Any(item => item.Parts is not null) ||
                restored.Characters.Any(actor => actor.MonsterKind != MonsterKind.None && actor.DemoAppearanceId is not null) ||
                selected.RandomState != legacy.RandomState)
                throw new InvalidOperationException("The selected appearance was lost or applied to other residents");
            var originalOutfit = Player(selected).DemoAppearanceParts!;
            var savedOutfit = Player(restored).DemoAppearanceParts!;
            var newOutfit = Player(restarted).DemoAppearanceParts!;
            if (savedOutfit is not { BaseAppearanceId: "wanderer_female", Version: 1 } ||
                savedOutfit.PartIds.Length != 3 || !savedOutfit.PartIds.SequenceEqual(originalOutfit.PartIds) ||
                !savedOutfit.PartIds.SequenceEqual(newOutfit.PartIds))
                throw new InvalidOperationException("The saved or restarted outfit lost its exact original parts");
            var earlierIdOnly = WorldCodec.Clone(selected);
            earlierIdOnly.DemoAppearanceVariants = null;
            earlierIdOnly.Characters = earlierIdOnly.Characters.Select(actor => actor with { DemoAppearanceParts = null }).ToList();
            if (Player(new SimulationEngine(earlierIdOnly).Snapshot()).DemoAppearanceId != appearance)
                throw new InvalidOperationException("The saved ID-only outfit was not compatible");
            string invalid = WorldCodec.Serialize(selected).Replace(appearance, "res://unrelated.png", StringComparison.Ordinal);
            try { _ = new SimulationEngine(WorldCodec.Deserialize(invalid)); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("An asset path was accepted as a stable appearance ID");
        })
    };
}
