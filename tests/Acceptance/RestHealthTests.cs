using System.Text.Json.Nodes;
using Cultivation.Domain;
using Cultivation.Simulation;

internal static class RestHealthTests
{
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static WorldState World(int health = 75, int stamina = 100)
    {
        var w = GrowthScenario.Create();
        w.Characters = w.Characters.Select(c => c.Id == "player" ? c with { Health = health, Stamina = new(stamina) } : c).ToList();
        return w;
    }
    private static ActionIntent Rest(string actor = "player", DecisionSource source = DecisionSource.Player) =>
        new("health-rest:" + actor, actor, actor, "stamina", 1, 0, source, ActionKind.Rest);
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("Rest heals from next tick even at full stamina without consuming pills", () =>
        {
            var w = World(); var e = new SimulationEngine(w); long pills = Inventory.Balance(w, "player", "pill");
            e.Submit(Rest()); Check(e.Step().Single().Accepted, "Full stamina injured rest rejected");
            Check(e.Snapshot().Characters.Single(c => c.Id == "player").Health == 75, "Healed on start tick");
            e.Step(); Check(e.Snapshot().Characters.Single(c => c.Id == "player").Health == 85, "Recovery rate wrong");
            e.Step(); e.Step(); var end = e.Snapshot(); var actor = end.Characters.Single(c => c.Id == "player");
            Check(actor.Health == 100 && actor.Stamina is { Current: 100, Resting: false }, "Rest did not clamp and end");
            Check(Inventory.Balance(end, "player", "pill") == pills && !end.Ledger.Any(l => l.Sequence >= w.NextSequence && l.From == "player"), "Rest charged resources");
            Check(ActionValidator.Validate(end, Rest()) is not null, "Both full still can rest");
        }),
        ("Rest waits for both resources and resumes exactly after save", () =>
        {
            var e = new SimulationEngine(World(40, 70)); e.Submit(Rest()); e.Step(); e.Step();
            Check(e.Snapshot().Characters.Single(c => c.Id == "player").Stamina!.Resting, "Ended when stamina filled before HP");
            var resume = new SimulationEngine(WorldCodec.Clone(e.Snapshot()));
            for (int n = 0; n < 6; n++) { e.Step(); resume.Step(); }
            Check(WorldCodec.Digest(e.Snapshot()) == WorldCodec.Digest(resume.Snapshot()), "Save duplicated recovery");
            Check(e.Snapshot().Characters.Single(c => c.Id == "player") is { Health: 100, Stamina.Resting: false }, "Rest never completed");
        }),
        ("S02 effective recovery attributes independently affect normal rest", () =>
        {
            var world = World(40, 40);
            var config = GameConfiguration.Find().Read<DemoAttributeRules>(DemoAttributeRules.ConfigurationPath);
            world.DemoAttributes = config with
            {
                Attributes = config.Attributes.Select(rule => rule.Id switch
                {
                    DemoAttribute.StaminaRecovery => rule with { BaseValue = 20 },
                    DemoAttribute.HealthRecovery => rule with { BaseValue = 5 },
                    _ => rule
                }).ToArray()
            };
            var actor = world.Characters.Single(character => character.Id == "player");
            int normal = StaminaCalculator.Recovery(actor, world.StaminaRules!);
            Check(StaminaCalculator.Status(world, actor)!.RecoveryPerTick == normal * 2,
                "The normal status read an unadjusted recovery rate");
            var engine = new SimulationEngine(world);
            engine.Submit(Rest());
            Check(engine.Step().Single().Accepted, "Normal rest was rejected");
            engine = new SimulationEngine(WorldCodec.Clone(engine.Snapshot()));
            engine.Step();
            var restored = engine.Snapshot().Characters.Single(character => character.Id == "player");
            Check(restored.Health == 45 && restored.Stamina!.Current == Math.Min(100, 40 + normal * 2),
                "Independent health or stamina recovery did not survive a mid-rest save");
            world.DemoAttributes = world.DemoAttributes with { RestRecoveryReference = null };
            Check(StaminaCalculator.Status(world, actor)!.RecoveryPerTick == normal &&
                StaminaCalculator.HealthRecovery(world, actor, world.StaminaRules!) == 10, "Old snapshot recovery changed");
        }),
        ("S02 first realm rest replenishes only the unlocked true qi pool", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("真元回復", 73419, role);
            int index = world.Characters.FindIndex(person => person.Id == world.ControlledCharacterId);
            var actor = world.Characters[index];
            var cultivation = actor.MortalCultivation!;
            Check(cultivation.DemoLife!.TrueQi is null && !StaminaActions.NeedsTrueQiRest(world, actor),
                "Recovery opened a mortal true qi pool");
            world.Characters[index] = actor with
            {
                Health = 100,
                Mindset = 100,
                Stamina = actor.Stamina! with { Current = 100 },
                MortalCultivation = cultivation with
                {
                    Stage = CultivationStage.Cultivator,
                    Awakening = QiAwakeningStage.Awakened,
                    QiInitiationExperience = world.MortalActionRules!.InitiationExperienceRequired,
                    DemoLife = cultivation.DemoLife with { TrueQi = 2, VitalityLimit = world.Time!.DemoLifeRules!.FirstRealmYears }
                }
            };
            var engine = new SimulationEngine(world);
            engine.Submit(Rest(actor.Id));
            long step = DiscreteTime.SecondsPerStep(world);
            engine.AdvanceTo(step);
            var checkpoint = engine.Snapshot();
            var resting = checkpoint.Characters[index];
            Check(resting.MortalCultivation!.DemoLife!.TrueQi == 4 && resting.Stamina is { Current: 100, Resting: true } &&
                resting.Health == 100, "The true qi recovery did not use its independent real rest event");
            var resumed = new SimulationEngine(WorldCodec.Clone(checkpoint));
            resumed.AdvanceTo(step * 12);
            var settled = resumed.Snapshot();
            Check(settled.Characters[index].MortalCultivation!.DemoLife!.TrueQi == 10 &&
                settled.Characters[index].Stamina is { Current: 100, Resting: false } &&
                settled.Events.Count(item => item.Kind == "RestTrueQiRecovered") == 4,
                "Mid-rest reload duplicated a pulse or failed to stop at the true qi cap");
            world.DemoAttributes = world.DemoAttributes! with { TrueQiRestMultiplier = null };
            Check(ActionValidator.Validate(world, Rest(actor.Id)) is not null, "An old snapshot gained true qi rest eligibility");
        }),
        ("S02 effective physical efficiency is shared by activity validation and settlement", () =>
        {
            var world = World(100, 6);
            var config = GameConfiguration.Find().Read<DemoAttributeRules>(DemoAttributeRules.ConfigurationPath);
            world.DemoAttributes = config with
            {
                Attributes = config.Attributes.Select(rule => rule.Id == DemoAttribute.PhysicalEfficiency
                    ? rule with { BaseValue = 20 } : rule).ToArray()
            };
            int index = world.Characters.FindIndex(person => person.Id == world.ControlledCharacterId);
            var actor = world.Characters[index];
            var map = world.HexMap!;
            var home = HexNavigation.Position(map, actor);
            var target = map.Tiles.First(tile => tile.Coord.IsAdjacentTo(home) && HexNavigation.Passable(tile) &&
                HexNavigation.CrossingStamina(map, home, tile.Coord) == 0);
            var travel = new ActionIntent("s02-efficient-travel", actor.Id, target.Coord.ToString(), "travel", 1, 0,
                DecisionSource.Player, ActionKind.Travel);
            var legacy = WorldCodec.Clone(world);
            legacy.DemoAttributes = legacy.DemoAttributes! with { PhysicalEffortReference = null };
            string? oldError = ActionValidator.Validate(legacy, travel), actualError = ActionValidator.Validate(world, travel);
            Check(oldError is not null && actualError is null,
                $"The enabled efficiency did not affect travel validation. Legacy={oldError}, current={actualError}");
            var engine = new SimulationEngine(world);
            engine.Submit(travel);
            Check(engine.Step().Single().Accepted, "Efficient travel was rejected through the normal entrance");
            for (int tick = 0; tick < 30 && engine.Snapshot().Scheduled.Count > 0; tick++) engine.Step();
            var completed = engine.Snapshot();
            Check(completed.Characters[index].Stamina is { Current: 1, Unconscious: false } &&
                completed.Events.Count(item => item.ActionId == travel.Id && item.Kind == "StaminaSpent") == 1,
                "Activity settlement did not use the same adjusted cost exactly once");
        }),
        ("Rest never heals zero HP or during legacy and board combat", () =>
        {
            var w = World(0); w.Characters = w.Characters.Select(c => c.Id == "player" ? c with { Stamina = c.Stamina! with { Resting = true } } : c).ToList();
            var e = new SimulationEngine(w); e.Step(); Check(e.Snapshot().Characters.Single(c => c.Id == "player").Health == 0, "Rest revived actor");
            w = World(50); w.Characters = w.Characters.Select(c => c.Id == "player" ? c with { Stamina = c.Stamina! with { Resting = true } } : c).ToList();
            w.Combats.Add(new("rest-combat", "player", "npc:00", 0, 2)); e = new(w); e.Step();
            Check(e.Snapshot().Characters.Single(c => c.Id == "player").Health == 50, "Rest healed during old combat");
            w = BoardBattleScenario.Create(); w.StaminaRules = new(HealthRecoveryPerTick: 10);
            w.Characters = w.Characters.Select(c => c with { Health = c.Id == "player" ? 50 : 100, Stamina = new(100, true) }).ToList();
            e = new(w); e.Step(); Check(e.Snapshot().Characters.Single(c => c.Id == "player").Health == 50, "Rest healed during board combat");
        }),
        ("Injured NPCs rest autonomously and old saves retain no healing", () =>
        {
            var w = World(); w.Characters = w.Characters.Select(c => c.Id == "npc:00" ? c with { Health = 90, Stamina = new(100) } : c).ToList();
            var e = new SimulationEngine(w); e.Step(true);
            Check(e.Snapshot().Characters.Single(c => c.Id == "npc:00").Stamina!.Resting, "Injured NPC did not rest");
            e.Step(true); Check(e.Snapshot().Characters.Single(c => c.Id == "npc:00").Health == 100, "NPC rest did not heal");
            var json = JsonNode.Parse(WorldCodec.Serialize(World()))!;
            json["StaminaRules"]!.AsObject().Remove("HealthRecoveryPerTick");
            var old = WorldCodec.Deserialize(json.ToJsonString());
            Check(old.StaminaRules!.HealthRecoveryPerTick == 0, "Old file changed healing rules");
            Check(ActionValidator.Validate(old, Rest()) is not null, "Legacy full-stamina rest changed");
        })
    };
}

