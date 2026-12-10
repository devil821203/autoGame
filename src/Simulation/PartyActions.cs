using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class PartyActions
{
    internal static PartyState? For(WorldState w, string actor) => w.Parties.SingleOrDefault(p => p.Members.Contains(actor));
    internal static bool Handles(ActionKind k) => k is ActionKind.InviteParty or ActionKind.AcceptParty or ActionKind.DeclineParty or ActionKind.LeaveParty or ActionKind.WaitParty;
    internal static bool Available(WorldState w, string actor) => CombatActions.Active(w, actor) is null && !w.Scheduled.Any(t => t.Intent.ActorId == actor);
    public static bool Nearby(WorldState w, CharacterState a, CharacterState b) =>
        a.Id != b.Id && a.OrganizationId is not null && a.OrganizationId == b.OrganizationId &&
        !a.Hostile && !b.Hostile && a.RegionId == b.RegionId && a.DemoLocationId == b.DemoLocationId &&
        (w.HexMap is not { } map || HexNavigation.Position(map,a) == HexNavigation.Position(map,b));
    internal static string? Validate(WorldState w, ActionIntent i)
    {
        if (w.PartyRules is not { } r || i.ResourceId != "party" || i.Quantity != 1 || i.DurationTicks != 0 || i.MissionId is not null || !Available(w, i.ActorId)) return "Party unavailable or actor busy";
        var a = w.Characters.Single(c => c.Id == i.ActorId); var party = For(w, a.Id);
        if (i.Kind == ActionKind.WaitParty) return party?.Id == i.TargetId && AtDungeon(w,a) ? null : "No party to wait for";
        if (i.Kind == ActionKind.LeaveParty) return party?.Id == i.TargetId ? null : "No matching party";
        if (i.Kind == ActionKind.InviteParty)
        {
            var b = w.Characters.SingleOrDefault(c => c.Id == i.TargetId);
            return b is not null && Nearby(w, a, b) && a.Health >= r.MinimumHealth && b.Health >= r.MinimumHealth && Available(w, b.Id) && For(w, b.Id) is null &&
                (party is null || party.LeaderId == a.Id && party.Members.Count < r.MaximumMembers) &&
                !w.PartyInvitations.Any(v => v.FromId == a.Id && v.ToId == b.Id && Unexpired(w,v)) && r.InvitationTicks <= long.MaxValue - w.Clock.Tick ? null : "Party invitation not feasible";
        }
        var invitation = w.PartyInvitations.SingleOrDefault(v => v.Id == i.TargetId && v.ToId == a.Id && v.Status == PartyInviteStatus.Pending && Unexpired(w,v));
        if (invitation is null) return "Invitation unavailable";
        if (i.Kind == ActionKind.DeclineParty) return null;
        var leader = w.Characters.Single(c => c.Id == invitation.FromId); var other = For(w, leader.Id);
        return party is null && Nearby(w, a, leader) && a.Health >= r.MinimumHealth && leader.Health >= r.MinimumHealth && Available(w, leader.Id) &&
            (other is null || other.LeaderId == leader.Id && other.Members.Count < r.MaximumMembers) ? null : "Party acceptance no longer feasible";
    }
    internal static void Execute(WorldState w, ActionIntent i)
    {
        if (i.Kind == ActionKind.WaitParty) { ActionExecutor.Emit(w, i.Id, "PartyWaiting", i.ActorId); return; }
        var changed=new HashSet<string>(StringComparer.Ordinal){i.ActorId};
        string? inviteRecipient=null;
        if (i.Kind == ActionKind.InviteParty) {
            w.PartyInvitations.Add(new PartyInvitation(i.Id, i.ActorId, i.TargetId, w.Clock.Tick + w.PartyRules!.InvitationTicks) { ExpiresAtSeconds = w.Time?.DiscreteEvents?.IndependentWorldEvents == true ? checked(w.Time.DiscreteEvents.WorldTime + w.PartyRules.InvitationTicks * DiscreteTime.SecondsPerStep(w)) : null });
            inviteRecipient=i.TargetId;
        }
        else if (i.Kind == ActionKind.LeaveParty)
        {
            var p = For(w, i.ActorId)!; w.Parties.Remove(p);
            changed.UnionWith(p.Members);
            var remaining = p.Members.Where(id => id != i.ActorId).ToList();
            if (remaining.Count >= 2) w.Parties.Add(p with { Members = remaining, LeaderId = remaining.Contains(p.LeaderId) ? p.LeaderId : remaining[0] });
        }
        else
        {
            var v = w.PartyInvitations.Single(v => v.Id == i.TargetId);
            changed.Add(v.FromId);
            w.PartyInvitations[w.PartyInvitations.IndexOf(v)] = v with { Status = i.Kind == ActionKind.AcceptParty ? PartyInviteStatus.Accepted : PartyInviteStatus.Declined };
            if (i.Kind == ActionKind.AcceptParty)
            {
                var p = For(w, v.FromId);
                if (p is null) w.Parties.Add(new(v.Id, v.FromId, [v.FromId, i.ActorId]));
                else {
                    w.Parties[w.Parties.IndexOf(p)] = p with { Members = [.. p.Members, i.ActorId] };
                    changed.UnionWith(p.Members);
                }
            }
        }
        ActionExecutor.Emit(w, i.Id, "Party" + i.Kind, $"{i.ActorId}:{i.TargetId}");
        Notify(w,changed,DecisionTrigger.StateChanged);
        if(inviteRecipient is {} recipient)Notify(w,[recipient],DecisionTrigger.KnownNotification);
    }
    private static void Notify(WorldState w,IEnumerable<string> recipients,DecisionTrigger reason)
    {
        if(w.Time?.EventDecisions is null)return;
        foreach(string id in recipients.Distinct(StringComparer.Ordinal).OrderBy(id=>id,StringComparer.Ordinal))
            EventDecisions.Request(w,id,reason);
    }
    private static bool Unexpired(WorldState w, PartyInvitation invitation) =>
        invitation.ExpiresAtSeconds is long due && w.Time?.DiscreteEvents is { } events
            ? due > events.WorldTime : invitation.ExpiresTick > w.Clock.Tick;

    internal static void Advance(WorldState w) => Advance(w, true, null);
    internal static void Advance(WorldState w, bool expire = true, string? invitationId = null)
    {
        foreach (var v in w.PartyInvitations.Where(v => expire && v.Status == PartyInviteStatus.Pending && (invitationId is null || v.Id == invitationId) && !Unexpired(w,v)).ToArray())
        {
            w.PartyInvitations[w.PartyInvitations.IndexOf(v)] = v with { Status = PartyInviteStatus.Expired };
            Notify(w,[v.FromId,v.ToId],DecisionTrigger.StateChanged);
        }
        foreach (var p in w.Parties.ToArray())
        {
            var leader = w.Characters.Single(c => c.Id == p.LeaderId);
            var members = p.Members.Where(id => w.Characters.Any(c => c.Id == id && c.OrganizationId is not null && c.OrganizationId == leader.OrganizationId && !c.Hostile)).ToList();
            if (members.Count == p.Members.Count) continue;
            w.Parties.Remove(p);
            if (members.Count >= 2) w.Parties.Add(p with { Members = members, LeaderId = members.Contains(p.LeaderId) ? p.LeaderId : members[0] });
            ActionExecutor.Emit(w, p.Id, "PartyMembershipChanged", string.Join(",", members));
            Notify(w,p.Members,DecisionTrigger.StateChanged);
        }
    }
    private static bool AtDungeon(WorldState w, CharacterState actor) =>
        actor.RegionId == "valley" && actor.DemoLocationId == "dungeon" &&
        (w.HexMap is not { } map || RegionGeometry.Resolve(map,actor,"dungeon") == HexNavigation.Position(map,actor));

    internal static bool ReadyToExplore(WorldState w, PartyState party) =>
        party.Members.All(id => w.Characters.Any(c => c.Id == id && AtDungeon(w,c) && c.Health >= w.PartyRules!.MinimumHealth) &&
            Available(w,id));

    internal static string? ValidateExploration(WorldState w, string actor)
    {
        var p = For(w, actor);
        if (p is null) return null;
        return p.LeaderId == actor && ReadyToExplore(w,p) ? null : "Wait for party leader and available healthy members at dungeon";
    }
}
