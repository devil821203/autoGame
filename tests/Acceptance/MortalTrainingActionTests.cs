using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

internal static class MortalTrainingActionTests
{
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    private static WorldState World()
    {
        var w = MortalCultivationScenario.Create(); w.PlayerAutoSchedule = false; return w;
    }
    private static CharacterState Player(WorldState w) => w.Characters.Single(c => c.Id == w.ControlledCharacterId);
    private static void Player(WorldState w, Func<CharacterState, CharacterState> change)
    { int n = w.Characters.FindIndex(c => c.Id == w.ControlledCharacterId); w.Characters[n] = change(w.Characters[n]); }
    private static ActionIntent Train(WorldState w, string id = "train", bool meditate = false) =>
        new(id, w.ControlledCharacterId, w.ControlledCharacterId, meditate ? "qi" : "Intelligence", 1, 0, DecisionSource.Player,
            meditate ? ActionKind.MeditateQi : ActionKind.TrainMortalAttribute);
    private static WorldState Run(WorldState w, string id = "train", bool meditate = false)
    { var e = new SimulationEngine(w); e.Submit(Train(w, id, meditate)); Check(e.Step().Single().Accepted, "Training rejected"); return e.Snapshot(); }
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("S03 playable training uses the saved continuous curve and replays legacy thresholds", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("成長曲線", 73419, role);
            var rules = world.MortalTrainingRules!;
            var curve = rules.ExperienceCurve!;
            Check(curve is not null && curve == WorldCodec.Clone(world).MortalTrainingRules!.ExperienceCurve,
                "The normal playable configuration did not save the chosen curve");
            var firstThreeLayers = curve!.Thresholds(rules.LevelsPerLayer).Take(3 * rules.LevelsPerLayer);
            Check(firstThreeLayers.Select((expected, level) => (long)expected ==
                    MortalCultivationCalculator.Threshold(level, rules)).All(matches => matches),
                "Gameplay thresholds diverge from the curve comparison");
            Player(world, actor => actor with
            {
                MortalCultivation = actor.MortalCultivation! with
                {
                    SpiritLevel = 1,
                    AttributeGrowth = new() { [MortalAttribute.Intelligence] = rules.AttributePointsPerLevel },
                    Experience = new() { [MortalAttribute.Intelligence] = rules.BaseExperiencePerLevel - 0.1m }
                }
            });
            var legacy = WorldCodec.Clone(world);
            legacy.MortalTrainingRules = rules with { ExperienceCurve = null };
            var current = Finish(world, "continuous-curve");
            var previous = Finish(legacy, "legacy-curve");
            Check(Player(current).MortalCultivation!.SpiritLevel == 1 &&
                Player(current).MortalCultivation!.Experience[MortalAttribute.Intelligence] >= rules.BaseExperiencePerLevel &&
                Player(previous).MortalCultivation!.SpiritLevel == 2,
                "The real training action did not distinguish the new threshold from the saved legacy rule");

            WorldState Finish(WorldState fixture, string id)
            {
                var engine = new SimulationEngine(fixture);
                engine.Submit(Train(fixture, id));
                engine.AdvanceTo(fixture.MortalActionRules!.DurationTicks * DiscreteTime.SecondsPerStep(fixture));
                return engine.Snapshot();
            }
        }),
        ("S02 Demo Qi levels leave innate comprehension fixed and older snapshots retain their allocation", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("先天悟性", 73419, role);
            long threshold = MortalCultivationCalculator.Threshold(0, world.MortalTrainingRules!);
            Player(world, actor => actor with
            {
                MortalCultivation = actor.MortalCultivation! with
                {
                    QiInitiationExperience = world.MortalActionRules!.InitiationExperienceRequired,
                    Awakening = QiAwakeningStage.Awakened,
                    QiLevel = 0,
                    QiExperience = threshold - 1
                }
            });
            const MortalAttribute attribute = MortalAttribute.Comprehension;
            int baseValue = Player(world).MortalCultivation!.BaseAttributes[attribute];
            Check(world.DemoAttributes?.InnateComprehension == true, "The normal Demo must load the innate rule");
            var orderedWeights = world.MortalActionRules!.QiAttributeWeights.OrderBy(weight => weight.Key).ToArray();
            var previousWeight = orderedWeights.TakeWhile(weight => weight.Key != attribute).Sum(weight => weight.Value);
            var ownWeight = world.MortalActionRules.QiAttributeWeights[attribute];
            var totalWeight = orderedWeights.Sum(weight => weight.Value);
            var fixtureRandom = new SeededRandom(world.RandomState);
            world.RandomState = Enumerable.Range(1, 4096).Select(_ =>
            {
                fixtureRandom.NextUInt32();
                return fixtureRandom.State;
            }).First(seed =>
            {
                var roll = new SeededRandom(seed).NextUInt32() / ((decimal)uint.MaxValue + 1) * totalWeight;
                return roll >= previousWeight && roll < previousWeight + ownWeight;
            });
            var legacy = WorldCodec.Clone(world);
            legacy.DemoAttributes = legacy.DemoAttributes! with { InnateComprehension = false };
            var current = Complete(world, "demo-innate");
            var previous = Complete(legacy, "legacy-innate");
            Check(Player(current).MortalCultivation!.QiLevel > 0 &&
                CurrentAttributeCalculator.Value(current, Player(current), attribute) == baseValue &&
                Player(current).MortalCultivation!.AttributeGrowth.GetValueOrDefault(attribute) == 0,
                "The new rule changed innate comprehension after raising a Qi level");
            Check(Player(previous).MortalCultivation!.QiLevel > 0 &&
                CurrentAttributeCalculator.Value(previous, Player(previous), attribute) > baseValue,
                "A prior snapshot lost its original allocation");
            Check(WorldCodec.Clone(current).DemoAttributes?.InnateComprehension == true,
                "The innate rule was not persisted");

            WorldState Complete(WorldState fixture, string id)
            {
                var engine = new SimulationEngine(fixture);
                engine.Submit(Train(fixture, id, meditate: true));
                engine.AdvanceTo(fixture.MortalActionRules!.DurationTicks * DiscreteTime.SecondsPerStep(fixture));
                return engine.Snapshot();
            }
        }),
        ("S06 meditation draws from one sparse cell pool and restores across the calendar", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("共用靈氣", 73419, role);
            var map = world.HexMap!;
            var field = map.DemoSpiritField!;
            var cell = map.Tiles.Where(HexNavigation.Passable).MinBy(tile => tile.Coord.DistanceTo(field.Veins[0].Center))!.Coord;
            Player(world, actor => actor with { HexPosition = cell, DemoLocationId = RegionGeometry.LocalPlace(map, cell) });
            var first = Player(world);
            int otherIndex = world.Characters.FindIndex(actor => actor.Id != first.Id && !actor.Hostile &&
                actor.RegionId == first.RegionId && actor.MortalCultivation is { Stage: CultivationStage.Mortal });
            var second = world.Characters[otherIndex] with { HexPosition = cell, DemoLocationId = first.DemoLocationId };
            world.Characters[otherIndex] = second;
            var original = DemoSpiritField.AtCurrentPosition(world, first)!;
            Check(original.Capacity >= field.Rules.AmbientCapacity && original.EffectiveLevel == SpiritualEnergy.BaseLevel(cell, field.Veins),
                "Fresh spiritual stock did not use the real cell and vein attenuation");
            field.Cells[cell.ToString()] = new(cell, field.Rules.MeditationCost, 0);
            var firstMeditation = Train(world, "spirit-pool-first", meditate: true);
            var secondMeditation = new ActionIntent("spirit-pool-second", second.Id, second.Id, "qi", 1, 0,
                DecisionSource.Npc, ActionKind.MeditateQi);
            var engine = new SimulationEngine(world);
            engine.Submit(firstMeditation);
            engine.Submit(secondMeditation);
            long turn = DiscreteTime.SecondsPerStep(world);
            engine.AdvanceTo(world.MortalActionRules!.DurationTicks * turn);
            var drained = engine.Snapshot();
            var draws = drained.Events.Where(item => item.Kind == "MeditationSpiritEnergySpent").ToArray();
            decimal multiplier = world.MortalActionRules.ApplyGrowthModifiers
                ? (decimal)CharacterGrowthCalculator.Modifiers(world, first).CombinedMultiplier : 1;
            if (world.Time!.DemoVitalityRules is { } vitality && DemoBreakthroughActions.Life(world, first) is { } lifespan)
                multiplier *= vitality.TrainingMultiplier(lifespan);
            decimal gain = world.MortalTrainingRules!.ExperiencePerAction * multiplier *
                (1 + field.Rules.ExperiencePercentPerLevel / 100m);
            Check(draws.Length == 1 && draws[0].ActionId == firstMeditation.Id &&
                drained.HexMap!.DemoSpiritField!.Cells[cell.ToString()].Remaining == 0 &&
                Player(drained).MortalCultivation!.QiInitiationExperience ==
                    Math.Min(world.MortalActionRules.InitiationExperienceRequired, first.MortalCultivation!.QiInitiationExperience + gain) &&
                drained.Characters[otherIndex].MortalCultivation!.QiInitiationExperience == second.MortalCultivation!.QiInitiationExperience,
                "Shared stock was spent twice or the effective spirit level did not affect meditation");
            var restored = new SimulationEngine(WorldCodec.Clone(drained));
            restored.AdvanceTo(world.Time!.Rules.TicksPerDay * turn);
            var nextDay = restored.Snapshot();
            Check(DemoSpiritField.AtCurrentPosition(nextDay, Player(nextDay))?.Available ==
                Math.Min(original.Capacity, field.Rules.RecoveryPerDay) &&
                nextDay.Events.Count(item => item.Kind == "MeditationSpiritEnergySpent") == 1,
                "The day boundary or mid-pool reload duplicated use or recovery");
        }),
        ("S02 Demo training drains mindset once per segment and rest restores it after SQLite reload", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("心境續玩", 73419, role);
            var rules = world.MindsetRules!.DemoDynamics!;
            foreach (var (mindset, expected) in new[]
            {
                (0, 0.7), (9, 0.7), (10, 0.7), (24, 0.7), (25, 0.9), (39, 0.9), (40, 1.0),
                (59, 1.0), (60, 1.1), (74, 1.1), (75, 1.2), (89, 1.2), (90, 1.3), (100, 1.3)
            })
                Check(CharacterGrowthCalculator.Modifiers(world, Player(world) with { Mindset = mindset })
                    .MindsetMultiplier == expected, $"Incorrect mindset band at {mindset}");
            Player(world, actor => actor with { Mindset = rules.CollapseThreshold });
            long step = DiscreteTime.SecondsPerStep(world);
            long segment = step * world.MortalActionRules!.DurationTicks;
            var engine = new SimulationEngine(world);
            var train = Train(world, "mindset-training") with { Quantity = 2 };
            engine.Submit(train);
            engine.AdvanceTo(segment);
            var between = engine.Snapshot();
            Check(Player(between).Mindset == rules.CollapseThreshold - rules.TrainingCost &&
                between.MortalTrainingWork.Single().RemainingIterations == 1, "Training drained before or more than once per segment");
            Check(between.Events.Count(entry => entry.Kind == "MindsetCollapseThresholdReached" && entry.ActionId == train.Id) == 1,
                "Crossing the threshold did not publish one event");

            string folder = Path.Combine(Path.GetTempPath(), "s02-mindset-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string save = Path.Combine(folder, "state.sqlite");
            try
            {
                var store = new SqliteWorldStore();
                store.Save(save, between);
                var reloaded = new SimulationEngine(store.Load(save));
                engine.AdvanceTo(segment * 2);
                reloaded.AdvanceTo(segment * 2);
                var after = reloaded.Snapshot();
                Check(WorldCodec.Digest(after) == WorldCodec.Digest(engine.Snapshot()) &&
                    Player(after).Mindset == rules.CollapseThreshold - 2 * rules.TrainingCost &&
                    after.Events.Count(entry => entry.Kind == "MindsetCollapseThresholdReached") == 1,
                    "Reload repeated threshold event or changed training results");
                var rest = new ActionIntent("mindset-rest", after.ControlledCharacterId, after.ControlledCharacterId,
                    "stamina", 1, 0, DecisionSource.Player, ActionKind.Rest);
                Check(ActionValidator.Validate(after, rest) is null, "Mindset rest was rejected");
                reloaded.Submit(rest);
                reloaded.AdvanceTo(segment * 2 + 30 * step);
                var rested = Player(reloaded.Snapshot());
                Check(rested.Mindset == rules.RestTarget && !rested.Stamina!.Resting, "Rest did not stop at the mindset target");
            }
            finally
            {
                if (File.Exists(save)) File.Delete(save);
                Directory.Delete(folder);
            }
        }),
        ("S02 Demo meditation recovers mindset at segment completion", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Meditation mindset", 73419, role);
            var rules = world.MindsetRules!.DemoDynamics!;
            int recovery = rules.MeditationRecovery ?? throw new InvalidOperationException("Missing Demo meditation recovery");
            int initial = Math.Max(0, rules.RestTarget - recovery - 1);
            Player(world, actor => actor with { Mindset = initial });
            var legacy = WorldCodec.Clone(world);
            legacy.MindsetRules = legacy.MindsetRules! with { DemoDynamics = rules with { MeditationRecovery = null } };
            long segment = DiscreteTime.SecondsPerStep(world) * world.MortalActionRules!.DurationTicks;
            var meditation = new ActionIntent("restore-mindset", world.ControlledCharacterId, world.ControlledCharacterId,
                "qi", 2, 0, DecisionSource.Player, ActionKind.MeditateQi);
            var continuous = new SimulationEngine(world);
            continuous.Submit(meditation);
            continuous.AdvanceTo(segment - 1);
            Check(Player(continuous.Snapshot()).Mindset == initial, "Meditation recovered before the segment settled");
            continuous.AdvanceTo(segment);
            var between = continuous.Snapshot();
            Check(Player(between).Mindset == Math.Min(rules.RestTarget, initial + recovery) &&
                between.MortalTrainingWork.Single().RemainingIterations == 1, "First meditation recovery was skipped or repeated");

            var folder = Directory.CreateTempSubdirectory("s02-meditation-");
            try
            {
                var store = new SqliteWorldStore();
                string intermediate = Path.Combine(folder.FullName, "intermediate.sqlite");
                store.Save(intermediate, between);
                var reloaded = new SimulationEngine(store.Load(intermediate));
                continuous.AdvanceTo(segment * 2);
                reloaded.AdvanceTo(segment * 2);
                var final = reloaded.Snapshot();
                Check(Player(final).Mindset == Math.Min(rules.RestTarget, initial + 2 * recovery) &&
                    WorldCodec.Digest(final) == WorldCodec.Digest(continuous.Snapshot()),
                    "Meditation exceeded the recovery target or reloaded twice");

                string legacyPath = Path.Combine(folder.FullName, "legacy.sqlite");
                store.Save(legacyPath, legacy);
                var old = new SimulationEngine(store.Load(legacyPath));
                old.Submit(meditation);
                old.AdvanceTo(segment);
                Check(Player(old.Snapshot()).Mindset == Math.Max(0, initial - rules.TrainingCost),
                    "Older Demo snapshot without meditation recovery changed behavior");
            }
            finally
            {
                foreach (var file in folder.EnumerateFiles()) file.Delete();
                folder.Delete();
            }
        }),
        ("S02 Demo gathering drains mindset only after gathering settles", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("心境採藥", 73419, role);
            var map = world.HexMap!;
            var region = map.Regional!.Regions[1];
            Player(world, actor => actor with { RegionId = region.Id, HexPosition = region.Resource, DemoLocationId = "grove" });
            var player = Player(world);
            var engine = new SimulationEngine(world);
            var gather = new ActionIntent("mindset-gather", player.Id, "grove", "herb", 1, 0, DecisionSource.Player, ActionKind.Gather);
            var error = ActionValidator.Validate(world, gather);
            Check(error is null, "Gather fixture unavailable: " + error);
            engine.Submit(gather);
            engine.AdvanceTo(0);
            var pending = engine.Snapshot();
            Check(Player(pending).Mindset == player.Mindset, "Gather cost charged before settlement");
            long due = pending.Scheduled.Single(action => action.Intent.Id == gather.Id).DueTick * DiscreteTime.SecondsPerStep(world);
            engine.AdvanceTo(due);
            var collected = engine.Snapshot();
            Check(collected.Ledger.Count(entry => entry.ActionId == gather.Id && entry.Reason == "Gathered") == 1 &&
                Player(collected).Mindset == player.Mindset - world.MindsetRules!.DemoDynamics!.WorkCost,
                "Gather did not charge its work cost once");
        }),
        ("Mortal actions pay AP once and award on completion", () =>
        {
            var w = Run(World()); var a = Player(w);
            Check(a.MortalCultivation!.Experience[MortalAttribute.Intelligence] == 1 && a.Stamina!.Current == 99, "1 stamina/XP missing");
            Check(w.Time!.Charges.Single(c => c.ActorId == a.Id).Cost == 1 && w.MortalTrainingWork.Count == 0, "AP/due state wrong");
            var e = new SimulationEngine(w); e.Submit(Train(w)); Check(!e.Step().Single().Accepted && Player(e.Snapshot()).Stamina!.Current == 99, "Duplicate reward");
            Check(a.MortalCultivation.BaseAttributes.Values.All(v => v == 10) && a.MortalCultivation.SpiritLevel == 0, "Initial values wrong");
        }),
        ("Mortal fractional fatigue persists and zero stamina rests next tick", () =>
        {
            var w = World(); Player(w, a => a with { Stamina = a.Stamina! with { Current = 2 } });
            w = Run(w); Check(Player(w).MortalCultivation!.Experience[MortalAttribute.Intelligence] == 0.5m, "Fraction rounded away");
            w = Run(WorldCodec.Clone(w), "train2"); var a = Player(w);
            Check(a.MortalCultivation!.Experience[MortalAttribute.Intelligence] == 1 && a.Stamina is { Current: 0, Unconscious: true }, "Fraction/stamina lost");
            var e = new SimulationEngine(w); e.Step();
            Check(Player(e.Snapshot()).Stamina!.Current == w.StaminaRules!.UnconsciousRecovery, "Not forced rest next tick");
        }),
        ("Mortal multi tick busy and cross day save continuation", () =>
        {
            var w = World(); w.MortalActionRules = w.MortalActionRules! with { DurationTicks = 3, ActionPoints = 3 };
            var e = new SimulationEngine(w); e.Submit(Train(w)); e.Step();
            Check(Player(e.Snapshot()).Stamina!.Current == 100 && e.Snapshot().MortalTrainingWork.Count == 1, "Early completion");
            var resumed = new SimulationEngine(WorldCodec.Clone(e.Snapshot()));
            e.Submit(Train(w, "busy")); Check(!e.Step().Single().Accepted, "Busy training allowed");
            resumed.Step(); resumed.Step(); e.Step();
            Check(Player(resumed.Snapshot()).MortalCultivation!.Experience[MortalAttribute.Intelligence] == 1 && Player(e.Snapshot()).Stamina!.Current == 99, "Resume lost reward");
            var daily = World(); var clock = new SimulationEngine(daily); for (int n = 0; n < 29; n++) clock.Step();
            daily = clock.Snapshot(); daily.MortalActionRules = daily.MortalActionRules! with { DurationTicks = 3, ActionPoints = 3 };
            clock = new(daily); clock.Submit(Train(daily)); clock.Step(); clock.Step(); clock.Step();
            Check(clock.Snapshot().Time!.Charges.Count(c => c.ActorId == daily.ControlledCharacterId) == 1 && Player(clock.Snapshot()).Stamina!.Current == 99, "Cross-day recharged");
        }),
        ("Mortal awakening starts after initiation and awards no extra level", () =>
        {
            var w = World(); w.QiAwakeningRules = w.QiAwakeningRules! with { SuccessProbabilityPerCompletedMeditation = 1 };
            Player(w, a => a with { MortalCultivation = a.MortalCultivation! with { QiInitiationExperience = 99 } });
            w = Run(w, meditate: true); var s = Player(w).MortalCultivation!;
            Check(s.Awakening == QiAwakeningStage.Eligible && s.AwakeningAttempts == 0, "Rolled on threshold completion");
            w = Run(w, "awaken", true); s = Player(w).MortalCultivation!;
            Check(s.Awakening == QiAwakeningStage.Awakened && s.AwakeningAttempts == 1 && s.QiLevel == 0 && s.QiExperience == 0 && s.AttributeGrowth.Count == 0, "Awakening double reward");
            w = Run(w, "qi-xp", true); Check(Player(w).MortalCultivation!.QiExperience == 1, "Awakened training missing");
        }),
        ("Mortal failed awakening retains eligibility and seeded qi growth repeats", () =>
        {
            var w = World(); w.QiAwakeningRules = w.QiAwakeningRules! with { SuccessProbabilityPerCompletedMeditation = 0 };
            Player(w, a => a with { MortalCultivation = a.MortalCultivation! with { QiInitiationExperience = 100, Awakening = QiAwakeningStage.Eligible } });
            w = Run(w, meditate: true); Check(Player(w).MortalCultivation!.Awakening == QiAwakeningStage.Eligible && Player(w).MortalCultivation!.QiInitiationExperience == 100, "Failure cleared progress");
            Player(w, a => a with { MortalCultivation = a.MortalCultivation! with { Awakening = QiAwakeningStage.Awakened, QiExperience = 99 } });
            var x = Run(w, "qi-level", true); var y = Run(WorldCodec.Clone(w), "qi-level", true);
            Check(WorldCodec.Digest(x) == WorldCodec.Digest(y), "Seeded continuation diverged");
            var s = Player(x).MortalCultivation!;
            Check(s.QiLevel == 1 && s.AttributeGrowth.Values.Sum() == 1 && s.AttributeGrowth.Keys.All(k => MortalCultivationCalculator.Aspect(k) == CultivationAspect.Qi), "Qi level wrong");
        }),
        ("Mortal shared validation rejects injured target and spoofed actor", () =>
        {
            var w = World(); Player(w, a => a with { SeverelyInjured = true });
            Check(ActionValidator.Validate(w, Train(w)) is not null, "Severe injury permitted");
            w = World(); Check(ActionValidator.Validate(w, Train(w) with { ResourceId = "Luck" }) is not null, "Direct qi attribute training");
            Check(ActionValidator.Validate(w, Train(w) with { ActorId = w.Characters.First(c => c.Id != w.ControlledCharacterId).Id }) is not null, "Player controls NPC");
            w.MortalActionRules = w.MortalActionRules! with { ActionPoints = 0 };
            bool rejected = false; try { WorldIntegrity.Validate(w); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Invalid AP accepted");
        }),
        ("Mortal attacked training is interrupted without stamina reward or AP refund", () =>
        {
            var w = World(); w.MortalActionRules = w.MortalActionRules! with { DurationTicks = 3, ActionPoints = 3 };
            string enemy = w.Characters.First(c => c.Id != w.ControlledCharacterId && c.MonsterKind == MonsterKind.None).Id;
            var player = Player(w);
            w.Characters = w.Characters.Select(c => c.Id == player.Id ? c with { Hostile = true } :
                c.Id == enemy ? c with { DemoLocationId = player.DemoLocationId, HexPosition = player.HexPosition, RegionId = player.RegionId } : c).ToList();
            var e = new SimulationEngine(w); e.Submit(Train(w)); e.Step();
            e.Submit(new("assault", enemy, player.Id, "combat", 1, 0, DecisionSource.Npc, ActionKind.Engage));
            Check(e.Step().Single().Accepted, "Attack on training defender rejected");
            var final = e.Snapshot();
            Check(final.MortalTrainingWork.Count == 0 && Player(final).Stamina!.Current == 100 && Player(final).MortalCultivation!.Experience.Count == 0, "Interrupted reward paid");
            Check(final.Time!.Charges.Single(c => c.ActorId == player.Id).Cost == 3 && final.Events.Any(ev => ev.Kind == "MortalTrainingInterrupted"), "AP refunded or interruption unlogged");
        }),
        ("Mortal player battle freezes training and catchup completes it once", () =>
        {
            var w = World(); w.MortalActionRules = w.MortalActionRules! with { DurationTicks = 3, ActionPoints = 3 };
            var others = w.Characters.Where(c => c.Id != w.ControlledCharacterId && c.MonsterKind == MonsterKind.None).Take(2).ToArray();
            var player = Player(w); string enemy = others[0].Id, student = others[1].Id;
            w.Characters = w.Characters.Select(c => c.Id == player.Id ? c with { BaseAttack = 100 } :
                c.Id == enemy ? c with { Hostile = true, Health = 40, DemoLocationId = player.DemoLocationId, HexPosition = player.HexPosition, RegionId = player.RegionId } : c).ToList();
            var e = new SimulationEngine(w);
            e.Submit(new("student-training", student, student, "Strength", 1, 0, DecisionSource.Npc, ActionKind.TrainMortalAttribute));
            e.Submit(new("player-battle", player.Id, enemy, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
            Check(e.Step().All(r => r.Accepted), "Battle/training commands rejected");
            w = e.Snapshot(); Check(w.Clock.Tick == 0 && w.MortalTrainingWork.Count == 1, "World training not frozen");
            w.BoardBattle!.PlayerAutoCombat = true; e = new(w);
            for (int n = 0; n < 30 && e.Snapshot().BoardBattle!.Phase == BoardBattlePhase.Active; n++) e.Step(true);
            w = e.Snapshot();
            Check(w.BoardBattle!.Phase == BoardBattlePhase.Finished && w.Clock.Tick == w.Time!.Rules.BattleActionPoints, "Battle catchup clock wrong");
            Check(w.Events.Count(ev => ev.ActionId == "student-training" && ev.Kind == "MortalTrainingCompleted") == 1 &&
                w.Characters.Single(c => c.Id == student).MortalCultivation!.Experience[MortalAttribute.Strength] >= 1, "Training catchup missing/duplicated");
        }),
        ("Mortal independent targets keep leftovers and configured multi level qi gains", () =>
        {
            var w = World(); var r = w.MortalTrainingRules!;
            var s = MortalCultivationCalculator.GainAttributeExperience(new(), MortalAttribute.Intelligence, 99, r);
            s = MortalCultivationCalculator.GainAttributeExperience(s, MortalAttribute.Willpower, 100, r);
            Check(s.SpiritLevel == 1 && s.Experience[MortalAttribute.Intelligence] == 99 && s.AttributeGrowth.GetValueOrDefault(MortalAttribute.Intelligence) == 0, "Target experience mixed");
            Player(w, a => a with { MortalCultivation = a.MortalCultivation! with { Awakening = QiAwakeningStage.Awakened, QiInitiationExperience = 100 } });
            w.MortalTrainingRules = r with { ExperiencePerAction = 2200 };
            w = Run(w, meditate: true); s = Player(w).MortalCultivation!;
            Check(s.QiLevel == 20 && s.AttributeGrowth.Values.Sum() == 20 && s.QiExperience == 0, "Multi level qi point accounting wrong");
        }),
        ("Mortal autonomous growth and new save preserve mode", () =>
        {
            var w = MortalCultivationScenario.Create(); var e = new SimulationEngine(w);
            for (int n = 0; n < 120; n++) e.Step(true);
            var final = e.Snapshot();
            Check(final.Clock.Tick > 67, "Simulation did not pass reported tick 67");
            Check(final.PartyLoot.Any(l => l.ResourceId == final.RecoveryResourceId), "Regression did not exercise party medicine loot");
            Console.WriteLine($"MORTAL_LONG_RUN Tick={final.Clock.Tick} PartyMedicineLoot={final.PartyLoot.Count(l => l.ResourceId == final.RecoveryResourceId)} FirstMedicineLootTick={final.PartyLoot.First(l => l.ResourceId == final.RecoveryResourceId).Tick}");
            Check(final.Events.Any(ev => ev.Kind == "MortalTrainingCompleted" && ev.Detail.StartsWith(w.ControlledCharacterId + ":")), "Player did not auto train");
            Check(final.Events.Any(ev => ev.Kind == "MortalTrainingCompleted" && !ev.Detail.StartsWith(w.ControlledCharacterId + ":")), "NPC did not auto train");
            Check(final.Time!.Charges.Any(c => c.Day == 1), "AP day did not progress");
            var fresh = NewGameFactory.CreateLike(final, "新凡人");
            Check(fresh.MortalActionRules is not null && fresh.Characters.Where(c => c.MortalCultivation is not null).All(c => c.MortalCultivation!.AttributeGrowth.Count == 0), "New save reset/mode failed");
        })
    };
}
