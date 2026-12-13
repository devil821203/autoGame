using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class BoardBattleIntegrity
{
    internal static void Validate(WorldState w)
    {
        if (w.BoardRules is null && w.BoardBattle is null) return;
        if (w.BoardRules is not { } rules || w.BoardBattle is not { } b || rules.MaximumRounds is < 1 or > 1000 ||
            string.IsNullOrWhiteSpace(b.Id) || b.Round < 0 || b.Round > rules.MaximumRounds || !Enum.IsDefined(b.Phase) ||
            b.Fighters.Count is < 2 or > 10 || b.Fighters.Select(f => f.ActorId).Distinct(StringComparer.Ordinal).Count() != b.Fighters.Count ||
            Enum.GetValues<BattleSide>().Any(side => b.Fighters.Count(f => f.Side == side) is < 1 or > 5) ||
            b.Fighters.Any(f => !Enum.IsDefined(f.Side) || !f.Cell.InBounds || f.Speed is < 0 or > 10000 || f.Range is < 1 or > 100 ||
                !w.Characters.Any(c => c.Id == f.ActorId)))
            throw new InvalidDataException("Invalid board battle definition");
        if (b.PlayerAutoRetreat &&
            (b.Fighters.Count != 2 || w.CombatRules?.DemoChannels?.Retreat?.AutomaticHealthThreshold is null))
            throw new InvalidDataException("Invalid automatic retreat authorization");
        if (b.RetreatedActorId is { } retreated &&
            (w.CombatRules?.DemoChannels?.Retreat is null || b.Phase != BoardBattlePhase.Finished || b.Winner is not null ||
                b.Fighters.Count != 2 || b.Round == 0 || !b.Fighters.Any(fighter => fighter.ActorId == retreated)))
            throw new InvalidDataException("Invalid board retreat result");
        if (b.Fighters.Select(f => (f.Side, f.Cell)).Distinct().Count() != b.Fighters.Count) throw new InvalidDataException("Occupied board cell" );
        if ((b.Winner is { } winner && !Enum.IsDefined(winner)) || b.Phase == BoardBattlePhase.Active && b.Winner is not null ||
            b.LastInitiative.Distinct(StringComparer.Ordinal).Count() != b.LastInitiative.Count ||
            b.LastInitiative.Any(id => !b.Fighters.Any(f => f.ActorId == id)) ||
            b.Orders.Select(o => o.ActorId).Distinct(StringComparer.Ordinal).Count() != b.Orders.Count ||
            b.Orders.Any(o => !b.Fighters.Any(f => f.ActorId == o.ActorId) || o.Order.BattleId != b.Id ||
                o.Order.Round != b.Round + 1 || o.Order.MoveTo is { InBounds: false } || !Enum.IsDefined(o.Order.Channel) ||
                o.Order.Channel != BoardAttackChannel.Physical && (o.Order.AttackTargetId is null || w.CombatRules?.DemoChannels is null) ||
                o.Order.Element is { } element && (!Enum.IsDefined(element) || o.Order.AttackTargetId is null ||
                    w.CombatRules?.DemoChannels?.Elements is null) ||
                o.Order.GuideWater && (w.CombatRules?.DemoChannels?.WaterGuidance != true ||
                    !DemoWaterGuidance.IsWaterOrder(o.Order)) ||
                o.Order.Retreat && (w.CombatRules?.DemoChannels?.Retreat is null || b.Fighters.Count != 2 ||
                    o.Order is not { MoveTo: null, AttackTargetId: null, TechniqueId: null, Reinforce: false, Channel: BoardAttackChannel.Physical }) ||
                o.Order.Reinforce && (w.CombatRules?.DemoChannels?.Reinforcement is null ||
                    o.Order is not { MoveTo: null, AttackTargetId: null, TechniqueId: null, EarthStep: false,
                        Retreat: false, Channel: BoardAttackChannel.Physical }) ||
                o.Order.TechniqueId is { } id && (o.Order is not { Channel: BoardAttackChannel.Physical, AttackTargetId: not null } ||
                    w.CombatRules?.DemoChannels?.PhysicalTechniques?.Contains(id, StringComparer.Ordinal) != true) ||
                o.Order.EarthStep && (w.CombatRules?.DemoChannels?.EarthStep is null ||
                    o.Order is not { MoveTo: not null, AttackTargetId: null, TechniqueId: null, Retreat: false, Channel: BoardAttackChannel.Physical })))
            throw new InvalidDataException("Invalid board battle turn state");
        BoardTechniques.ValidateUses(w, b);
        if (b.WeaknessObservations is { } observations)
        {
            var pairs = new HashSet<(string, string)>();
            foreach (var observation in observations)
            {
                if (observation is null || !pairs.Add((observation.ObserverId, observation.TargetId)) ||
                    b.Fighters.SingleOrDefault(fighter => fighter.ActorId == observation.ObserverId) is not { } observer ||
                    b.Fighters.SingleOrDefault(fighter => fighter.ActorId == observation.TargetId) is not { } target ||
                    observer.Side == target.Side ||
                    DemoBoardWeaknesses.ApplicableRules(w, w.Characters.Single(actor => actor.Id == target.ActorId)) is not { } weakness ||
                    observation.Perceived && weakness.PerceptionThreshold is null ||
                    observation.SuccessfulHits < (observation.Perceived ? 0 : 1) || observation.SuccessfulHits > weakness.ObservationHits ||
                    observation.LastObservedRound < Math.Max(1, observation.SuccessfulHits) || observation.LastObservedRound > b.Round)
                    throw new InvalidDataException("Invalid board weakness observation");
            }
        }
        if (b.DemoReserves is { } reserves && (w.CombatRules?.DemoChannels is not { SpiritCost: > 0 } channels ||
            reserves.Any(pair => !b.Fighters.Any(fighter => fighter.ActorId == pair.Key) || pair.Value is not { } used ||
                !channels.ValidSpiritExpenditure(used.SpentSpirit, b.Round) ||
                used.SpiritAbsorbed < 0 || used.QiAbsorbed < 0 || used.SkipTurnRound < 0 || used.ConcealedThroughRound < 0 ||
                used.ReinforcedThroughRound < 0 || used.ReinforcedThroughRound > 0 &&
                    (channels.Reinforcement is not { } protection || b.Round == 0 ||
                        used.ReinforcedThroughRound > b.Round + protection.DurationRounds - 1) ||
                used.ConcealedThroughRound > 0 && (channels.EarthStep is not { } earth || b.Round == 0 ||
                    used.ConcealedThroughRound > b.Round + earth.ConcealedRounds - 1) ||
                used.SkipTurnRound > 0 && (channels.Control is null || used.SkipTurnRound < 2 ||
                    used.SkipTurnRound > Math.Min(rules.MaximumRounds, b.Round + 1)))))
            throw new InvalidDataException("Invalid demo battle reserves");
        if (w.Combats.Any(c => c.Status == CombatStatus.Active && b.Fighters.Any(f => f.ActorId == c.InitiatorId || f.ActorId == c.DefenderId || c.Allies?.Contains(f.ActorId) == true)) ||
            b.Phase == BoardBattlePhase.Active && w.Scheduled.Any(s => b.Fighters.Any(f => f.ActorId == s.Intent.ActorId)))
            throw new InvalidDataException("Board combatant is already busy");
    }
}


