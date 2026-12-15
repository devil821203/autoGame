using Cultivation.Domain;
using Cultivation.Simulation;
using Cultivation.Persistence;

internal static class BoardBattleTests
{
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static ActionIntent Turn(WorldState w, string id = "board-test", BattleCell? move = null, string? target = null,
        string actor = "player", DecisionSource source = DecisionSource.Player) => new(id, actor, w.BoardBattle!.Id, "board-turn", 1, 0, source,
            ActionKind.BoardTurn, BoardTurn: new(w.BoardBattle.Id, w.BoardBattle.Round + 1, move, target));
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("QT-G02 an actual board victory grants local martial reputation just once", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("區域武力聲望", 73419, role, config);
            var den = world.HexMap!.NodeHistory!.Single(node => node.Kind == HexWorldNodeKind.MonsterDen);
            string player = world.ControlledCharacterId;
            int playerIndex = world.Characters.FindIndex(actor => actor.Id == player);
            int wolfIndex = world.Characters.FindIndex(actor => actor.MonsterKind == MonsterKind.Wolf);
            string wolf = world.Characters[wolfIndex].Id;
            string region = world.Characters[playerIndex].RegionId;
            world.Characters[playerIndex] = world.Characters[playerIndex] with { HexPosition = den.Anchor, DemoLocationId = "dungeon" };
            world.CombatRules = world.CombatRules! with { DemoChannels = world.CombatRules.DemoChannels! with { Hit = null } };
            var engine = new SimulationEngine(world);
            const string battleId = "martial-reputation-battle";
            engine.Submit(new(battleId, player, wolf, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
            engine.AdvanceTo(0);
            var board = engine.Snapshot();
            board.BoardBattle!.PlayerAutoCombat = false;
            board.Characters[wolfIndex] = board.Characters[wolfIndex] with { Health = 1 };
            var fighter = board.BoardBattle.Fighters.Single(item => item.ActorId == player);
            int targetIndex = board.BoardBattle.Fighters.FindIndex(item => item.ActorId == wolf);
            board.BoardBattle.Fighters[targetIndex] = board.BoardBattle.Fighters[targetIndex] with { Cell = fighter.Cell };
            engine = new(board);
            engine.Submit(Turn(board, "martial-victory-strike", target: wolf));
            engine.Submit(Turn(board, "martial-victory-wolf-waits", actor: wolf, source: DecisionSource.Npc));
            engine.Step(false);
            var outcome = WorldCodec.Clone(engine.Snapshot());
            int gain = outcome.HexMap!.DemoRegionalReputation!.Rules.PerBoardVictory;
            Check(outcome.BoardBattle?.Winner == fighter.Side &&
                DemoRegionalReputation.Score(outcome, player, region, RegionalReputationKind.Martial) == gain &&
                DemoRegionalReputation.Score(outcome, player, outcome.HexMap.Regional!.Regions.First(place => place.Id != region).Id,
                    RegionalReputationKind.Martial) == 0, "The regional victory did not credit the real winning participant once");
            engine = new(outcome);
            engine.Step(false);
            Check(engine.Snapshot().HexMap!.DemoRegionalReputation!.Awards.Count(item => item.SourceId == battleId) == 1,
                "A saved battle awarded martial reputation again");
        }),
        ("QT-D01 actual battle damage leaves a persistent graded wound independent of health and foundation", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Graded wounds", 73419, role, config);
            var den = world.HexMap!.NodeHistory!.Single(item => item.Kind == HexWorldNodeKind.MonsterDen);
            string player = world.ControlledCharacterId;
            int playerIndex = world.Characters.FindIndex(actor => actor.Id == player);
            int wolfIndex = world.Characters.FindIndex(actor => actor.MonsterKind == MonsterKind.Wolf);
            var wolf = world.Characters[wolfIndex] with { BaseAttack = 12 };
            world.Characters[wolfIndex] = wolf;
            world.Characters[playerIndex] = world.Characters[playerIndex] with { HexPosition = den.Anchor, DemoLocationId = "dungeon" };
            world.CombatRules = world.CombatRules! with { DemoChannels = world.CombatRules.DemoChannels! with { Hit = null } };
            var rules = world.LifeSystem!.InjuryRules!;
            world.LifeSystem.InjuryRules = rules with
            {
                Grades = rules.Grades.Zip(new[] { 1, 50, 60, 80, 95 }).Select(pair => pair.First with { MinimumDamage = pair.Second }).ToArray()
            };
            world.Ledger.Add(new(world.NextSequence++, 0, "injury-treatment-dose", "$genesis", player, "ointment", 1, "Genesis"));
            var engine = new SimulationEngine(world);
            string battleId = "graded-wound-demo";
            engine.Submit(new(battleId, player, wolf.Id, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
            engine.AdvanceTo(0);
            var board = engine.Snapshot();
            board.BoardRules = board.BoardRules! with { MaximumRounds = 1 };
            board.BoardBattle!.PlayerAutoCombat = false;
            engine = new(board);
            engine.Submit(Turn(board, "graded-wound-wait"));
            engine.Submit(Turn(board, "graded-wound-hit", target: player, actor: wolf.Id, source: DecisionSource.Npc));
            engine.Step();
            var wounded = WorldCodec.Clone(engine.Snapshot());
            var injured = wounded.Characters[playerIndex];
            var wound = injured.DemoInjuries!.Single();
            var agility = wounded.DemoAttributes!.Attributes.Single(item => item.Id == DemoAttribute.Agility);
            var effective = DemoAttributeCalculator.Value(wounded, injured, agility);
            Check(injured.Health < 100 && wound is { Kind: DemoInjuryKind.Body, Severity: DemoInjurySeverity.Minor } &&
                effective.EffectiveValue < effective.BaseValue &&
                injured.MortalCultivation!.AttributeGrowth.SequenceEqual(world.Characters[playerIndex].MortalCultivation!.AttributeGrowth),
                "The real hit did not produce a temporary wound independent of the foundation");
            engine = new SimulationEngine(wounded);
            long catchup = world.Time!.Rules.BattleActionPoints * DiscreteTime.SecondsPerStep(world);
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value + catchup);
            var remedy = engine.ExecutePlayerActivity(new("heal-hp-only", player, player, "ointment", 1, 0,
                DecisionSource.Player, ActionKind.UseMedicine));
            Check(remedy.Accepted, remedy.Reason);
            var healed = engine.Snapshot();
            Check(healed.Characters[playerIndex].Health == 100 && healed.Characters[playerIndex].DemoInjuries?.Single() == wound,
                "Ordinary healing changed the wound or treated it as health loss");
            var rest = engine.ExecutePlayerActivity(new("rest-graded-wound", player, player, "stamina", 1, 0,
                DecisionSource.Player, ActionKind.Rest));
            Check(rest.Accepted, rest.Reason);
            var recovered = engine.Snapshot();
            Check(recovered.Characters[playerIndex].DemoInjuries is null &&
                recovered.Events.Count(item => item.ActionId == battleId && item.Kind == "DemoInjuryRecovered") == 1,
                "Real rest failed to clear the minor wound once");
        }),
        ("S08 separate spirit and spell costs and shields replay during an actual battle", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Combat channels", 73419, role);
            var wolf = world.Characters.Single(actor => actor.MonsterKind == MonsterKind.Wolf);
            var den = world.HexMap!.NodeHistory!.Single(node => node.Kind == HexWorldNodeKind.MonsterDen);
            int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var actor = world.Characters[index] with { HexPosition = den.Anchor, DemoLocationId = "dungeon" };
            world.Characters[index] = actor;
            world.DemoAttributes = world.DemoAttributes! with
            {
                Attributes = world.DemoAttributes.Attributes.Select(rule => rule.Id switch
                {
                    DemoAttribute.SpiritShield => rule with { BaseValue = 3 },
                    DemoAttribute.QiShield => rule with { BaseValue = 4 },
                    _ => rule
                }).ToArray()
            };
            var engine = new SimulationEngine(world);
            engine.Submit(new("s08-channel-den", actor.Id, wolf.Id, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value);
            var battle = engine.Snapshot();
            ActionIntent Strike(WorldState snapshot, string id, BoardAttackChannel channel)
            {
                var turn = Turn(snapshot, id, target: wolf.Id, actor: actor.Id);
                return turn with { BoardTurn = turn.BoardTurn! with { Channel = channel } };
            }
            var spirit = Strike(battle, "s08-spirit", BoardAttackChannel.Spirit);
            Check(ActionValidator.Validate(battle, spirit) is not null, "A mortal could use an active spirit attack");
            var cultivation = battle.Characters[index].MortalCultivation!;
            battle.Characters[index] = battle.Characters[index] with
            {
                MortalCultivation = cultivation with
                {
                    Stage = CultivationStage.Cultivator, Awakening = QiAwakeningStage.Awakened,
                    QiInitiationExperience = battle.MortalActionRules!.InitiationExperienceRequired,
                    DemoLife = cultivation.DemoLife! with { VitalityLimit = battle.Time!.DemoLifeRules!.FirstRealmYears, TrueQi = 16 }
                }
            };
            var front = battle.BoardBattle!.Fighters.Single(fighter => fighter.ActorId == actor.Id).Cell;
            int defender = battle.BoardBattle.Fighters.FindIndex(fighter => fighter.ActorId == wolf.Id);
            battle.BoardBattle.Fighters[defender] = battle.BoardBattle.Fighters[defender] with { Cell = front };
            var configured = battle.CombatRules!.DemoChannels!;
            Check(configured is { EfficiencyReference: 10, ChannelInitiative: true },
                "Playable combat did not load efficiency and initiative rules");
            var efficient = WorldCodec.Clone(battle);
            efficient.DemoAttributes = efficient.DemoAttributes! with
            {
                Attributes = efficient.DemoAttributes.Attributes.Select(rule => rule.Id switch
                {
                    DemoAttribute.SpiritEfficiency => rule with { BaseValue = 20 },
                    DemoAttribute.QiEfficiency => rule with { BaseValue = 5 },
                    DemoAttribute.SpiritSpeed => rule with { BaseValue = 30 },
                    DemoAttribute.QiSpeed => rule with { BaseValue = 1 },
                    DemoAttribute.Agility => rule with { BaseValue = 15 },
                    DemoAttribute.SpellAttack => rule with { BaseValue = 100 },
                    _ => rule
                }).ToArray()
            };
            var efficientCaster = efficient.Characters[index];
            Check(DemoBoardChannels.CastingCost(efficient, efficientCaster, BoardAttackChannel.Spirit) == 4 &&
                DemoBoardChannels.CastingCost(efficient, efficientCaster, BoardAttackChannel.Spell) == 16,
                "Efficiency did not change only the corresponding casting resource");
            efficient.BoardBattle!.PlayerAutoCombat = true;
            BoardBattleActions.QueuePlayerAuto(efficient);
            Check(efficient.BoardBattle.Orders.Single(item => item.ActorId == actor.Id).Order.Channel != BoardAttackChannel.Spell,
                "Auto combat ignored the adjusted reserve cost");
            efficient.BoardBattle.PlayerAutoCombat = false;
            efficient.BoardBattle.Orders.Clear();
            var efficientEngine = new SimulationEngine(efficient);
            efficientEngine.Submit(Strike(efficient, "s02-efficient-spirit", BoardAttackChannel.Spirit));
            efficientEngine.Step();
            var firstCast = WorldCodec.Clone(efficientEngine.Snapshot());
            Check(firstCast.BoardBattle!.DemoReserves![actor.Id].SpentSpirit == 4 &&
                firstCast.BoardBattle.LastInitiative[0] == actor.Id &&
                firstCast.Characters[index].MortalCultivation!.DemoLife!.TrueQi == 16,
                "The fast spirit turn or adjusted spirit charge was not preserved");
            efficientEngine = new SimulationEngine(firstCast);
            efficientEngine.Submit(Strike(firstCast, "s02-inefficient-qi", BoardAttackChannel.Spell));
            efficientEngine.Step();
            var lastCast = efficientEngine.Snapshot();
            Check(lastCast.BoardBattle!.LastInitiative[0] == wolf.Id &&
                lastCast.Characters[index].MortalCultivation!.DemoLife!.TrueQi == 0 &&
                DemoBoardChannels.SkillError(lastCast, lastCast.Characters[index], BoardAttackChannel.Spell) is not null &&
                ActionValidator.Validate(lastCast, Strike(lastCast, "s02-spell-no-qi", BoardAttackChannel.Spell)) is not null,
                "The low-speed spell ignored initiative or its validated casting cost");

            var rules = configured with { EfficiencyReference = 0, ChannelInitiative = false };
            battle.CombatRules = battle.CombatRules with { DemoChannels = rules };
            var control = WorldCodec.Clone(battle);
            control.CombatRules = control.CombatRules! with
            {
                DemoChannels = rules with { Hit = null, Critical = null, Control = new(5, 1) }
            };
            control.DemoAttributes = control.DemoAttributes! with
            {
                Attributes = control.DemoAttributes.Attributes.Select(rule => rule.Id switch
                {
                    DemoAttribute.SpiritControl => rule with { BaseValue = 100 },
                    DemoAttribute.SpiritEnergy => rule with { BaseValue = 100 },
                    _ => rule
                }).ToArray()
            };
            var controller = new SimulationEngine(control);
            controller.Submit(Strike(control, "s08-control-first", BoardAttackChannel.Spirit));
            controller.Step();
            var controlled = controller.Snapshot();
            Check(controlled.BoardBattle!.DemoReserves![wolf.Id].SkipTurnRound == controlled.BoardBattle.Round + 1 &&
                controlled.Events.Any(item => item.Kind == "BoardControlApplied" && item.Detail == wolf.Id),
                "Spirit control did not schedule the next actual turn");
            string controlFile = Path.Combine(Path.GetTempPath(), $"s08-control-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = WorldStores.ForPath(controlFile);
                store.Save(controlFile, controlled);
                controller = new SimulationEngine(store.Load(controlFile));
            }
            finally
            {
                if (File.Exists(controlFile)) File.Delete(controlFile);
            }
            controller.Submit(Strike(controlled, "s08-control-second", BoardAttackChannel.Spirit));
            controller.Step();
            var recovery = controller.Snapshot();
            Check(recovery.Events.Count(item => item.Kind == "BoardControlSkipped" && item.Detail == wolf.Id) == 1 &&
                recovery.Events.Any(item => item.Kind == "BoardControlResisted" && item.Detail == wolf.Id),
                "Repeated spirit control extended the skipped turn or restore discarded control");
            controller.Submit(Strike(recovery, "s08-control-third", BoardAttackChannel.Spirit));
            controller.Step();
            var released = controller.Snapshot();
            Check(released.Events.Count(item => item.Kind == "BoardControlSkipped" && item.Detail == wolf.Id) == 1 &&
                released.Events.Any(item => item.Kind == "BoardTurnStarted" && item.Detail == $"{released.BoardBattle!.Round}:{wolf.Id}") &&
                released.BoardBattle!.DemoReserves![wolf.Id].SkipTurnRound < released.BoardBattle.Round,
                "The controlled fighter did not get its turn back");

            int DamageReported(BoardAttackChannel channel, DemoCriticalRules? critical, out WorldState settled,
                DemoPenetrationRules? penetration = null)
            {
                var snapshot = WorldCodec.Clone(battle);
                int opponent = snapshot.Characters.FindIndex(character => character.Id == wolf.Id);
                snapshot.Characters[opponent] = snapshot.Characters[opponent] with
                {
                    MortalCultivation = snapshot.Characters[index].MortalCultivation
                };
                snapshot.CombatRules = snapshot.CombatRules! with
                {
                    DemoChannels = rules with { Hit = null, Critical = critical, Penetration = penetration }
                };
                var simulated = new SimulationEngine(snapshot);
                simulated.Submit(Strike(snapshot, "s08-critical", channel));
                simulated.Step();
                settled = simulated.Snapshot();
                string detail = settled.Events.Single(item => item.Kind == "BoardAttacked" &&
                    item.Detail.StartsWith(actor.Id + "->", StringComparison.Ordinal)).Detail;
                return int.Parse(detail[(detail.LastIndexOf(':') + 1)..]);
            }
            foreach (var channel in Enum.GetValues<BoardAttackChannel>())
            {
                int baseDamage = DamageReported(channel, null, out var ordinary);
                int criticalDamage = DamageReported(channel, new(100, 200), out var critical);
                var sameChannel = new DemoPenetrationRules(channel == BoardAttackChannel.Physical ? 100 : 0,
                    channel == BoardAttackChannel.Spirit ? 100 : 0, channel == BoardAttackChannel.Spell ? 100 : 0);
                var otherChannels = new DemoPenetrationRules(100 - sameChannel.PhysicalPercent,
                    100 - sameChannel.SpiritPercent, 100 - sameChannel.SpellPercent);
                Check(DamageReported(channel, null, out var penetrated, sameChannel) > baseDamage &&
                    DamageReported(channel, null, out _, otherChannels) == baseDamage,
                    $"{channel} penetration failed to reduce its own defense or crossed into other channels");
                Check(criticalDamage > baseDamage &&
                    !ordinary.Events.Any(item => item.Kind == "BoardCriticalHit") &&
                    critical.Events.Any(item => item.Kind == "BoardCriticalHit" &&
                        item.Detail == $"{actor.Id}->{wolf.Id}:{channel}"),
                    $"{channel} critical did not amplify its own damage or preserve legacy default");
                if (channel != BoardAttackChannel.Physical)
                {
                    var settlement = critical.Events.Single(item => item.Kind == "BoardChannelAttack" &&
                        item.Detail.Split('|').ElementAtOrDefault(2) == actor.Id).Detail.Split('|');
                    Check(int.Parse(settlement[5]) == (channel == BoardAttackChannel.Spirit ? 3 : 4),
                        $"{channel} critical bypassed or crossed its own barrier");
                    Check(penetrated.Events.Any(item => item.Kind == "BoardChannelAttack" &&
                        item.Detail.Split('|').ElementAtOrDefault(2) == actor.Id && item.Detail.EndsWith("|" + settlement[5], StringComparison.Ordinal)),
                        $"{channel} penetration bypassed its own barrier");
                }
            }
            var missed = WorldCodec.Clone(battle);
            missed.CombatRules = missed.CombatRules! with { DemoChannels = rules with { Hit = new(100, 0, 2) } };
            missed.DemoAttributes = missed.DemoAttributes! with
            {
                Attributes = missed.DemoAttributes.Attributes.Select(rule => rule.Id switch
                {
                    DemoAttribute.QiPrecision => rule with { BaseValue = 0 },
                    DemoAttribute.QiSense => rule with { BaseValue = 100 },
                    _ => rule
                }).ToArray()
            };
            var unlucky = new SimulationEngine(missed);
            unlucky.Submit(Strike(missed, "s08-spell-miss", BoardAttackChannel.Spell));
            unlucky.Step();
            var missedTurn = unlucky.Snapshot();
            Check(missedTurn.Characters.Single(character => character.Id == wolf.Id).Health == wolf.Health &&
                missedTurn.Characters[index].MortalCultivation!.DemoLife!.TrueQi == 16 - rules.TrueQiCost &&
                missedTurn.Events.Any(item => item.Kind == "BoardAttackMissed" && item.Detail.StartsWith(actor.Id + "->", StringComparison.Ordinal)) &&
                !missedTurn.Events.Any(item => item.Kind == "BoardCriticalHit" && item.Detail.StartsWith(actor.Id + "->", StringComparison.Ordinal)),
                "A legal spell miss skipped its casting cost or damaged the target");
            var auto = WorldCodec.Clone(battle);
            auto.BoardBattle!.PlayerAutoCombat = true;
            auto.DemoAttributes = auto.DemoAttributes! with
            {
                Attributes = auto.DemoAttributes.Attributes.Select(rule => rule.Id == DemoAttribute.SpellAttack
                    ? rule with { BaseValue = 25 } : rule).ToArray()
            };
            BoardBattleActions.QueuePlayerAuto(auto);
            Check(auto.BoardBattle.Orders.Single(item => item.ActorId == actor.Id).Order.Channel == BoardAttackChannel.Spell,
                "Authorized auto-combat did not use the strongest available attack");
            BoardBattleActions.Advance(auto);
            BoardBattleActions.QueuePlayerAuto(auto);
            Check(auto.BoardBattle.Orders.Single(item => item.ActorId == actor.Id).Order.Channel != BoardAttackChannel.Spell,
                "Auto-combat spent the reserved final spell cast");
            engine = new SimulationEngine(battle);
            engine.Submit(spirit);
            engine.Step();
            var charged = engine.Snapshot();
            Check(charged.BoardBattle!.DemoReserves?.GetValueOrDefault(wolf.Id) is { SpiritAbsorbed: 3, QiAbsorbed: 0 } &&
                charged.BoardBattle.DemoReserves[actor.Id].SpentSpirit == rules.SpiritCost &&
                charged.Characters[index].MortalCultivation!.DemoLife!.TrueQi == 16,
                "Spirit damage crossed channels or charged true qi");
            int wolfIndex = charged.Characters.FindIndex(character => character.Id == wolf.Id);
            var trained = charged.Characters[index].MortalCultivation!;
            charged.Characters[wolfIndex] = charged.Characters[wolfIndex] with { MortalCultivation = trained };
            engine = new SimulationEngine(charged);

            string file = Path.Combine(Path.GetTempPath(), $"s08-battle-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = WorldStores.ForPath(file);
                store.Save(file, charged);
                var restored = new SimulationEngine(store.Load(file));
                var spell = Strike(charged, "s08-spell", BoardAttackChannel.Spell);
                restored.Submit(spell);
                engine.Submit(spell);
                restored.Step();
                engine.Step();
                var end = restored.Snapshot();
                var finalShield = end.BoardBattle!.DemoReserves![wolf.Id];
                var finalQi = end.Characters[index].MortalCultivation!.DemoLife!.TrueQi;
                var attacks = end.Events.Where(item => item.Kind == "BoardChannelAttack" &&
                    item.Detail.Split('|').ElementAtOrDefault(2) == actor.Id).Select(item => item.Detail).ToArray();
                Check(finalShield is { SpiritAbsorbed: 3, QiAbsorbed: 4 } &&
                    finalQi == 16 - rules.TrueQiCost && attacks.Length == 2,
                    $"Unexpected channel settlement: shield={finalShield}, qi={finalQi}, attacks={string.Join(", ", attacks)}");
                Check(WorldCodec.Digest(end) == WorldCodec.Digest(engine.Snapshot()), "SQLite restore changed channel replay");
            }
            finally
            {
                if (File.Exists(file)) File.Delete(file);
            }
        }),
        ("S08 a queued duel retreat survives loading and ends without falsely killing the opponent", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("撤退驗收", 73419, role);
            var wolf = world.Characters.Single(actor => actor.MonsterKind == MonsterKind.Wolf);
            int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var player = world.Characters[index] with
            {
                HexPosition = wolf.HexPosition, RegionId = wolf.RegionId, DemoLocationId = wolf.DemoLocationId
            };
            world.Characters[index] = player;
            var engine = new SimulationEngine(world);
            engine.Submit(new("s08-duel-retreat", player.Id, wolf.Id, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value);
            var battle = engine.Snapshot();
            var rules = battle.CombatRules!.DemoChannels!;
            var retreat = rules.Retreat!;
            Check(retreat.Chance(10, 10, 1, false) == 40 && retreat.Chance(15, 10, 3, true) == 70,
                "Retreat did not use the separate movement speed, distance and cover contributions");
            var turn = Turn(battle, "s08-withdraw", actor: player.Id);
            var order = turn with { BoardTurn = turn.BoardTurn! with { Retreat = true } };
            Check(ActionValidator.Validate(battle, order with { BoardTurn = order.BoardTurn! with { AttackTargetId = wolf.Id } }) is not null,
                "A retreat was illegally combined with an attack");
            foreach (bool succeeds in new[] { false, true })
            {
                var candidate = WorldCodec.Clone(battle);
                int percent = succeeds ? 100 : 0;
                candidate.CombatRules = candidate.CombatRules! with
                {
                    DemoChannels = rules with { Retreat = retreat with { MinimumPercent = percent, MaximumPercent = percent } }
                };
                engine = new SimulationEngine(candidate);
                engine.Submit(order);
                var service = WorldStores.ForPath(Path.Combine(Path.GetTempPath(), "retreat.sqlite"));
                string file = Path.Combine(Path.GetTempPath(), $"s08-retreat-{Guid.NewGuid():N}.sqlite");
                try
                {
                    service.Save(file, engine.Snapshot());
                    var loaded = new SimulationEngine(service.Load(file));
                    engine.Step();
                    loaded.Step();
                    var settled = loaded.Snapshot();
                    Check(WorldCodec.Digest(settled) == WorldCodec.Digest(engine.Snapshot()), "Retreat was different after save replay");
                    Check(settled.BoardBattle!.RetreatedActorId == (succeeds ? player.Id : null) &&
                        settled.Events.Count(item => item.ActionId == candidate.BoardBattle!.Id &&
                            item.Kind == (succeeds ? "BoardRetreated" : "BoardRetreatFailed")) == 1,
                        "The scheduled retreat did not settle once");
                    if (succeeds)
                        Check(settled.Combats.Single(item => item.Id == candidate.BoardBattle!.Id).Status == CombatStatus.Retreated &&
                            settled.HexMap!.Ecology!.Populations.Single().Count == 1 &&
                            settled.Loot.All(receipt => receipt.CombatId != candidate.BoardBattle!.Id),
                            "A successful retreat awarded loot or removed a living opponent");
                }
                finally { if (File.Exists(file)) File.Delete(file); }
            }
            var controlled = WorldCodec.Clone(battle);
            controlled.BoardBattle!.Round = 1;
            controlled.BoardBattle.DemoReserves = new(StringComparer.Ordinal) { [player.Id] = new(0, 0, 0, 2) };
            controlled.CombatRules = controlled.CombatRules! with
            {
                DemoChannels = rules with { Retreat = retreat with { MinimumPercent = 100, MaximumPercent = 100 } }
            };
            engine = new SimulationEngine(controlled);
            engine.Submit(order with { BoardTurn = order.BoardTurn! with { Round = 2 } });
            engine.Step();
            var interrupted = engine.Snapshot();
            Check(interrupted.BoardBattle!.RetreatedActorId is null &&
                interrupted.Events.Any(item => item.Kind == "BoardControlSkipped" && item.Detail == player.Id),
                "A controlled fighter escaped instead of losing its turn");

            var strategy = WorldCodec.Clone(battle);
            strategy.BoardBattle!.PlayerAutoCombat = false;
            strategy.Characters[index] = strategy.Characters[index] with { Health = 30 };
            strategy.CombatRules = strategy.CombatRules! with
            {
                DemoChannels = rules with { Retreat = retreat with { MinimumPercent = 100, MaximumPercent = 100 } }
            };
            engine = new SimulationEngine(strategy);
            engine.Step();
            var unauthorized = engine.Snapshot();
            Check(unauthorized.BoardBattle!.RetreatedActorId is null,
                "The player retreated with no authorization");
            var setting = new ActionIntent("s08-authorize-retreat", player.Id, unauthorized.BoardBattle.Id, "auto-retreat", 1, 0,
                DecisionSource.Player, ActionKind.SetBoardAutoRetreat);
            engine.Submit(setting);
            var savedStrategy = new SimulationEngine(WorldCodec.Clone(engine.Snapshot()));
            savedStrategy.Step();
            var escaped = savedStrategy.Snapshot();
            Check(escaped.BoardBattle is { PlayerAutoRetreat: true, RetreatedActorId: var escapedActor } && escapedActor == player.Id &&
                escaped.Events.Any(item => item.Kind == "PlayerAutoRetreatChanged" && item.ActionId == setting.Id),
                "An independent retreat authorization did not survive loading or act on the next round");
            strategy.BoardBattle.PlayerAutoRetreat = true;
            engine = new SimulationEngine(strategy);
            engine.Submit(setting with { Id = "s08-withhold-retreat", Quantity = 0 });
            engine.Step();
            Check(engine.Snapshot().BoardBattle is { PlayerAutoRetreat: false, RetreatedActorId: null },
                "Revoking the authorization still consumed the player's turn on automatic retreat");
        }),
        ("S08 a learned Liuxi sword motion spends real stamina and practices only on an effective hit", () =>
        {
            const string skill = "LiuxiSword";
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("柳溪劍法驗收", 73419, role);
            string playerId = world.ControlledCharacterId;
            var novice = world.Characters.Single(actor => actor.Id == playerId);
            var firstRealm = novice with
            {
                MortalCultivation = novice.MortalCultivation! with { Stage = CultivationStage.Cultivator }
            };
            Check(BoardTechniques.Capacity(world, novice) == 1 && BoardTechniques.Capacity(world, firstRealm) == 2,
                "The loadout capacity is not tied to the actual Demo cultivation stage");
            world.Ledger.Add(new(world.NextSequence++, 0, "s08-technique-training-manual", "$genesis", playerId,
                MethodTraining.ManualId(skill), 1, "Genesis"));
            var training = new SimulationEngine(world);
            Check(training.SetPlayerBoardTechniques(playerId, [skill]) is not null, "An unlearned technique could be configured");
            var learn = training.ExecutePlayerActivity(new("s08-study-sword", playerId, playerId, "method:" + skill, 1, 0,
                DecisionSource.Player, ActionKind.TrainMortalAttribute));
            Check(learn.Accepted, "The actual manual could not be studied");
            var learned = training.Snapshot();
            Check(learned.Methods!.Learners[playerId].ContainsKey(skill), "The training never learned the technique");
            Check(!BoardTechniques.IsConfigured(learned.Characters.Single(actor => actor.Id == playerId), skill),
                "Learning automatically filled the loadout");
            Check(training.SetPlayerBoardTechniques(playerId, [skill, skill]) is not null &&
                training.SetPlayerBoardTechniques(playerId, [skill]) is null &&
                training.SetPlayerBoardTechniques(playerId, []) is null &&
                training.Snapshot().Methods!.Learners[playerId].ContainsKey(skill) &&
                training.SetPlayerBoardTechniques(playerId, [skill]) is null,
                "The player could not configure and remove a known skill independently");
            string loadoutPath = Path.Combine(Path.GetTempPath(), $"board-loadout-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = new SqliteWorldStore();
                var configured = training.Snapshot();
                store.Save(loadoutPath, configured);
                learned = store.Load(loadoutPath);
                Check(WorldCodec.Digest(learned) == WorldCodec.Digest(configured) &&
                    learned.Characters.Single(actor => actor.Id == playerId).ConfiguredBoardTechniques?.SequenceEqual([skill]) == true,
                    "SQLite did not preserve the configured technique separately from proficiency");
            }
            finally
            {
                if (File.Exists(loadoutPath)) File.Delete(loadoutPath);
            }
            int index = learned.Characters.FindIndex(actor => actor.Id == playerId);
            int enemyIndex = learned.Characters.FindIndex(actor => actor.MonsterKind == MonsterKind.Wolf);
            var wolf = learned.Characters[enemyIndex] with { Health = 85 };
            learned.Characters[enemyIndex] = wolf;
            learned.Characters[index] = learned.Characters[index] with
            {
                HexPosition = wolf.HexPosition, RegionId = wolf.RegionId, DemoLocationId = wolf.DemoLocationId
            };
            learned.CombatRules = learned.CombatRules! with
            {
                DemoChannels = learned.CombatRules.DemoChannels! with { Hit = null, Critical = null }
            };
            var engine = new SimulationEngine(learned);
            engine.Submit(new("s08-sword-fight", playerId, wolf.Id, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value);
            var battle = engine.Snapshot();
            var plain = Turn(battle, "s08-plain-sword", target: wolf.Id, actor: playerId);
            var strike = plain with { Id = "s08-cast-sword", BoardTurn = plain.BoardTurn! with { TechniqueId = skill } };
            Check(engine.SetPlayerBoardTechniques(playerId, []) is not null, "A fighter changed their loadout during battle");
            var noLoadout = WorldCodec.Clone(battle);
            noLoadout.Characters[index] = noLoadout.Characters[index] with { ConfiguredBoardTechniques = [] };
            Check(ActionValidator.Validate(noLoadout, strike) is not null &&
                ActionValidator.Validate(noLoadout, plain) is null, "An unconfigured move affected the basic strike or was usable");
            noLoadout.Characters[index] = noLoadout.Characters[index] with { ConfiguredBoardTechniques = null };
            Check(ActionValidator.Validate(noLoadout, strike) is null, "An older save could no longer use known techniques");
            var unlearned = WorldCodec.Clone(battle);
            unlearned.Methods!.Learners[playerId].Remove(skill);
            Check(ActionValidator.Validate(unlearned, strike) is not null, "Holding a manual without learning qualified for the technique");
            var tired = WorldCodec.Clone(battle);
            tired.Characters[index] = tired.Characters[index] with { Stamina = tired.Characters[index].Stamina! with { Current = 1 } };
            Check(ActionValidator.Validate(tired, strike) is not null, "The technique ignored insufficient stamina");
            var ordinary = new SimulationEngine(battle);
            ordinary.Submit(plain);
            ordinary.Step();

            decimal progress = battle.Methods!.Learners[playerId][skill];
            int stamina = battle.Characters[index].Stamina!.Current;
            int cost = BoardTechniques.Available(battle, battle.BoardBattle!, battle.Characters[index]).Single().StaminaCost;
            engine.Submit(strike);
            var restored = new SimulationEngine(WorldCodec.Clone(engine.Snapshot()));
            engine.Step();
            restored.Step();
            var settled = restored.Snapshot();
            Check(WorldCodec.Digest(settled) == WorldCodec.Digest(engine.Snapshot()) &&
                settled.Characters[enemyIndex].Health < ordinary.Snapshot().Characters[enemyIndex].Health &&
                settled.Characters[index].Stamina!.Current == stamina - cost &&
                settled.BoardBattle!.TechniqueUses!.Single() == new BoardTechniqueUse(playerId, skill, 1, cost) &&
                settled.Methods!.Learners[playerId][skill] == progress + battle.Methods.Catalog.TrainingRules.BaseSkillProficiency,
                "The actual technique did not apply authored damage, stamina, practice and deterministic replay");

            var missed = WorldCodec.Clone(battle);
            missed.CombatRules = missed.CombatRules! with { DemoChannels = missed.CombatRules.DemoChannels! with { Hit = new(100, 0, 2) } };
            missed.DemoAttributes = missed.DemoAttributes! with
            {
                Attributes = missed.DemoAttributes.Attributes.Select(rule => rule.Id switch
                {
                    DemoAttribute.Dexterity => rule with { BaseValue = 0 },
                    DemoAttribute.Senses => rule with { BaseValue = 100 },
                    _ => rule
                }).ToArray()
            };
            var misses = new SimulationEngine(missed);
            misses.Submit(strike);
            misses.Step();
            var ineffective = misses.Snapshot();
            Check(ineffective.Characters[enemyIndex].Health == wolf.Health && ineffective.Characters[index].Stamina!.Current == stamina - cost &&
                ineffective.Methods!.Learners[playerId][skill] == progress,
                "A missed technique awarded practice or avoided the actual stamina charge");
        }),
        ("S02 spirit energy remains spent across battles and recovers through ordinary rest", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("神元存續驗收", 73419, role);
            var wolf = world.Characters.Single(actor => actor.MonsterKind == MonsterKind.Wolf);
            int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var actor = world.Characters[index];
            var cultivation = actor.MortalCultivation!;
            actor = actor with
            {
                HexPosition = wolf.HexPosition, RegionId = wolf.RegionId, DemoLocationId = wolf.DemoLocationId,
                MortalCultivation = cultivation with
                {
                    Stage = CultivationStage.Cultivator, Awakening = QiAwakeningStage.Awakened,
                    QiInitiationExperience = world.MortalActionRules!.InitiationExperienceRequired,
                    DemoLife = cultivation.DemoLife! with { VitalityLimit = world.Time!.DemoLifeRules!.FirstRealmYears, TrueQi = 16 }
                }
            };
            world.Characters[index] = actor;
            world.DemoAttributes = world.DemoAttributes! with
            {
                Attributes = world.DemoAttributes.Attributes.Select(rule => rule.Id switch
                {
                    DemoAttribute.SpiritEnergy or DemoAttribute.SpiritRecovery => rule with { BaseValue = 10 },
                    DemoAttribute.TrueQi => rule with { BaseValue = 16 },
                    _ => rule
                }).ToArray()
            };
            var rules = world.CombatRules!.DemoChannels!;
            world.CombatRules = world.CombatRules with
            {
                DemoChannels = rules with
                {
                    Hit = null, Critical = null,
                    Retreat = rules.Retreat! with { MinimumPercent = 100, MaximumPercent = 100 }
                }
            };
            var engine = new SimulationEngine(world);
            ActionIntent Encounter(string id) => new(id, actor.Id, wolf.Id, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage);
            engine.Submit(Encounter("s02-spirit-first-battle"));
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value);
            var first = engine.Snapshot();
            var attack = Turn(first, "s02-spend-persistent-spirit", target: wolf.Id, actor: actor.Id);
            engine.Submit(attack with { BoardTurn = attack.BoardTurn! with { Channel = BoardAttackChannel.Spirit } });
            engine.Step();
            var used = engine.Snapshot();
            Check(used.Characters[index].MortalCultivation!.DemoLife is { SpiritEnergy: 2, TrueQi: 16 },
                "The active spirit attack charged the wrong persistent resource");
            var withdrawal = Turn(used, "s02-leave-first-battle", actor: actor.Id);
            engine.Submit(withdrawal with { BoardTurn = withdrawal.BoardTurn! with { Retreat = true } });
            engine.Step();
            var escaped = engine.Snapshot();
            string file = Path.Combine(Path.GetTempPath(), $"s02-spirit-reserve-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = WorldStores.ForPath(file);
                store.Save(file, escaped);
                var resumed = new SimulationEngine(store.Load(file));
                long beforeRest = resumed.WorldTimeSeconds!.Value + world.Time!.Rules.BattleActionPoints * DiscreteTime.SecondsPerStep(world);
                resumed.AdvanceTo(beforeRest);
                var saved = resumed.Snapshot();
                resumed.Submit(Encounter("s02-spirit-second-battle"));
                resumed.AdvanceTo(resumed.WorldTimeSeconds!.Value);
                var second = resumed.Snapshot();
                Check(second.BoardBattle is { Phase: BoardBattlePhase.Active, Id: "s02-spirit-second-battle" } &&
                    DemoBoardChannels.SkillError(second, second.Characters[index], BoardAttackChannel.Spirit) is not null &&
                    DemoBoardChannels.SkillError(second, second.Characters[index], BoardAttackChannel.Spell) is null,
                    "Opening another battle refilled spirit charge or crossed into true qi");

                var resting = new SimulationEngine(saved);
                var rest = resting.ExecutePlayerActivity(new("s02-rest-persistent-spirit", actor.Id, actor.Id,
                    "stamina", 1, 0, DecisionSource.Player, ActionKind.Rest));
                Check(rest.Accepted, $"Ordinary rest was rejected for the depleted spirit reserve: {rest}");
                resting.AdvanceTo(resting.WorldTimeSeconds!.Value + 2 * DiscreteTime.SecondsPerStep(world));
                var recovered = resting.Snapshot().Characters[index].MortalCultivation!.DemoLife!;
                Check(recovered.SpiritEnergy is > 2 and <= 10 && recovered.TrueQi == 16,
                    "Rest failed to recover persistent spirit independently and within its cap");
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }),
        ("S08 awakened combat medicine uses one real dose and persists capped spirit amplification", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("戰鬥藥效驗收", 73419, role);
            var wolf = world.Characters.Single(actor => actor.MonsterKind == MonsterKind.Wolf);
            int index = world.Characters.FindIndex(person => person.Id == world.ControlledCharacterId);
            var player = world.Characters[index] with
            {
                HexPosition = wolf.HexPosition, RegionId = wolf.RegionId, DemoLocationId = wolf.DemoLocationId, Health = 70
            };
            world.Characters[index] = player;
            world.Ledger.Add(new(world.NextSequence++, 0, "medicine-dose-fixture", "$genesis", player.Id,
                "bleeding-powder", 1, "Genesis"));
            world.DemoAttributes = world.DemoAttributes! with
            {
                Attributes = world.DemoAttributes.Attributes.Select(rule => rule.Id == DemoAttribute.SpiritEfficiency
                    ? rule with { BaseValue = 100 } : rule).ToArray()
            };
            var initial = new SimulationEngine(world);
            initial.Submit(new("s08-medicine-battle", player.Id, wolf.Id, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
            initial.AdvanceTo(initial.WorldTimeSeconds!.Value);
            var mortal = initial.Snapshot();
            mortal.BoardBattle!.PlayerAutoCombat = false;
            var awakened = WorldCodec.Clone(mortal);
            awakened.Characters[index] = awakened.Characters[index] with
            {
                MortalCultivation = player.MortalCultivation! with
                {
                    Awakening = QiAwakeningStage.Awakened,
                    QiInitiationExperience = world.MortalActionRules!.InitiationExperienceRequired
                }
            };
            var medicine = new ActionIntent("s08-combat-dose", player.Id, player.Id, "bleeding-powder", 1, 0,
                DecisionSource.Player, ActionKind.UseCombatMedicine);
            var old = new SimulationEngine(mortal);
            var enhanced = new SimulationEngine(awakened);
            Check(old.ExecutePlayerActivity(medicine).Accepted && enhanced.ExecutePlayerActivity(medicine).Accepted,
                "The normal combat medicine entry point rejected a stocked player");
            var ordinary = old.Snapshot();
            var strong = enhanced.Snapshot();
            var regularEffect = ordinary.LifeSystem!.Effects.Single(effect => effect.Id == medicine.Id);
            var cappedEffect = strong.LifeSystem!.Effects.Single(effect => effect.Id == medicine.Id);
            Check(regularEffect.BonusHealing == 0 && cappedEffect.BonusHealing == 25 &&
                cappedEffect.NextHealing(strong.LifeSkillRules!) == 15 &&
                Inventory.Balance(strong, player.Id, "bleeding-powder") == 0 &&
                strong.Ledger.Count(entry => entry.ActionId == medicine.Id && entry.Reason == "MedicineConsumed") == 1 &&
                !strong.Events.Any(item => item.ActionId == strong.BoardBattle!.Id && item.Kind == "BoardAttacked" &&
                    item.Detail.StartsWith(player.Id + "->", StringComparison.Ordinal)),
                "Amplification exceeded its cap, did not debit precisely one dose, or allowed another player attack");

            string path = Path.Combine(Path.GetTempPath(), $"s08-amplified-dose-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = WorldStores.ForPath(path);
                store.Save(path, strong);
                var loaded = new SimulationEngine(store.Load(path));
                loaded.Step();
                enhanced.Step();
                Check(WorldCodec.Digest(loaded.Snapshot()) == WorldCodec.Digest(enhanced.Snapshot()),
                    "The boosted dose changed after an active-battle SQLite reload");
                var forged = WorldCodec.Clone(strong);
                forged.LifeSystem!.Effects[0] = cappedEffect with { BonusHealing = 26 };
                try { WorldIntegrity.Validate(forged); }
                catch (InvalidDataException error) when (error.Message == "Invalid combat medicine amplification") { return; }
                throw new InvalidOperationException("A forged oversized medicine effect was accepted");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }),
        ("S08 single elemental imbuement is separate from all three damage channels and spends actual true qi", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("五行附屬性驗收", 73419, role);
            var map = world.HexMap!;
            var cell = map.DemoSpiritDeposits!.Deposits[0].Cell;
            var region = RegionGeometry.At(map, cell)!;
            string place = RegionGeometry.LocalPlace(map, cell);
            int index = world.Characters.FindIndex(person => person.Id == world.ControlledCharacterId);
            var player = world.Characters[index] with { HexPosition = cell, RegionId = region.Id, DemoLocationId = place, BaseAttack = 18 };
            world.Characters[index] = player;
            var danger = map.DemoWildlifeDanger!;
            map.DemoWildlifeDanger = danger with { HuntEncounter = danger.HuntEncounter! with { WolfHealth = 70 } };
            var wolf = DemoPredatorEncounters.AddWolf(world, map, cell, region.Id, place,
                map.DemoWildlifeDanger!.HuntEncounter!, useLocalSpirit: true);
            Check(wolf.DemoWolfRank > 0, "Fixture did not spawn a spirit-ranked wolf");
            var rules = world.CombatRules!.DemoChannels!;
            world.CombatRules = world.CombatRules with { DemoChannels = rules with { Hit = null, Critical = null } };
            var begin = new SimulationEngine(world);
            begin.Submit(new("s08-elemental-battle", player.Id, wolf.Id, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
            begin.AdvanceTo(begin.WorldTimeSeconds!.Value);
            var start = begin.Snapshot();
            var order = Turn(start, "s08-metal-strike", target: wolf.Id, actor: player.Id);
            order = order with { BoardTurn = order.BoardTurn! with { Element = DemoCombatElement.Metal } };
            Check(ActionValidator.Validate(start, order) is not null, "A mortal imbued a physical attack");
            var cultivation = start.Characters[index].MortalCultivation!;
            start.Characters[index] = start.Characters[index] with
            {
                MortalCultivation = cultivation with
                {
                    Stage = CultivationStage.Cultivator, Awakening = QiAwakeningStage.Awakened,
                    QiInitiationExperience = start.MortalActionRules!.InitiationExperienceRequired,
                    DemoLife = cultivation.DemoLife! with { VitalityLimit = start.Time!.DemoLifeRules!.FirstRealmYears, TrueQi = 16 }
                }
            };
            var front = start.BoardBattle!.Fighters.Single(fighter => fighter.ActorId == player.Id).Cell;
            int enemy = start.BoardBattle.Fighters.FindIndex(fighter => fighter.ActorId == wolf.Id);
            start.BoardBattle.Fighters[enemy] = start.BoardBattle.Fighters[enemy] with { Cell = front };
            var reserve = start.Characters[index].MortalCultivation!.DemoLife!;
            var lowQi = WorldCodec.Clone(start);
            lowQi.Characters[index] = lowQi.Characters[index] with
            {
                MortalCultivation = lowQi.Characters[index].MortalCultivation! with { DemoLife = reserve with { TrueQi = 8 } }
            };
            var spell = order with { BoardTurn = order.BoardTurn! with { Channel = BoardAttackChannel.Spell } };
            Check(ActionValidator.Validate(lowQi, spell) is not null, "A spell plus elemental imbuement ignored their combined cost");
            Check(DemoCombatElementRules.Generates(DemoCombatElement.Metal, DemoCombatElement.Water) &&
                DemoCombatElementRules.Counters(DemoCombatElement.Metal, DemoCombatElement.Wood) &&
                !DemoCombatElementRules.Counters(DemoCombatElement.Wood, DemoCombatElement.Metal),
                "Five-element relations changed direction");

            foreach (var channel in Enum.GetValues<BoardAttackChannel>())
            {
                var metal = order with { BoardTurn = order.BoardTurn! with { Channel = channel } };
                var water = metal with { BoardTurn = metal.BoardTurn! with { Element = DemoCombatElement.Water } };
                var baseAttack = metal with { BoardTurn = metal.BoardTurn! with { Element = null } };
                WorldState Resolve(ActionIntent attack)
                {
                    var engine = new SimulationEngine(start);
                    engine.Submit(attack);
                    Check(engine.Step().All(result => result.Accepted), "A legal elemental turn was rejected");
                    return engine.Snapshot();
                }
                var neutral = Resolve(baseAttack);
                var generated = Resolve(water);
                var countered = Resolve(metal);
                int Health(WorldState snapshot) => snapshot.Characters.Single(person => person.Id == wolf.Id).Health;
                decimal? Qi(WorldState snapshot) => snapshot.Characters[index].MortalCultivation!.DemoLife!.TrueQi;
                Check(Health(countered) < Health(neutral) && Health(generated) == Health(neutral) &&
                    Qi(countered) == Qi(neutral) - DemoBoardElements.ImbuementCost(start, start.Characters[index]) &&
                    Qi(countered) == Qi(generated) &&
                    countered.Events.Count(item => item.ActionId == start.BoardBattle.Id && item.Kind == "BoardElementCounter") == 1,
                    $"The {channel} attack mixed elemental counter, generation, resource costs or damage channels");
            }

            var waiting = new SimulationEngine(start);
            waiting.Submit(spell);
            string path = Path.Combine(Path.GetTempPath(), $"s08-element-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = WorldStores.ForPath(path);
                store.Save(path, waiting.Snapshot());
                var replay = new SimulationEngine(store.Load(path));
                replay.Step();
                waiting.Step();
                Check(WorldCodec.Digest(waiting.Snapshot()) == WorldCodec.Digest(replay.Snapshot()) &&
                    replay.Snapshot().Characters[index].MortalCultivation!.DemoLife!.TrueQi == 4,
                    "A queued elemental spell changed after loading or failed to debit both costs");
            }
            finally { if (File.Exists(path)) File.Delete(path); }

            var keen = WorldCodec.Clone(start);
            keen.Characters[index].MortalCultivation!.BaseAttributes[MortalAttribute.Sensitivity] = 100;
            var unseen = WorldCodec.Clone(keen);
            unseen.BoardBattle!.Fighters[enemy] = unseen.BoardBattle.Fighters[enemy] with { Cell = new BattleCell(front.Row, 4) };
            WorldState Watch(WorldState fixture)
            {
                var engine = new SimulationEngine(fixture);
                engine.Submit(Turn(fixture, "watch-wolf", actor: player.Id));
                engine.Submit(Turn(fixture, "wolf-stays", actor: wolf.Id, source: DecisionSource.Npc));
                engine.Step();
                return engine.Snapshot();
            }
            var recognized = Watch(keen);
            Check(recognized.BoardBattle!.WeaknessObservations?.Single(item => item.ObserverId == player.Id) is
                    { Perceived: true, SuccessfulHits: 0 } &&
                DemoBoardWeaknesses.Known(recognized, recognized.BoardBattle, player.Id, wolf) == BoardAttackChannel.Physical &&
                Watch(unseen).BoardBattle!.WeaknessObservations?.Any(item => item.ObserverId == player.Id) != true,
                "Passive perception did not recognize a visible weakness or disclosed one beyond current sight");

            var trial = new SimulationEngine(start);
            for (int round = 1; round <= 2; round++)
            {
                var next = trial.Snapshot();
                trial.Submit(Turn(next, $"wolf-observation-{round}", target: wolf.Id, actor: player.Id));
                trial.Step();
                var studied = trial.Snapshot();
                var target = studied.Characters.Single(person => person.Id == wolf.Id);
                Check(DemoBoardWeaknesses.Known(studied, studied.BoardBattle!, player.Id, target) ==
                    (round == 1 ? null : BoardAttackChannel.Physical) &&
                    !studied.Events.Any(item => item.ActionId == studied.BoardBattle!.Id && item.Kind == "BoardWeaknessExploited"),
                    "Weakness increased damage before it was recognized");
            }
            var observed = trial.Snapshot();
            var observedBoard = observed.BoardBattle!;
            Check(observed.Events.Count(item => item.ActionId == observedBoard.Id && item.Kind == "BoardWeaknessRecognized") == 1 &&
                DemoBoardWeaknesses.Known(observed, observedBoard, "unobserving-actor", wolf) is null,
                "A weakness was shared with someone who did not discover it");
            Check(observedBoard.Phase == BoardBattlePhase.Active && observed.Characters.Single(person => person.Id == wolf.Id).Health > 0,
                "The test wolf must survive the two observation hits");
            string observationPath = Path.Combine(Path.GetTempPath(), $"s08-known-weakness-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = WorldStores.ForPath(observationPath);
                store.Save(observationPath, observed);
                var matching = new SimulationEngine(store.Load(observationPath));
                var different = new SimulationEngine(observed);
                var knownStrike = Turn(observed, "use-known-weakness", target: wolf.Id, actor: player.Id);
                knownStrike = knownStrike with { BoardTurn = knownStrike.BoardTurn! with { Element = DemoCombatElement.Metal } };
                matching.Submit(knownStrike);
                matching.Step();
                different.Submit(knownStrike with { BoardTurn = knownStrike.BoardTurn! with { Channel = BoardAttackChannel.Spell } });
                different.Step();
                var stacked = matching.Snapshot();
                string boardId = stacked.BoardBattle!.Id;
                Check(stacked.Events.Count(item => item.ActionId == boardId && item.Kind == "BoardElementCounter") == 1 &&
                    stacked.Events.Count(item => item.ActionId == boardId && item.Kind == "BoardWeaknessExploited") == 1 &&
                    !different.Snapshot().Events.Any(item => item.ActionId == boardId && item.Kind == "BoardWeaknessExploited"),
                    $"Counter and recognized weakness failed to coexist or worked with an unmatched channel. " +
                    $"Matching events {string.Join(',', stacked.Events.Where(item => item.ActionId == boardId).Select(item => item.Kind))}");
                var forged = WorldCodec.Clone(observed);
                var entries = forged.BoardBattle!.WeaknessObservations!;
                entries.Add(entries[0]);
                try { WorldIntegrity.Validate(forged); }
                catch (InvalidDataException error) when (error.Message == "Invalid board weakness observation") { return; }
                throw new InvalidOperationException("A duplicate weakness observation was accepted");
            }
            finally { if (File.Exists(observationPath)) File.Delete(observationPath); }
        }),
        ("S08 first realm reinforcement protects nearby allies from physical hits for two saved rounds", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("護體驗收", 73419, role);
            var wolf = world.Characters.Single(actor => actor.MonsterKind == MonsterKind.Wolf);
            int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var player = world.Characters[index];
            var cultivation = player.MortalCultivation!;
            world.Characters[index] = player with
            {
                HexPosition = wolf.HexPosition, DemoLocationId = wolf.DemoLocationId, RegionId = wolf.RegionId
            };
            world.DemoAttributes = world.DemoAttributes! with
            {
                Attributes = world.DemoAttributes.Attributes.Select(rule => rule.Id == DemoAttribute.QiSpeed
                    ? rule with { BaseValue = 100 } : rule).ToArray()
            };
            const string battleId = "s08-reinforcement-battle";
            var startup = new SimulationEngine(world);
            startup.Submit(new(battleId, player.Id, wolf.Id, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
            startup.AdvanceTo(startup.WorldTimeSeconds!.Value);
            var battle = startup.Snapshot();
            var reinforcement = Turn(battle, "s08-reinforce", actor: player.Id);
            reinforcement = reinforcement with { BoardTurn = reinforcement.BoardTurn! with { Reinforce = true } };
            Check(ActionValidator.Validate(battle, reinforcement) is not null, "A mortal could cast reinforcement");
            battle.Characters[index] = battle.Characters[index] with
            {
                MortalCultivation = cultivation with
                {
                    Stage = CultivationStage.Cultivator, Awakening = QiAwakeningStage.Awakened,
                    QiInitiationExperience = battle.MortalActionRules!.InitiationExperienceRequired,
                    DemoLife = cultivation.DemoLife! with { VitalityLimit = battle.Time!.DemoLifeRules!.FirstRealmYears, TrueQi = 16 }
                }
            };
            var channels = battle.CombatRules!.DemoChannels!;
            battle.CombatRules = battle.CombatRules with { DemoChannels = channels with { Hit = null, Critical = null } };
            int wolfIndex = battle.Characters.FindIndex(actor => actor.Id == wolf.Id);
            battle.Characters[wolfIndex] = battle.Characters[wolfIndex] with { BaseAttack = 26 };
            var witnesses = battle.Characters.Where(actor => actor.Id != player.Id && actor.MonsterKind == MonsterKind.None &&
                !actor.Hostile && actor.Health > 0).Take(2).ToArray();
            var front = battle.BoardBattle!.Fighters.Single(fighter => fighter.ActorId == player.Id).Cell;
            int enemy = battle.BoardBattle.Fighters.FindIndex(fighter => fighter.ActorId == wolf.Id);
            battle.BoardBattle.Fighters[enemy] = battle.BoardBattle.Fighters[enemy] with { Cell = front, Ranged = true, Range = 10 };
            battle.BoardBattle.Fighters.Add(new(witnesses[0].Id, BattleSide.Left, new(front.Row, front.Depth + 1), 1, 1));
            battle.BoardBattle.Fighters.Add(new(witnesses[1].Id, BattleSide.Left, new(front.Row, front.Depth + 3), 1, 1));
            Check(ActionValidator.Validate(battle, reinforcement) is null &&
                ActionValidator.Validate(battle, reinforcement with { BoardTurn = reinforcement.BoardTurn! with { AttackTargetId = wolf.Id } }) is not null &&
                ActionValidator.Validate(battle, reinforcement with { BoardTurn = reinforcement.BoardTurn! with { EarthStep = true } }) is not null,
                "Reinforcement needs one legal action and cannot be combined with other skills");
            var legacy = WorldCodec.Clone(battle);
            legacy.CombatRules = legacy.CombatRules! with { DemoChannels = legacy.CombatRules.DemoChannels! with { Reinforcement = null } };
            Check(ActionValidator.Validate(legacy, reinforcement) is not null, "An old battle gained an active skill");

            void Round(SimulationEngine engine, ActionIntent? cast = null)
            {
                var open = engine.Snapshot();
                engine.Submit(cast ?? Turn(open, $"s08-reinforcement-wait-{open.BoardBattle!.Round}", actor: player.Id));
                engine.Submit(Turn(open, $"s08-reinforcement-hit-{open.BoardBattle!.Round}", target: player.Id, actor: wolf.Id, source: DecisionSource.Npc));
                Check(engine.Step().All(result => result.Accepted), "A reinforcement round rejected a legal combat order");
            }
            var guarded = new SimulationEngine(battle);
            var bare = new SimulationEngine(battle);
            Round(guarded, reinforcement);
            Round(bare);
            var first = guarded.Snapshot();
            var reserves = first.BoardBattle!.DemoReserves!;
            Check(first.Characters[index].Health > bare.Snapshot().Characters[index].Health &&
                first.Characters[index].MortalCultivation!.DemoLife!.TrueQi == 10 &&
                reserves[player.Id].ReinforcedThroughRound == 2 && reserves[witnesses[0].Id].ReinforcedThroughRound == 2 &&
                !reserves.ContainsKey(witnesses[1].Id) && !reserves.ContainsKey(wolf.Id),
                $"Expected lower damage and correct recipients. Guarded health {first.Characters[index].Health}, " +
                $"unguarded health {bare.Snapshot().Characters[index].Health}, Qi {first.Characters[index].MortalCultivation!.DemoLife!.TrueQi}, " +
                $"guards {string.Join(',', reserves.Select(item => $"{item.Key}={item.Value.ReinforcedThroughRound}"))}");
            string file = Path.Combine(Path.GetTempPath(), $"s08-reinforcement-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = WorldStores.ForPath(file);
                store.Save(file, first);
                var loaded = new SimulationEngine(store.Load(file));
                int bareDamage = player.Health - bare.Snapshot().Characters[index].Health;
                int reducedDamage = player.Health - first.Characters[index].Health;
                int before = first.Characters[index].Health;
                Round(guarded);
                Round(loaded);
                int second = loaded.Snapshot().Characters[index].Health;
                Check(WorldCodec.Digest(guarded.Snapshot()) == WorldCodec.Digest(loaded.Snapshot()) &&
                    before - second == reducedDamage, "Reinforcement duration or replay changed after reloading");
                Round(loaded);
                Check(second - loaded.Snapshot().Characters[index].Health == bareDamage,
                    "Reinforcement persisted beyond its configured duration");
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }),
        ("S08 first realm earth step spends true qi on solid ground and conceals the active movement", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("土遁驗收", 73419, role);
            var wolf = world.Characters.Single(actor => actor.MonsterKind == MonsterKind.Wolf);
            int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var player = world.Characters[index];
            var cultivation = player.MortalCultivation!;
            world.Characters[index] = player with
            {
                HexPosition = wolf.HexPosition, DemoLocationId = wolf.DemoLocationId, RegionId = wolf.RegionId,
                MortalCultivation = cultivation with
                {
                    Stage = CultivationStage.Cultivator, Awakening = QiAwakeningStage.Awakened,
                    QiInitiationExperience = world.MortalActionRules!.InitiationExperienceRequired,
                    DemoLife = cultivation.DemoLife! with { VitalityLimit = world.Time!.DemoLifeRules!.FirstRealmYears, TrueQi = 16 }
                }
            };
            world.DemoAttributes = world.DemoAttributes! with
            {
                Attributes = world.DemoAttributes.Attributes.Select(rule => rule.Id == DemoAttribute.QiSpeed
                    ? rule with { BaseValue = 100 } : rule).ToArray()
            };
            var engine = new SimulationEngine(world);
            const string battleId = "s08-earth-step-battle";
            engine.Submit(new(battleId, player.Id, wolf.Id, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value);
            var battle = engine.Snapshot();
            int opponent = battle.BoardBattle!.Fighters.FindIndex(fighter => fighter.ActorId == wolf.Id);
            battle.BoardBattle.Fighters[opponent] = battle.BoardBattle.Fighters[opponent] with { Range = 5, Ranged = true };
            var order = Turn(battle, "s08-earth-step", move: new(0, 2), actor: player.Id);
            order = order with { BoardTurn = order.BoardTurn! with { EarthStep = true } };
            Check(ActionValidator.Validate(battle, order) is null, "A first-realm fighter was denied a legal two-cell earth step");
            var mortal = WorldCodec.Clone(battle);
            mortal.Characters[index] = mortal.Characters[index] with { MortalCultivation = cultivation };
            Check(ActionValidator.Validate(mortal, order) is not null &&
                ActionValidator.Validate(battle, order with { BoardTurn = order.BoardTurn! with { MoveTo = new(0, 3) } }) is not null,
                "A mortal or out-of-range earth step was permitted");
            var wet = WorldCodec.Clone(battle);
            int ground = wet.HexMap!.Tiles.FindIndex(tile => tile.Coord == wolf.HexPosition);
            wet.HexMap.Tiles[ground] = wet.HexMap.Tiles[ground] with { Terrain = HexTerrain.Lake };
            Check(ActionValidator.Validate(wet, order) is not null, "A land technique could be used from water");

            engine = new SimulationEngine(battle);
            engine.Submit(order);
            string file = Path.Combine(Path.GetTempPath(), $"s08-earth-step-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = WorldStores.ForPath(file);
                store.Save(file, engine.Snapshot());
                var loaded = new SimulationEngine(store.Load(file));
                engine.Step(true);
                loaded.Step(true);
                var result = loaded.Snapshot();
                var resolved = result.BoardBattle!;
                Check(WorldCodec.Digest(result) == WorldCodec.Digest(engine.Snapshot()) &&
                    resolved.Fighters.Single(fighter => fighter.ActorId == player.Id).Cell == new BattleCell(0, 2) &&
                    result.Characters[index].MortalCultivation!.DemoLife!.TrueQi == 10 &&
                    result.Characters[index].Health == player.Health &&
                    result.Events.Any(item => item.ActionId == battleId && item.Kind == "BoardTargetConcealed") &&
                    !BoardBattleGeometry.Concealed(resolved, player.Id, resolved.Round + 1),
                    "The real earth step did not conceal the actual move, consume qi or expire on schedule");
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }),
        ("S07 an injured ranked wolf withdraws from the real board without death or spoils", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("妖狼戰術退避", 73419, role);
            var map = world.HexMap!;
            var cell = map.DemoSpiritDeposits!.Deposits[0].Cell;
            string region = RegionGeometry.At(map, cell)!.Id;
            string place = RegionGeometry.LocalPlace(map, cell);
            var rules = map.DemoWildlifeDanger!.HuntEncounter!;
            var wolf = DemoPredatorEncounters.AddWolf(world, map, cell, region, place, rules, useLocalSpirit: true);
            Check(wolf.DemoWolfRank >= 2, "Fixture did not produce a ranked wolf");
            int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var player = world.Characters[index] with { HexPosition = cell, RegionId = region, DemoLocationId = place };
            world.Characters[index] = player;
            var channels = world.CombatRules!.DemoChannels!;
            world.CombatRules = world.CombatRules with
            {
                DemoChannels = channels with { Retreat = channels.Retreat! with { MinimumPercent = 100, MaximumPercent = 100 } }
            };
            var engine = new SimulationEngine(world);
            const string id = "s07-ranked-wolf-withdrawal";
            engine.Submit(new(id, player.Id, wolf.Id, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value);
            var battle = engine.Snapshot();
            battle.BoardBattle!.PlayerAutoCombat = false;
            int enemyIndex = battle.Characters.FindIndex(actor => actor.Id == wolf.Id);
            int wounded = wolf.Health * rules.SpiritWolf!.RetreatHealthPercent / 100;
            battle.Characters[enemyIndex] = wolf with { Health = wounded };
            Check(battle.HexMap!.Ecology!.ActiveCombat.ContainsKey(id) &&
                DemoPredatorEncounters.NeedsRetreat(battle, battle.BoardBattle, battle.Characters[enemyIndex]),
                "The actual injured, bound wolf was not eligible to preserve its life");
            var legacy = WorldCodec.Clone(battle);
            legacy.HexMap!.DemoWildlifeDanger = legacy.HexMap.DemoWildlifeDanger! with
                { HuntEncounter = rules with { SpiritWolf = rules.SpiritWolf with { RetreatHealthPercent = 0 } } };
            Check(!DemoPredatorEncounters.NeedsRetreat(legacy, legacy.BoardBattle!, legacy.Characters[enemyIndex]),
                "The older snapshot enabled withdrawal tactics");
            string file = Path.Combine(Path.GetTempPath(), $"s07-wolf-withdrawal-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = WorldStores.ForPath(file);
                store.Save(file, battle);
                engine = new SimulationEngine(battle);
                var replay = new SimulationEngine(store.Load(file));
                engine.Step(true);
                replay.Step(true);
                var after = replay.Snapshot();
                string pack = after.HexMap!.EcologyCombatants![wolf.Id];
                Check(WorldCodec.Digest(after) == WorldCodec.Digest(engine.Snapshot()) &&
                    after.BoardBattle!.RetreatedActorId == wolf.Id && after.Characters[enemyIndex].Health == wounded &&
                    after.HexMap.Ecology!.Populations.Single(population => population.Id == pack).Count == 1 &&
                    !after.HexMap.Ecology.ActiveCombat.ContainsKey(id) && after.HexMap.Ecology.ResolvedCombat.Contains(id) &&
                    !after.Ledger.Any(entry => entry.ActionId == id),
                    "Withdrawal duplicated an outcome, left combat reserved, killed the wolf, or created spoils");
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }),
        ("S08 first realm water guidance uses real rivers, pays spell resources and restores forced movement", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("御水驗收", 73419, role);
            var map = world.HexMap!;
            var river = map.RiverNetwork!.Reaches.First(reach =>
                map.Tiles.Any(tile => tile.Coord == reach.From && HexNavigation.Passable(tile)) &&
                !map.Sites.Any(site => site.Anchor == reach.From));
            var cell = river.From;
            var region = RegionGeometry.At(map, cell)!.Id;
            string place = RegionGeometry.LocalPlace(map, cell);
            var channels = world.CombatRules!.DemoChannels! with { Hit = null, Critical = null };
            world.CombatRules = world.CombatRules with { DemoChannels = channels };
            int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var original = world.Characters[index];
            var cultivation = original.MortalCultivation!;
            var player = original with
            {
                HexPosition = cell, RegionId = region, DemoLocationId = place,
                MortalCultivation = cultivation with
                {
                    Stage = CultivationStage.Cultivator, Awakening = QiAwakeningStage.Awakened,
                    QiInitiationExperience = world.MortalActionRules!.InitiationExperienceRequired,
                    DemoLife = cultivation.DemoLife! with { VitalityLimit = world.Time!.DemoLifeRules!.FirstRealmYears, TrueQi = 30 }
                }
            };
            world.Characters[index] = player;
            var wolf = DemoPredatorEncounters.AddWolf(world, map, cell, region, place,
                map.DemoWildlifeDanger!.HuntEncounter!, useLocalSpirit: false);
            int enemyIndex = world.Characters.FindIndex(actor => actor.Id == wolf.Id);
            world.Characters[enemyIndex] = wolf with { Health = 80 };
            var engine = new SimulationEngine(world);
            const string id = "s08-water-guided-battle";
            engine.Submit(new(id, player.Id, wolf.Id, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value);
            var battle = engine.Snapshot();
            var cast = Turn(battle, "s08-cast-water", target: wolf.Id, actor: player.Id);
            cast = cast with { BoardTurn = cast.BoardTurn! with
                { GuideWater = true, Channel = BoardAttackChannel.Spell, Element = DemoCombatElement.Water } };
            int cost = DemoWaterGuidance.Cost(battle, battle.Characters[index])!.Value;
            Check(cost == DemoBoardChannels.CastingCost(battle, player, BoardAttackChannel.Spell) +
                DemoBoardElements.ImbuementCost(battle, player) && ActionValidator.Validate(battle, cast) is null,
                "A river did not permit a legal spell at the ordinary combined casting cost");
            Check(DemoWaterGuidance.Cost(battle, player with { MortalCultivation = cultivation }) is null &&
                DemoWaterGuidance.Cost(battle, original with { MortalCultivation = player.MortalCultivation }) is null &&
                ActionValidator.Validate(battle, cast with { BoardTurn = cast.BoardTurn! with { MoveTo = new(0, 1) } }) is not null,
                "A mortal, dry ground or combined movement allowed water guidance");
            var legacy = WorldCodec.Clone(battle);
            legacy.CombatRules = legacy.CombatRules! with { DemoChannels = channels with { WaterGuidance = false } };
            Check(ActionValidator.Validate(legacy, cast) is not null, "An older combat snapshot gained water guidance");
            var blocked = WorldCodec.Clone(battle);
            var opponent = blocked.BoardBattle!.Fighters.Single(fighter => fighter.ActorId == wolf.Id);
            var rear = opponent.Cell with { Depth = 4 };
            blocked.BoardBattle.Fighters[blocked.BoardBattle.Fighters.IndexOf(opponent)] = opponent with { Cell = rear };
            DemoWaterGuidance.Push(blocked, blocked.BoardBattle, opponent with { Cell = rear }, player.Id);
            Check(blocked.BoardBattle.Fighters.Single(fighter => fighter.ActorId == wolf.Id).Cell == rear &&
                !blocked.Events.Any(item => item.Kind == "BoardWaterPushed"), "Water pushed a combatant outside the board");

            engine = new SimulationEngine(battle);
            engine.Submit(cast);
            string file = Path.Combine(Path.GetTempPath(), $"s08-water-guidance-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = WorldStores.ForPath(file);
                store.Save(file, engine.Snapshot());
                var loaded = new SimulationEngine(store.Load(file));
                engine.Step(true);
                loaded.Step(true);
                var result = loaded.Snapshot();
                Check(WorldCodec.Digest(result) == WorldCodec.Digest(engine.Snapshot()) &&
                    result.BoardBattle!.Fighters.Single(fighter => fighter.ActorId == wolf.Id).Cell == new BattleCell(0, 1) &&
                    result.Characters[index].MortalCultivation!.DemoLife!.TrueQi == 30 - cost &&
                    result.Characters[enemyIndex].Health is > 0 and < 80 &&
                    result.Events.Count(item => item.ActionId == id && item.Kind == "BoardWaterPushed") == 1 &&
                    map.RiverNetwork.Reaches.SequenceEqual(result.HexMap!.RiverNetwork!.Reaches),
                    "The cast did not charge, damage, push once or preserve the actual river after reload");
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }),
        ("S08 physical defense adds diminishing damage reduction and keeps the legacy calculation", () =>
        {
            int Damage(int defense) => CombatMath.Damage(100, defense, defenseScale: 100);
            Check(Damage(0) == 100 && Damage(100) == 50 && Damage(200) == 33 && Damage(300) == 25,
                "Additional defense did not have diminishing benefits");
            Check(CombatMath.Damage(16, 10, 2, 1) == 23 &&
                CombatMath.Damage(16, 10, 2, 1, defenseScale: 100) == 30,
                "Legacy resistance or the existing power and variance inputs changed");
        }),
        ("D08 playable wolf den settles the same rounds and population when watched or offscreen", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(candidate => candidate.Id == "wanderer");
            var world = PlayableDemoScenario.Create("狼巢驗收", 73419, role);
            var traveler = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
            var wolf = world.Characters.Single(actor => actor.MonsterKind == MonsterKind.Wolf);
            var den = world.HexMap!.NodeHistory!.Single(node => node.Kind == HexWorldNodeKind.MonsterDen);
            var denTile = world.HexMap.Tiles.Single(tile => tile.Coord == den.Anchor);
            var neighbor = world.HexMap.Tiles.First(tile => tile.Coord.IsAdjacentTo(den.Anchor) && HexNavigation.Passable(tile));
            int denDanger = DemoWildlifeDanger.At(world, denTile)!.Value;
            int nearbyDanger = DemoWildlifeDanger.At(world, neighbor)!.Value;
            var travel = new ActionIntent("parity-travel", traveler.Id, den.Anchor.ToString(), "travel", 1, 0,
                DecisionSource.Player, ActionKind.Travel);
            var watched = new SimulationEngine(world);
            watched.Submit(travel);
            watched.AdvanceTo(HexNavigation.Duration(world, traveler, travel.TargetId) * DiscreteTime.SecondsPerStep(world));
            var arrived = watched.Snapshot();
            Check(arrived.Characters.Single(actor => actor.Id == traveler.Id).HexPosition == den.Anchor,
                "Traveler did not reach the actual den");

            var engage = new ActionIntent("parity-den", traveler.Id, wolf.Id, "combat", 1, 0,
                DecisionSource.Player, ActionKind.Engage);
            arrived.ControlledCharacterId = arrived.Characters.First(actor =>
                actor.Id != traveler.Id && !actor.Hostile && actor.Health > 0 && actor.HexPosition != den.Anchor).Id;
            var offscreen = new SimulationEngine(arrived);
            watched.Submit(engage);
            watched.AdvanceTo(watched.WorldTimeSeconds!.Value);
            var reserved = watched.Snapshot();
            Check(reserved.BoardBattle is { Phase: BoardBattlePhase.Active, PlayerAutoCombat: true } &&
                reserved.HexMap!.Ecology!.ActiveCombat[engage.Id].Count == 1, "Watched battle did not reserve the wolf");
            for (int round = 0; round < reserved.Time!.Rules.MaximumBattleRounds &&
                watched.Snapshot().BoardBattle!.Phase == BoardBattlePhase.Active; round++)
                watched.Step(true);

            offscreen.Submit(engage with { Source = DecisionSource.Npc });
            offscreen.AdvanceTo(offscreen.WorldTimeSeconds!.Value);
            var seen = watched.Snapshot();
            var unseen = offscreen.Snapshot();
            var outcomes = new[] { seen, unseen };
            Check(outcomes.All(result => result.BoardBattle is { Phase: BoardBattlePhase.Finished, Winner: BattleSide.Left } &&
                result.HexMap!.Ecology!.ActiveCombat.Count == 0 &&
                result.HexMap.Ecology.Populations.Single(population => population.Id == den.SourceId).Count == 0 &&
                result.HexMap.NodeHistory!.Single(node => node.Id == den.Id).ClosedAt.HasValue &&
                result.Events.Count(entry => entry.ActionId == engage.Id && entry.Kind == "EcologyCombatSettled" && entry.Detail == "1") == 1),
                "A resolved battle did not release the wolf, settle one casualty and close the den");
            Check(outcomes.All(result => DemoWildlifeDanger.At(result, denTile) < denDanger &&
                DemoWildlifeDanger.At(result, neighbor) == nearbyDanger), "Clearing the den did not lower its local danger correctly");
            var quiet = WorldCodec.Clone(seen);
            quiet.Clock = quiet.Clock with { Tick = quiet.Clock.Tick + quiet.Time!.Rules.TicksPerDay * 10 };
            Check(DemoWildlifeDanger.At(quiet, neighbor) < nearbyDanger &&
                DemoWildlifeDanger.At(quiet, denTile) == DemoWildlifeDanger.At(seen, denTile),
                "Neighboring danger did not decay after the den closed");
            var rounds = seen.Events.Where(entry => entry.ActionId == engage.Id && entry.Kind == "BoardAttacked")
                .Select(entry => entry.Detail).ToArray();
            Check(rounds.Length > 0 && rounds.SequenceEqual(unseen.Events
                .Where(entry => entry.ActionId == engage.Id && entry.Kind == "BoardAttacked").Select(entry => entry.Detail)),
                "Watched and offscreen battles applied different attacks");
            int scale = WorldCodec.Clone(reserved).CombatRules!.PhysicalDefenseScale!.Value;
            var initialAttacker = reserved.Characters.Single(actor => actor.Id == traveler.Id);
            var initialDefender = reserved.Characters.Single(actor => actor.Id == wolf.Id);
            int attack = CharacterProgression.Stats(initialAttacker, reserved.Advancement).Attack;
            int defense = CharacterProgression.Stats(initialDefender, reserved.Advancement).Defense;
            int expected = (int)Math.Clamp((long)attack * scale / (scale + defense), 1, 100);
            var firstStrike = rounds.First(detail => detail.StartsWith($"{traveler.Id}->{wolf.Id}:", StringComparison.Ordinal));
            Check(firstStrike == $"{traveler.Id}->{wolf.Id}:{expected}", "The board did not apply the saved physical defense rule");
            Check(seen.Combats.Single(encounter => encounter.Id == engage.Id) ==
                unseen.Combats.Single(encounter => encounter.Id == engage.Id) &&
                seen.Characters.Single(actor => actor.Id == traveler.Id).Health ==
                unseen.Characters.Single(actor => actor.Id == traveler.Id).Health &&
                seen.Loot.Where(receipt => receipt.CombatId == engage.Id)
                    .SequenceEqual(unseen.Loot.Where(receipt => receipt.CombatId == engage.Id)),
                "Watched and offscreen casualty, survivor or loot records diverged");
            Check(seen.Time!.BattleTime.Single(receipt => receipt.BattleId == engage.Id).RemainingTicks ==
                seen.Time.Rules.BattleActionPoints &&
                unseen.Time!.BattleTime.Single(receipt => receipt.BattleId == engage.Id).RemainingTicks == 0,
                "The world catch-up receipt did not distinguish watched and offscreen timing");
        }),
        ("Player automatic combat can be toggled and follows the shared rules", () =>
        {
            var w = BoardBattleScenario.Create(); var e = new SimulationEngine(w);
            ActionIntent Toggle(string id, bool on) => new(id, "player", w.BoardBattle!.Id, "auto-combat", on ? 1 : 0, 0, DecisionSource.Player, ActionKind.SetBoardAutoCombat);
            Check(!w.BoardBattle!.PlayerAutoCombat, "Auto unexpectedly enabled");
            e.Submit(Toggle("auto-on", true)); Check(e.Step().Single().Accepted, "Enable rejected");
            var on = e.Snapshot(); Check(on.BoardBattle!.PlayerAutoCombat && on.Events.Count(v => v.Kind == "BoardAttacked" && v.Detail.StartsWith("player->")) == 1, "Auto did not attack on enable round");
            e.Submit(Toggle("auto-off", false)); e.Step(); var off = e.Snapshot();
            Check(!off.BoardBattle!.PlayerAutoCombat && off.Events.Count(v => v.Kind == "BoardAttacked" && v.Detail.StartsWith("player->")) == 1, "Disable did not stop auto");
            Check(ActionValidator.Validate(off, Toggle("wrong-source", true) with { Source = DecisionSource.Npc, ActorId = "ally" }) is not null, "NPC could change player setting");
        }),
        ("Manual player turn takes precedence over automatic battle", () =>
        {
            var w = BoardBattleScenario.Create(); w.BoardBattle!.PlayerAutoCombat = true; var e = new SimulationEngine(w);
            e.Submit(Turn(w)); e.Step(); var end = e.Snapshot();
            Check(!end.Events.Any(v => v.Kind == "BoardAttacked" && v.Detail.StartsWith("player->")), "Auto overrode manual wait");
            Check(end.Events.Count(v => v.Kind == "BoardTurnStarted" && v.Detail.EndsWith(":player")) == 1, "Player took extra turn");
        }),
        ("Player automatic combat persists and stops at terminal battle", () =>
        {
            var w = BoardBattleScenario.Create(); w.BoardBattle!.PlayerAutoCombat = true;
            var e = new SimulationEngine(w); var resumed = new SimulationEngine(WorldCodec.Clone(w));
            for (int n = 0; n < 100; n++) { e.Step(true); resumed.Step(true); }
            var end = e.Snapshot(); Check(WorldCodec.Digest(end) == WorldCodec.Digest(resumed.Snapshot()), "Auto save continuation diverged");
            Check(end.BoardBattle!.Phase == BoardBattlePhase.Finished, "Auto battle never finished");
            int count = end.Events.Count(v => v.Kind == "BoardAttacked"); e.Step(true);
            Check(e.Snapshot().Events.Count(v => v.Kind == "BoardAttacked") == count, "Auto attacked after battle");
            Check(!NewGameFactory.CreateLike(end, "新行者").BoardBattle!.PlayerAutoCombat, "New game retained enabled auto");
        }),        ("Board rounds advance once per Tick with frozen speed and ordinal ties", () =>
        {
            var w = BoardBattleScenario.Create(); var e = new SimulationEngine(w); e.Step(); var end = e.Snapshot();
            Check(end.BoardBattle!.Round == 1 && end.Clock.Tick == 1, "Round/Tick ratio wrong");
            Check(end.BoardBattle.LastInitiative.SequenceEqual(new[] { "player", "ally", "enemy-archer", "npc" }), "Initiative tie order wrong");
            Check(end.Characters.All(c => c.Health == 100), "Uncommanded actors did not wait");
        }),
        ("Board turn moves then attacks once and rejects duplicate turns", () =>
        {
            var w = BoardBattleScenario.Create(); w.BoardBattle!.Fighters[0] = w.BoardBattle.Fighters[0] with { Cell = new(2, 1) };
            var e = new SimulationEngine(w); e.Submit(Turn(w, move: new(2, 0), target: "npc")); e.Submit(Turn(w, "duplicate", target: "npc"));
            var result = e.Step(); var end = e.Snapshot();
            Check(result.Count(r => r.Accepted) == 1 && end.Characters.Single(c => c.Id == "npc").Health == 90, "Turn duplicated or attack preceded move");
            Check(end.Events.Single(v => v.Kind == "BoardMoved").Sequence < end.Events.Single(v => v.Kind == "BoardAttacked").Sequence, "Phase order wrong");
            Check(end.Characters.Single(c => c.Id == "player").DemoLocationId == w.Characters.Single(c => c.Id == "player").DemoLocationId, "Board move changed world location");
            e.Submit(Turn(end, "second-turn", move: new(2, 1))); e.Step(); Check(e.Snapshot().BoardBattle!.Round == 2, "Next round order unavailable");
        }),
        ("Board orders reject cross control stale rounds illegal cells and occupied incapacitated cells", () =>
        {
            var w = BoardBattleScenario.Create();
            Check(ActionValidator.Validate(w, Turn(w, actor: "ally")) is not null, "Player controlled ally");
            Check(ActionValidator.Validate(w, Turn(w) with { BoardTurn = new(w.BoardBattle!.Id, 2) }) is not null, "Stale/future round accepted");
            Check(ActionValidator.Validate(w, Turn(w, move: new(5, 0))) is not null, "Out of bounds accepted");
            Check(ActionValidator.Validate(w, Turn(w, move: new(2, 2))) is not null, "Two step move accepted");
            Check(ActionValidator.Validate(w, Turn(w, target: "ally")) is not null, "Ally attack accepted");
            w.BoardBattle!.Fighters[1] = w.BoardBattle.Fighters[1] with { Cell = new(2, 1) };
            w.Characters = w.Characters.Select(c => c.Id == "ally" ? c with { Health = 0 } : c).ToList();
            Check(ActionValidator.Validate(w, Turn(w, move: new(2, 1))) is not null, "Incapacitated actor did not occupy cell");
            Check(ActionValidator.Validate(w, new("other-action", "player", "sect", "spirit-stone", 1, 0, DecisionSource.Player)) is not null, "Combatant could trade outside battle");
        }),
        ("Board target rules enforce nearest active same row and ranged distance", () =>
        {
            var a = new BoardFighter("a", BattleSide.Left, new(2, 0), 1, 10);
            var front = new BoardFighter("f", BattleSide.Right, new(2, 0), 1, 1);
            var rear = new BoardFighter("r", BattleSide.Right, new(2, 2), 1, 1);
            Check(BoardBattleGeometry.CanTarget(a, front, new[] { front, rear }) && !BoardBattleGeometry.CanTarget(a, rear, new[] { front, rear }), "Melee bypassed nearest");
            Check(BoardBattleGeometry.CanTarget(a, rear, new[] { rear }), "No active front but rear blocked");
            var other = rear with { Cell = new(3, 3) };
            Check(!BoardBattleGeometry.CanTarget(a, other, new[] { other }), "Melee crossed row");
            Check(BoardBattleGeometry.CanTarget(a with { Ranged = true, Range = 5 }, other, new[] { other }), "Ranged limit rejected");
            Check(!BoardBattleGeometry.CanTarget(a with { Ranged = true, Range = 4 }, other, new[] { other }), "Out of range accepted");
        }),
        ("Board last incapacity stops remaining initiative and awards no unconfirmed loot", () =>
        {
            var w = BoardBattleScenario.Create(); w.Characters = w.Characters.Select(c => c.Id == "npc" ? c with { Health = 1 } : c.Id == "enemy-archer" ? c with { Health = 0 } : c).ToList();
            var e = new SimulationEngine(w); e.Submit(Turn(w, target: "npc")); e.Step(); var end = e.Snapshot();
            Check(end.BoardBattle!.Phase == BoardBattlePhase.Finished && end.BoardBattle.Winner == BattleSide.Left, "Last enemy did not end battle");
            Check(end.Events.Count(v => v.Kind == "BoardTurnStarted") == 1 && end.Events.Count(v => v.Kind == "BoardBattleEnded") == 1, "Round continued or ended twice");
            Check(end.Ledger.Count == w.Ledger.Count && end.Loot.Count == 0, "Prototype awarded loot");
        }),
        ("Board maximum round executes every turn then draws", () =>
        {
            var w = BoardBattleScenario.Create(); w.BoardRules = new(1); var e = new SimulationEngine(w); e.Step(); var end = e.Snapshot();
            Check(end.BoardBattle!.Phase == BoardBattlePhase.Finished && end.BoardBattle.Winner is null, "Round cap did not draw");
            Check(end.Events.Count(v => v.Kind == "BoardTurnStarted") == 4, "Round cap stopped inside first turn");
        }),
        ("Board NPC autonomy and pending orders resume identically and reset same scenario", () =>
        {
            var w = BoardBattleScenario.Create(); var e = new SimulationEngine(w); e.Submit(Turn(w, target: "npc"));
            var resumed = new SimulationEngine(e.Snapshot());
            for (int n = 0; n < 20; n++) { e.Step(true); resumed.Step(true); }
            var end = e.Snapshot(); Check(WorldCodec.Digest(end) == WorldCodec.Digest(resumed.Snapshot()), "Pending turn resume diverged");
            Check(end.Events.Any(v => v.Kind == "BoardAttacked" && !v.Detail.StartsWith("player->", StringComparison.Ordinal)), "NPCs never attacked");
            var fresh = NewGameFactory.CreateLike(end, "新行者"); Check(fresh.BoardBattle!.Round == 0 && fresh.Characters.All(c => c.Health == 100), "New game lost scenario/reset");
        }),
        ("Board five versus five preserves cap and resolves deterministic rounds", () =>
        {
            var w = BoardBattleScenario.Create(); w.BoardBattle!.Fighters.Clear();
            for (int n = 0; n < 10; n++)
            {
                string id = n == 0 ? "player" : n == 5 ? "npc" : "unit:" + n;
                if (!w.Characters.Any(c => c.Id == id)) w.Characters.Add(new(id, id));
                w.BoardBattle.Fighters.Add(new(id, n < 5 ? BattleSide.Left : BattleSide.Right, new(n % 5, 0), 10, 1));
            }
            var e = new SimulationEngine(w); e.Step(true);
            Check(e.Snapshot().BoardBattle!.LastInitiative.Count == 10, "Five versus five missing turns");
        })
    };
}

