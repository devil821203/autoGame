using Cultivation.AI;
using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class ExpeditionObservations
{
    public static IEnumerable<HuntMission> VisibleCommissions(WorldState world, CharacterState actor)
    {
        bool atBoard = HuntActions.AtBoard(world, actor);
        return world.Hunts.Where(mission => mission.Participants.Contains(actor.Id) ||
            atBoard && mission.OrganizationId == actor.OrganizationId);
    }

    internal static ExpeditionObservation? Observe(WorldState w, CharacterState a)
    {
        if (w.PartyRules is not { } rules || a.OrganizationId is null || a.Hostile) return null;
        var p = PartyActions.For(w, a.Id);
        var contacts = w.Characters.Where(b => PartyActions.Nearby(w,a,b) && b.Health >= rules.MinimumHealth && (b.Aspiration == Aspiration.Combat || b.CombatDrive >= 1) &&
            PartyActions.For(w, b.Id) is null && PartyActions.Available(w, b.Id) && !w.PartyInvitations.Any(v => v.FromId == a.Id && v.ToId == b.Id && v.ExpiresTick > w.Clock.Tick)).OrderByDescending(b => b.Aspiration == Aspiration.Combat).ThenBy(b => b.Id, StringComparer.Ordinal).Take(3).Select(b => b.Id).ToArray();
        var invitation = w.PartyInvitations.FirstOrDefault(v => v.ToId == a.Id && v.Status == PartyInviteStatus.Pending && v.ExpiresTick > w.Clock.Tick &&
            w.Characters.Any(b => b.Id == v.FromId && PartyActions.Nearby(w,a,b) && PartyActions.Available(w, b.Id)));
        var notices = VisibleCommissions(w, a).Where(h =>
            h.OrganizationId == a.OrganizationId && h.DeadlineTick > w.Clock.Tick + 5 && h.Kills < h.Required)
            .Select(h => new HuntNotice(h.Id, h.Target, h.RewardPerKill, h.Participants.Contains(a.Id))).ToArray();
        return new(a.OrganizationId, "expedition:" + a.OrganizationId, w.Clock.Tick, p?.Id, p?.LeaderId, p?.Members.Count ?? 0, rules.MaximumMembers,
            p is not null && PartyActions.ReadyToExplore(w,p), contacts, invitation?.Id, notices);
    }
}
