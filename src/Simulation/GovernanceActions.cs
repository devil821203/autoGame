using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class GovernanceActions
{
    internal static bool Handles(ActionKind k) => k is ActionKind.SetOrganizationPolicy or ActionKind.ApplyToOrganization or ActionKind.LeaveOrganization or ActionKind.PromoteMember or ActionKind.DemoteMember or ActionKind.ExpelMember or ActionKind.RewardMember;
    internal static bool ValidPolicy(OrganizationPolicy p) => p.MaximumMembers is >= 1 and <= 10000 && p.MinimumReputation >= 0;
    internal static bool CanManageMissions(WorldState w, CharacterState a, OrganizationState o) => o.LeaderId == a.Id || a.OrganizationId == o.Id && a.Position == OrganizationPosition.Elder && w.OrganizationPolicies.Any(p => p.OrganizationId == o.Id);
    internal static string? Validate(WorldState w, ActionIntent i)
    {
        bool reward = i.Kind == ActionKind.RewardMember;
        bool welfare = reward && w.SocialRules?.MemberWelfareItems?.Contains(i.ResourceId, StringComparer.Ordinal) == true;
        if (w.SocialRules is null || i.DurationTicks != 0 || i.MissionId is not null || i.Quantity <= 0 ||
            (!reward && (i.Quantity != 1 || i.ResourceId != "organization")) ||
            (reward && !welfare && i.ResourceId != "spirit-stone")) return "Invalid governance action";
        var a = w.Characters.Single(c => c.Id == i.ActorId);
        string? orgId = i.Kind is ActionKind.SetOrganizationPolicy or ActionKind.ApplyToOrganization or ActionKind.LeaveOrganization ? i.TargetId : i.OrganizationId;
        var o = w.Organizations.SingleOrDefault(o => o.Id == orgId);
        if (o is null || o.RegionId != a.RegionId || w.Scheduled.Any(s => s.Intent.ActorId == a.Id)) return "No available local organization";
        var p = w.OrganizationPolicies.SingleOrDefault(p => p.OrganizationId == o.Id);
        if (i.Kind == ActionKind.ApplyToOrganization)
        {
            if (DemoClanLineage.AdmissionError(w, o.Id, a) is { } lineageError) return lineageError;
            return p is not null && p.OpenApplications && !a.Hostile && a.OrganizationId is null && a.Reputation >= p.MinimumReputation && w.Characters.Count(c => c.OrganizationId == o.Id) < p.MaximumMembers && w.Characters.Count(c=>c.OrganizationId==o.Id)<OrganizationCapacity.MemberLimit(w,o.Id) ? null : "Admission requirements not met";
        }
        if (i.Kind == ActionKind.LeaveOrganization)
            return a.OrganizationId == o.Id && o.LeaderId != a.Id && a.Position != OrganizationPosition.Leader ? null : "Leader must arrange succession before leaving";
        if (o.LeaderId != a.Id) return "Only leader may govern";
        if (i.Kind == ActionKind.SetOrganizationPolicy)
        {
            if (i.Policy is not { } next || next.OrganizationId != o.Id || !ValidPolicy(next)) return "Invalid organization policy";
            if (next.CreedSelection is null) return null;
            return w.DemoCreeds is { } catalog && o.Founding is not null
                ? catalog.SelectionError(o.Kind, next.CreedSelection, a.Reputation)
                : "此組織沒有可變更的固定信條。";
        }
        var target = w.Characters.SingleOrDefault(c => c.Id == i.TargetId);
        if (target is null || target.Id == a.Id || target.OrganizationId != o.Id || target.Position == OrganizationPosition.Leader || target.RegionId != o.RegionId) return "Invalid local member";
        if (i.Kind == ActionKind.PromoteMember && target.Position != OrganizationPosition.Member || i.Kind == ActionKind.DemoteMember && target.Position != OrganizationPosition.Elder) return "Invalid appointment";
        if (welfare && (target.Health <= 0 || !PaidLifeServices.Present(a, target))) return "發放實物福利需要與存活成員同地。";
        if (reward && (Inventory.Balance(w, o.Id, i.ResourceId) < i.Quantity ||
            !InventoryCapacity.CanReceive(w, target.Id, i.ResourceId, i.Quantity)))
            return welfare ? "組織可用福利庫存不足。" : "Insufficient available reward funds";
        return null;
    }

    internal static void Execute(WorldState w, ActionIntent i)
    {
        if (i.Kind == ActionKind.SetOrganizationPolicy)
        {
            var previous = w.OrganizationPolicies.SingleOrDefault(p => p.OrganizationId == i.TargetId);
            var policy = i.Policy! with { CreedSelection = null };
            w.OrganizationPolicies.RemoveAll(p => p.OrganizationId == i.TargetId);
            w.OrganizationPolicies.Add(policy);
            int ownerIndex = w.Organizations.FindIndex(owner => owner.Id == i.TargetId);
            var organization = w.Organizations[ownerIndex];
            bool creedChanged = false;
            if (i.Policy!.CreedSelection is { } requested)
            {
                var selected = requested.OrderBy(id => id, StringComparer.Ordinal).ToArray();
                var prior = organization.CreedIds ?? [];
                creedChanged = !prior.OrderBy(id => id, StringComparer.Ordinal).SequenceEqual(selected);
                if (creedChanged)
                {
                    var members = w.Characters.Where(actor => actor.OrganizationId == organization.Id).ToArray();
                    var previousRecognition = members.Select(actor => w.DemoCreeds?.Recognition(w, actor)).ToArray();
                    w.Organizations[ownerIndex] = organization with { CreedIds = selected.Length == 0 ? null : selected };
                    var currentRecognition = members.Select(actor => w.DemoCreeds?.Recognition(w, actor)).ToArray();
                    ActionExecutor.Emit(w, i.Id, "OrganizationCreedsChanged", System.Text.Json.JsonSerializer.Serialize(new
                    {
                        Organization = organization.Id, Previous = prior, Selected = selected,
                        RecognizingMembersBefore = previousRecognition.Count(entry => entry is not null),
                        RecognizingMembersAfter = currentRecognition.Count(entry => entry is not null)
                    }));
                }
            }
            if ((previous != policy || creedChanged) && w.Time?.EventDecisions is not null)
            {
                foreach (var observer in w.Characters.Where(actor => actor.MonsterKind == MonsterKind.None && actor.Health > 0 &&
                    actor.RegionId == organization.RegionId).OrderBy(actor => actor.Id, StringComparer.Ordinal))
                    EventDecisions.Request(w, observer.Id, DecisionTrigger.KnownNotification);
            }
        }
        else if (i.Kind == ActionKind.RewardMember)
        {
            bool money = i.ResourceId == "spirit-stone";
            ActionExecutor.Transfer(w, i, i.OrganizationId!, i.TargetId, money ? "OrganizationReward" : "OrganizationWelfare");
            OrganizationMemberTreatmentActions.Record(w, i.TargetId, i.OrganizationId!, i.Id, OrganizationMemberTreatment.Benefit);
            if (money) SocialActions.Adjust(w, i.TargetId, i.ActorId, 2, 2, 0, actionId: i.Id, kind: RelationshipInteractionKind.Reward);
        }
        else
        {
            bool self = i.Kind is ActionKind.ApplyToOrganization or ActionKind.LeaveOrganization;
            int index = w.Characters.FindIndex(c => c.Id == (self ? i.ActorId : i.TargetId));
            var a = w.Characters[index];
            w.Characters[index] = i.Kind switch
            {
                ActionKind.ApplyToOrganization => a with { OrganizationId = i.TargetId, Position = OrganizationPosition.Member },
                ActionKind.LeaveOrganization or ActionKind.ExpelMember => a with { OrganizationId = null,
                    Position = OrganizationPosition.None, MemberExperience = null },
                ActionKind.PromoteMember => a with { Position = OrganizationPosition.Elder },
                _ => a with { Position = OrganizationPosition.Member }
            };
            if (i.Kind == ActionKind.ExpelMember)
                SocialActions.Adjust(w, i.TargetId, i.ActorId, -5, -5, 5, actionId: i.Id, kind: RelationshipInteractionKind.Expulsion);
            if (i.Kind is ActionKind.LeaveOrganization or ActionKind.ExpelMember)
            {
                SectFacilityActions.ClearMembership(w, a.Id, i.Id);
                MissionActions.WithdrawMembershipMissions(w, a.Id, a.OrganizationId!, i.Id);
            }
            EventDecisions.Request(w,a.Id,DecisionTrigger.StateChanged);
            if(self&&w.Organizations.Single(o=>o.Id==i.TargetId).LeaderId is {} leader)
                EventDecisions.Request(w,leader,DecisionTrigger.KnownNotification);
        }
        ActionExecutor.Emit(w, i.Id, "Governance", $"{i.Kind}:{i.ActorId}:{i.TargetId}");
    }
}
