using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

internal static class MortalCultivationTests
{
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    private static void Reject(Action action, string? field = null)
    {
        try { action(); }
        catch (InvalidDataException e) { Check(field is null || e.Message.Contains(field), "Missing field diagnostic"); return; }
        throw new Exception("Invalid mortal state/rules accepted");
    }
    private static MortalTrainingRules Rules => MortalCultivationConfiguration.Read(GameConfiguration.Find()).Training;
    private static WorldState World()
    {
        var w = DemoWorld.Create();
        var r = MortalCultivationConfiguration.Read(GameConfiguration.Find());
        w.MortalTrainingRules = r.Training; w.QiAwakeningRules = r.Awakening;
        w.Characters = w.Characters.Select(c => c with { MortalCultivation = new() }).ToList();
        return w;
    }

    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("S03 the year boundary permanently ends a natural lifespan without treating low vitality as death", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Natural lifespan", 73419, role);
            var calendar = world.Time!.Rules;
            PlayerControl.EnableFresh(world);
            int playerIndex = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var player = world.Characters[playerIndex];
            var cultivation = player.MortalCultivation!;
            var life = cultivation.DemoLife!;
            var successor = world.Characters.FindIndex(actor => actor.Id == "npc:method-trainee");
            var candidate = world.Characters[successor];
            var otherLife = candidate.MortalCultivation!.DemoLife!;
            world.Characters[playerIndex] = player with { MortalCultivation = cultivation with
            {
                DemoLife = life with { BirthYear = 2 - life.MortalBaseYears }
            }};
            world.Characters[successor] = candidate with { MortalCultivation = candidate.MortalCultivation with
            {
                DemoLife = otherLife with { VitalityLimit = 0 }
            }};
            world.PlayerAutoSchedule = false;
            long finalTick = 4L * calendar.DaysPerSeason * calendar.TicksPerDay;
            long boundary = finalTick * DiscreteTime.SecondsPerStep(world);
            var engine = new SimulationEngine(world);
            while (engine.WorldTimeSeconds < boundary - 1)
            {
                var previous = engine.WorldTimeSeconds;
                var next = engine.AdvanceTo(boundary - 1);
                Check(next.WorldTime > previous, $"The simulation stopped before the boundary: {next}");
            }
            Check(!engine.RequiresControlSelection, "The character died before the year boundary");
            var beforeDeath = engine.Snapshot();
            Check(engine.ObserveWorldAfterNaturalDeath(boundary) is null && engine.WorldTimeSeconds == boundary - 1,
                "The diagnostic observation advanced a living player");
            var expired = engine.AdvanceTo(boundary + 1);
            var dead = engine.Snapshot();
            Check(expired.Reason == AdvanceStopReason.ControlRequired && expired.WorldTime == boundary &&
                dead.Characters[playerIndex] is { Health: 0, SeverelyInjured: false } &&
                dead.Characters[playerIndex].MortalCultivation!.DemoLife!.NaturalDeathAtTick == finalTick &&
                dead.Events.Count(item => item.Kind == "NaturalDeath" && item.Detail == player.Id) == 1 &&
                dead.Characters[successor].Health > 0, $"The year boundary did not settle only the expired lifespan: {expired}");
            var withoutGrantMode = WorldCodec.Clone(dead);
            withoutGrantMode.Time!.PlayerControl = null;
            Check(PlayerControl.NeedsSelection(withoutGrantMode), "Normal Demo did not pause for its dead player");
            var file = Path.Combine(Path.GetTempPath(), $"s03-natural-death-{Guid.NewGuid():N}.sqlite");
            SimulationEngine restored;
            try
            {
                var store = WorldStores.ForPath(file);
                store.Save(file, dead);
                var loaded = store.Load(file);
                Check(WorldCodec.Digest(dead) == WorldCodec.Digest(loaded), "SQLite changed the existing world after death");
                restored = new SimulationEngine(loaded);
                var observer = new SimulationEngine(loaded);
                long nextTick = boundary + DiscreteTime.SecondsPerStep(loaded);
                Check(observer.AdvanceTo(nextTick, autonomous: true).Reason == AdvanceStopReason.ControlRequired,
                    "A restored dead player did not pause the normal game");
                observer.ScheduleWorldSignal(nextTick, "mortality-observer", "after natural death");
                Check(observer.ObserveWorldAfterNaturalDeath(nextTick) is { Reason: AdvanceStopReason.TargetReached } result &&
                    result.WorldTime == nextTick && observer.RequiresControlSelection,
                    "Observation could not process a world event without clearing the player's selection requirement");
                var observed = observer.Snapshot();
                Check(observed.ControlledCharacterId == player.Id && !observed.PlayerAutoSchedule &&
                    observed.Characters[playerIndex].MortalCultivation!.DemoLife!.NaturalDeathAtTick == finalTick &&
                    Inventory.Balance(observed, player.Id, "spirit-stone") == Inventory.Balance(loaded, player.Id, "spirit-stone") &&
                    observed.Events.Count(item => item.Kind == "NaturalDeath" && item.Detail == player.Id) == 1 &&
                    observed.Events.Any(item => item.Kind == "WorldSignal" && item.Detail.Contains("after natural death")),
                    "Observation changed the dead player's control or estate, or skipped the scheduled world event");
            }
            finally
            {
                if (File.Exists(file)) File.Delete(file);
            }
            Check(restored.RequiresControlSelection && !PlayerControl.CanSelect(dead, player.Id) &&
                Inventory.Balance(dead, player.Id, "spirit-stone") == Inventory.Balance(world, player.Id, "spirit-stone"),
                "Reload revived the character or moved assets without inheritance");
            Check(restored.SwitchControlledCharacter(candidate.Id, paused: true).Accepted, "Existing qualified control switch did not resume");
            restored.AdvanceTo(boundary + 2);
            Check(restored.Snapshot().Events.Count(item => item.Kind == "NaturalDeath" && item.Detail == player.Id) == 1,
                "Natural death was settled twice after restoring and selecting another character");

            var output = Directory.CreateTempSubdirectory("s10-mortality-soak-");
            try
            {
                var seedDirectory = output.CreateSubdirectory("seed-73419");
                string checkpoint = Path.Combine(seedDirectory.FullName, "d11-current.sqlite");
                var store = WorldStores.ForPath(checkpoint);
                beforeDeath.Time!.PlayerControl = null;
                store.Save(checkpoint, beforeDeath);
                Cultivation.Headless.DemoSoak.Run(output.FullName, 73419, 1, checkpointDays: 30);
                string milestone = Path.Combine(seedDirectory.FullName, "year-1.sqlite");
                string report = Path.Combine(seedDirectory.FullName, $"day-{4 * calendar.DaysPerSeason:D6}.json");
                Cultivation.Headless.DemoSoakAudit.CheckpointReport(milestone, report);
                var sealedWorld = store.Load(milestone);
                Check(sealedWorld.ControlledCharacterId == player.Id &&
                    sealedWorld.Characters[playerIndex].MortalCultivation!.DemoLife!.NaturalDeathAtTick == finalTick &&
                    Inventory.Balance(sealedWorld, player.Id, "spirit-stone") == Inventory.Balance(dead, player.Id, "spirit-stone"),
                    "The unattended year milestone changed the deceased controller or their balance");
            }
            finally { output.Delete(recursive: true); }
        }),
        ("S03 first breakthrough uses awakening, keeps foundations and extends lifespan with bonuses", () =>
        {
            var world = FirstRealmFixture();
            var rules = world.Time!.DemoLifeRules!;
            int playerIndex = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var player = world.Characters[playerIndex];
            var initial = player.MortalCultivation!;
            var request = DemoBreakthroughActions.Intent(world, "first-realm-attempt");
            Check(ActionValidator.Validate(world, request) is not null, "An unawakened mortal passed the prerequisite");
            Check(rules.SuccessChance(initial with { BodyLevel = 10 }) > rules.SuccessChance(initial),
                "Higher foundations did not raise the chance");
            const int bonusYears = 35;
            var readyState = initial with
            {
                Awakening = QiAwakeningStage.Awakened, QiInitiationExperience = world.MortalActionRules!.InitiationExperienceRequired,
                DemoLife = initial.DemoLife! with { AdditionalYears = bonusYears, VitalityLimit = initial.DemoLife.VitalityLimit + bonusYears }
            };
            world.Characters[playerIndex] = player with { MortalCultivation = readyState };
            world.Time.DemoLifeRules = rules with { BaseChance = 1, MaximumChance = 1 };
            var beforeLife = DemoBreakthroughActions.Life(world, world.Characters[playerIndex])!.Value;
            Check(beforeLife.Limit is >= 85 and <= 135 && beforeLife.Age is >= 18 and <= 30, "Invalid initial lifespan or age");
            var engine = new SimulationEngine(world);
            Check(ActionValidator.Validate(world, request) is null, "Awakened actor with zero roots was rejected");
            engine.Submit(request);
            engine.AdvanceTo(0);
            var pending = engine.Snapshot();
            var work = pending.Time!.Deferred.Single(item => item.Intent.Id == request.Id);
            long due = work.DueAtSeconds ?? work.DueTick * DiscreteTime.SecondsPerStep(world);
            string directory = Path.Combine(Path.GetTempPath(), "s03-first-realm-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "attempt.sqlite");
            try
            {
                var store = new SqliteWorldStore();
                store.Save(path, pending);
                var resumed = new SimulationEngine(store.Load(path));
                engine.AdvanceTo(due);
                resumed.AdvanceTo(due);
                var result = resumed.Snapshot();
                var ascended = result.Characters[playerIndex];
                var stage = ascended.MortalCultivation!;
                var afterLife = DemoBreakthroughActions.Life(result, ascended)!.Value;
                Check(WorldCodec.Digest(engine.Snapshot()) == WorldCodec.Digest(result) &&
                    result.Events.Count(item => item.ActionId == request.Id && item.Kind == "FirstRealmBreakthroughSucceeded") == 1,
                    "Breakthrough changed after restoring the paid attempt");
                Check(stage.Stage == CultivationStage.Cultivator && stage.DemoLife!.TrueQi > 0 &&
                    stage.SpiritLevel == readyState.SpiritLevel && stage.BodyLevel == readyState.BodyLevel &&
                    stage.QiLevel == readyState.QiLevel && stage.BaseAttributes.SequenceEqual(readyState.BaseAttributes) &&
                    stage.DemoLife.AdditionalYears == bonusYears && afterLife.Limit == rules.FirstRealmYears + bonusYears &&
                    afterLife.Limit - beforeLife.Limit == afterLife.Vitality - beforeLife.Vitality,
                    "Breakthrough altered foundations, bonus life or the 1:1 vitality extension");
                var obsoleteTraining = new ActionIntent("first-realm-old-training", player.Id, player.Id,
                    "Intelligence", 1, 0, DecisionSource.Player, ActionKind.TrainMortalAttribute);
                Check(ActionValidator.Validate(result, obsoleteTraining) is not null, "First realm still trained as mortal");
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
                Directory.Delete(directory);
            }
        }),
        ("S03 failed first breakthrough consumes the attempt once and permits a new attempt", () =>
        {
            var world = FirstRealmFixture();
            var rules = world.Time!.DemoLifeRules!;
            int playerIndex = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var player = world.Characters[playerIndex];
            world.Characters[playerIndex] = player with { MortalCultivation = player.MortalCultivation! with
            {
                Awakening = QiAwakeningStage.Awakened,
                QiInitiationExperience = world.MortalActionRules!.InitiationExperienceRequired
            }};
            world.Time.DemoLifeRules = rules with { BaseChance = 0, MaximumChance = 0 };
            var request = DemoBreakthroughActions.Intent(world, "first-realm-failure");
            var engine = new SimulationEngine(world);
            engine.Submit(request);
            long duration = rules.AttemptActionPoints * DiscreteTime.SecondsPerStep(world);
            engine.AdvanceTo(duration);
            var after = engine.Snapshot();
            Check(after.Characters[playerIndex] is { MortalCultivation.Stage: CultivationStage.Mortal } stillMortal &&
                stillMortal.Health == player.Health - rules.FailureHealthCost &&
                after.Time!.Charges.Single(charge => charge.ActionId == request.Id).Cost == rules.AttemptActionPoints &&
                after.Events.Count(item => item.ActionId == request.Id && item.Kind == "FirstRealmBreakthroughFailed") == 1 &&
                ActionValidator.Validate(after, request with { Id = "new-first-realm-attempt" }) is null,
                "Unsuccessful attempt did not preserve retry, consume its cost, or apply its health consequence");
        }),
        ("S02 Demo derives 39 attributes from the saved roots and describes adjustments", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("三系屬性", 73419, role);
            var rules = world.DemoAttributes ?? throw new InvalidOperationException("Demo omitted attribute rules");
            Check(rules.Attributes.GroupBy(rule => rule.PrimaryAspect).Select(group => group.Count()).SequenceEqual(new[] { 13, 13, 13 }),
                "The configuration did not expose thirteen attributes per foundation");
            var actor = world.Characters.Single(item => item.Id == world.ControlledCharacterId);
            var state = actor.MortalCultivation! with
            {
                SpiritLevel = 3, BodyLevel = 5, QiLevel = 7,
                BaseAttributes = new() { [MortalAttribute.Strength] = 12 },
                AttributeGrowth = new() { [MortalAttribute.Strength] = 2 }
            };
            actor = actor with
            {
                MortalCultivation = state,
                CurrentAttributeModifiers = new() { ["裝備"] = new() { [MortalAttribute.Strength] = 2 } }
            };
            var physical = rules.Attributes.Single(rule => rule.Id == DemoAttribute.PhysicalAttack);
            var value = DemoAttributeCalculator.Value(actor, physical, [new("傷勢", -1, -10), new("功法", 0, 20, Persistent: true)]);
            Check(value is { StartingValue: 12, FoundationBonus: 7, BaseValue: 19, EffectiveValue: 22 } &&
                value.Sources.Select(source => source.Source).SequenceEqual(new[] { "裝備", "傷勢", "功法" }) &&
                value.Sources[^1].Persistent && actor.MortalCultivation == state, "Attribute sources or calculation changed foundations");
            var trueQi = rules.Attributes.Single(rule => rule.Id == DemoAttribute.TrueQi);
            Check(DemoAttributeCalculator.Value(actor, trueQi).EffectiveValue == 0, "Mortal true Qi was enabled");
            var cultivator = actor with { MortalCultivation = state with { Stage = CultivationStage.Cultivator } };
            Check(DemoAttributeCalculator.Value(cultivator, trueQi).EffectiveValue == trueQi.BaseValue + 7,
                "Cultivator true Qi did not use the Qi foundation");
            var restored = WorldCodec.Clone(world);
            Check(restored.DemoAttributes!.Attributes.SequenceEqual(rules.Attributes) && DemoWorld.Create().DemoAttributes is null,
                "Rules did not round-trip, or a legacy world unexpectedly enabled the candidate");
            Reject(() => new DemoAttributeRules(rules.Attributes[..38]).Validate(), "39");
        }),
        ("S02 actual weapon changes appear in the physical attributes and retain their source", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("裝備來源", 73419, role);
            var progression = world.Advancement!;
            var attack = world.DemoAttributes!.Attributes.Single(rule => rule.Id == DemoAttribute.PhysicalAttack);
            var defense = world.DemoAttributes.Attributes.Single(rule => rule.Id == DemoAttribute.PhysicalDefense);
            var player = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
            string weaponName = world.Items.Single(item => item.Id == progression.WeaponId).Name;
            if (Inventory.Balance(world, player.Id, progression.WeaponId) == 0)
                world.Ledger.Add(new(world.NextSequence++, 0, "attribute-weapon-stock", "$genesis", player.Id,
                    progression.WeaponId, 1, "Genesis"));
            var originalAttack = DemoAttributeCalculator.Value(world, player, attack);
            var originalDefense = DemoAttributeCalculator.Value(world, player, defense);
            var engine = new SimulationEngine(world);
            Equip(ActionKind.EquipWeapon, "attribute-equip");
            var equipped = WorldCodec.Clone(engine.Snapshot());
            var wearer = equipped.Characters.Single(actor => actor.Id == player.Id);
            var equipmentAttack = DemoAttributeCalculator.Value(equipped, wearer, attack);
            var equipmentDefense = DemoAttributeCalculator.Value(equipped, wearer, defense);
            Check(equipmentAttack.EffectiveValue == originalAttack.EffectiveValue + progression.WeaponAttack &&
                equipmentDefense.EffectiveValue == originalDefense.EffectiveValue + progression.WeaponDefense &&
                equipmentAttack.Sources.Any(source => source.Source == weaponName && source.Flat == progression.WeaponAttack),
                "Equipped weapon bonus or its source disagrees with the authoritative equipment state");
            Check(DemoAttributeCalculator.Value(equipped, wearer with { LegacyWeaponBroken = true }, attack).EffectiveValue ==
                originalAttack.EffectiveValue, "The displayed bonus ignored the weapon's broken state");
            Equip(ActionKind.UnequipWeapon, "attribute-unequip");
            var removed = engine.Snapshot();
            var nonWearer = removed.Characters.Single(actor => actor.Id == player.Id);
            Check(DemoAttributeCalculator.Value(removed, nonWearer, attack).EffectiveValue == originalAttack.EffectiveValue &&
                DemoAttributeCalculator.Value(removed, nonWearer, defense).EffectiveValue == originalDefense.EffectiveValue,
                "Unequipping left a stale effective attribute");

            void Equip(ActionKind kind, string id)
            {
                var state = engine.Snapshot();
                var intent = new ActionIntent(id, player.Id, player.Id, progression.WeaponId, 1, 0, DecisionSource.Player, kind);
                Check(ActionValidator.Validate(state, intent) is null, "The normal weapon command was rejected");
                engine.Submit(intent);
                engine.AdvanceTo(engine.WorldTimeSeconds!.Value +
                    Math.Max(1, TimeActions.Cost(state, intent)) * DiscreteTime.SecondsPerStep(state));
            }
        }),
        ("D04 vitality covers every threshold, exhaustion, natural death and extension",()=>{
            var rules=GameConfiguration.Find().Read<DemoVitalityRules>(DemoVitalityRules.ConfigurationPath);
            var example=new DemoLifeSpan(20,100,80);
            Check(rules.TrainingMultiplier(example)==1.3m && example.RemainingLife==80 &&
                example.RemainingVitality==60 && example.Extend(10)==new DemoLifeSpan(20,110,90),"Vitality example failed");
            for(int percent=10;percent<=90;percent+=10)
            {
                var boundary=new DemoLifeSpan(1000,1100,1000+percent);
                decimal expected=0.6m+percent/100m;
                Check(rules.TrainingMultiplier(boundary)==expected &&
                    rules.TrainingMultiplier(boundary with {Age=boundary.Age+1})==expected-0.1m,"Wrong vitality threshold");
            }
            Check(rules.TrainingMultiplier(new(0,100,100))==1.5m && rules.TrainingMultiplier(new(99,200,100))==0.6m &&
                rules.TrainingMultiplier(new(10,100,0))==0.5m && !new DemoLifeSpan(80,100,80).NaturalDeath &&
                new DemoLifeSpan(100,100,80).NaturalDeath,"Incorrect exhaustion or death");
            Reject(()=>rules.TrainingMultiplier(new(20,60,80)),"vitality");
        }),
        ("D04 candidate thresholds use exact ceiling, compound across layers and exceed machine integers",()=>{
            var curves=GameConfiguration.Find().Read<DemoExperienceCurve[]>(DemoExperienceCurve.ConfigurationPath);
            Check(curves.Length==2,"Missing Demo comparison curve");
            foreach(var curve in curves)
            {
                var values=curve.Thresholds(10).Take(200).ToArray();
                Check(values[0]==100 && values.Zip(values.Skip(1)).All(p=>p.Second>p.First),"Non-increasing threshold");
                Check(values[10]==(curve.Name=="A"?2758:109952),"Incorrect first cross-layer threshold");
                Check(values[^1]>long.MaxValue,"Curve overflowed at high level");
            }
            Reject(()=>{_=(curves[0] with {LevelDenominator=0}).Thresholds(10).First();},"ratio");
        }),
        ("Mortal configured rules and independent layer thresholds", () =>
        {
            var r = Rules;
            Check(r.StaminaCostPerAction == 1 && r.ExperiencePerAction == 1 && r.FreePointsPerLevel == 0, "Confirmed values missing");
            foreach (var (level, expected) in new[] { (0L,100L),(9L,100L),(10L,120L),(19L,120L),(20L,144L),(30L,173L) })
                Check(MortalCultivationCalculator.Threshold(level, r) == expected, "Layer threshold wrong");
            Check(MortalCultivationCalculator.Threshold(10, r with { BaseExperiencePerLevel = 200 }) == 240, "Config ignored");
        }),
        ("Mortal target growth crosses layers without duplicated points", () =>
        {
            var r = Rules;
            var s = MortalCultivationCalculator.GainAttributeExperience(new(), MortalAttribute.Intelligence, 990, r);
            Check(s.SpiritLevel == 9 && s.Experience[MortalAttribute.Intelligence] == 90, "Pre-layer state wrong");
            var crossed = MortalCultivationCalculator.GainAttributeExperience(s, MortalAttribute.Intelligence, 20, r);
            Check(crossed.SpiritLevel == 10 && crossed.BodyLevel == 0 && crossed.QiLevel == 0 &&
                crossed.AttributeGrowth[MortalAttribute.Intelligence] == 10 && crossed.Experience[MortalAttribute.Intelligence] == 10, "Cross-layer reward wrong");
            Check(s.SpiritLevel == 9 && s.AttributeGrowth[MortalAttribute.Intelligence] == 9, "Pure calculator mutated input");
            var continued = MortalCultivationCalculator.GainAttributeExperience(crossed, MortalAttribute.Strength, 100, r);
            Check(continued.BodyLevel == 1 && continued.SpiritLevel == 10 && continued.AttributeGrowth[MortalAttribute.Strength] == 1, "Aspects mixed");
        }),
        ("Mortal missing and illegal config fields rejected with paths", () =>
        {
            var rules = Rules;
            Reject(() => MortalCultivationConfiguration.ValidateTraining(rules with { LevelsPerLayer = 0 }), "LevelsPerLayer");
            Reject(() => MortalCultivationConfiguration.ValidateTraining(rules with { ExperiencePerAction = 0 }), "ExperiencePerAction");
            Reject(() => MortalCultivationConfiguration.ValidateTraining(rules with { FreePointsPerLevel = 1 }), "FreePointsPerLevel");
            var qi = MortalCultivationConfiguration.Read(GameConfiguration.Find()).Awakening;
            Reject(() => MortalCultivationConfiguration.ValidateAwakening(qi with { SuccessProbabilityPerCompletedMeditation = 1.01m }), "SuccessProbability");
            Reject(() => MortalCultivationConfiguration.ValidateAwakening(qi with { PityEnabled = true }), "PityEnabled");
            string folder = Path.Combine(Path.GetTempPath(), "mortal-config-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(folder, "cultivation"));
            try
            {
                File.WriteAllText(Path.Combine(folder, "cultivation", "mortal-training.json"), "{}");
                Reject(() => MortalCultivationConfiguration.Read(new(folder)), "StaminaCostPerAction");
                File.WriteAllText(Path.Combine(folder, "cultivation", "mortal-training.json"), "{\"Unexpected\":1}");
                Reject(() => MortalCultivationConfiguration.Read(new(folder)), "mortal-training.json");
                File.Copy(Path.Combine(GameConfiguration.Find().DirectoryPath, "cultivation", "mortal-training.json"), Path.Combine(folder, "cultivation", "mortal-training.json"), true);
                File.WriteAllText(Path.Combine(folder, "cultivation", "qi-awakening.json"), "{}");
                Reject(() => MortalCultivationConfiguration.Read(new(folder)), "qi-awakening.json");
            }
            finally { Directory.Delete(folder, true); }
        }),
        ("Mortal snapshot isolation and legacy mode preservation", () =>
        {
            var legacy = DemoWorld.Create();
            var old = WorldCodec.Clone(legacy);
            Check(old.MortalTrainingRules is null && old.Characters.All(c => c.MortalCultivation is null), "Legacy mode changed");
            var w = World();
            var actor = w.Characters[0];
            w.Characters[0] = actor with { MortalCultivation = MortalCultivationCalculator.GainAttributeExperience(actor.MortalCultivation!, MortalAttribute.Intelligence, 123, w.MortalTrainingRules!) };
            var clone = WorldCodec.Clone(w);
            WorldIntegrity.Validate(clone);
            Check(clone.Characters[0].MortalCultivation!.Experience[MortalAttribute.Intelligence] == 23, "Experience lost");
            w.MortalTrainingRules = w.MortalTrainingRules! with { BaseExperiencePerLevel = 200 };
            w.Characters[0].MortalCultivation!.Experience[MortalAttribute.Intelligence] = 99;
            Check(clone.MortalTrainingRules!.BaseExperiencePerLevel == 100 && clone.Characters[0].MortalCultivation!.Experience[MortalAttribute.Intelligence] == 23, "Snapshot shares mutable state");
        }),
        ("Mortal integrity rejects orphan growth and hostile overflow", () =>
        {
            var w = World();
            w.Characters[0] = w.Characters[0] with { MortalCultivation = new() { SpiritLevel = 1 } };
            Reject(() => WorldIntegrity.Validate(w));
            w = World(); w.MortalTrainingRules = null;
            Reject(() => WorldIntegrity.Validate(w));
            w = World();
            w.Characters[0] = w.Characters[0] with { MortalCultivation = new() { SpiritLevel = long.MaxValue } };
            Reject(() => WorldIntegrity.Validate(w));
            w = World();
            w.Characters[0] = w.Characters[0] with { MortalCultivation = new() { Experience = new() { [MortalAttribute.Strength] = -1 } } };
            Reject(() => WorldIntegrity.Validate(w));
        })
    };

    private static WorldState FirstRealmFixture()
    {
        var config = GameConfiguration.Find();
        var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
        return PlayableDemoScenario.Create("首次突破驗收", 73419, role, config);
    }
}
