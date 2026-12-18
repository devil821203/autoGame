using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class OrganizationLaborDecisions
{
    internal static ActionIntent? Choose(WorldState w,CharacterState actor)
    {
        if (w.DemoVillageRecruitment is not null && ChooseVillageRecruitment(w, actor) is { } villageOrder)
            return villageOrder;
        if(w.LaborAutonomy is not { } auto||w.OrganizationDevelopment is not { } policy||w.SettlementOrganizationDemo is not { } profile||
            actor.Id==w.ControlledCharacterId||actor.OrganizationId!=profile.Organization.Id||
            !w.Organizations.Any(o=>o.Id==profile.Organization.Id&&o.LeaderId==actor.Id)||actor.Health<=0||actor.SeverelyInjured||CombatActions.Active(w,actor.Id) is not null)return null;
        string owner=profile.Organization.Id;long money=Inventory.Balance(w,owner,"spirit-stone");int count=OrganizationCapacity.LaborCount(w,owner);
        ActionKind? kind=null;var rules=w.OrganizationLaborRules!;
        bool CanRecruit(long cost,int salaryCount)=>money>=policy.ReserveMoney&&
            OrganizationLaborActions.CanFundPayroll(money-policy.ReserveMoney,cost,salaryCount,rules.DailySalary,auto.SalaryReserveDays)&&
            Inventory.Balance(w,owner,"wood")>=policy.ReserveWood;
        if(count<auto.TargetLaborers&&count<OrganizationCapacity.LaborLimit(w,owner)&&CanRecruit(rules.RecruitmentCost,count+1))kind=ActionKind.RecruitOrganizationLabor;
        else if(count>=auto.TargetLaborers&&w.Characters.Count(c=>c.OrganizationId==owner)<auto.TargetMembers&&
            w.Characters.Count(c=>c.OrganizationId==owner)<OrganizationCapacity.MemberLimit(w,owner)&&CanRecruit(w.MemberRecruitmentRules!.Options.MemberCost,count))kind=ActionKind.RecruitOrganizationMember;
        if(kind is null)return null;
        var intent=new ActionIntent($"organization-recruit:{actor.Id}:{w.Clock.Tick}",actor.Id,profile.SettlementId,"recruit",1,0,DecisionSource.Npc,kind.Value,
            OrganizationId:owner,DecisionDetail:"依設定目標招攬，保留組織資產與雜役薪資預算");
        var s=w.Settlements.Single(s=>s.Id==profile.SettlementId);var anchor=w.HexMap!.Sites.Single(t=>t.Id==s.SiteId).Anchor;
        if(HexNavigation.Position(w.HexMap,actor)!=anchor)intent=new(intent.Id,actor.Id,anchor.ToString(),"travel",1,0,DecisionSource.Npc,ActionKind.Travel,DecisionDetail:"返回聚落招攬組織人力");
        return ActionValidator.Validate(w,intent) is null?intent:null;
    }

    private static ActionIntent? ChooseVillageRecruitment(WorldState world, CharacterState actor)
    {
        bool controlled = actor.Id == world.ControlledCharacterId;
        if (controlled && (!world.PlayerAutoSchedule || actor.DemoRole?.Id != "sect-leader" ||
                actor.AutonomousPriorities?.Any(priority => priority.Category == AutonomousActionCategory.Management && !priority.Enabled) == true) ||
            actor is not { OrganizationId: { } owner, Position: OrganizationPosition.Leader,
                Health: > 0, SeverelyInjured: false } ||
            world.DemoVillageRecruitment?.Rules is not { NpcPlanning: { } planning } rules ||
            world.HexMap is not { } map || !world.Organizations.Any(org => org.Id == owner && org.LeaderId == actor.Id) ||
            world.OrganizationPolicies.SingleOrDefault(policy => policy.OrganizationId == owner) is not { OpenApplications: true } policy)
            return null;

        int members = world.Characters.Count(person => person.OrganizationId == owner);
        if (members >= Math.Min(planning.TargetMembers, policy.MaximumMembers) ||
            Inventory.Balance(world, owner, "spirit-stone") - rules.MemberCost < planning.TreasuryReserve)
            return null;

        HexCoord position = HexNavigation.Position(map, actor);
        var source = controlled ? DecisionSource.Player : DecisionSource.Npc;
        var town = world.Settlements.FirstOrDefault(settlement =>
            map.Sites.Any(site => site.Id == settlement.SiteId && site.Anchor == position));
        if (town is null)
            return planning.VisitKnownSettlements ? ChooseRecruitmentTravel(world, actor, map, position, source) : null;
        var order = new ActionIntent($"village-npc-recruit:{actor.Id}:{world.Clock.Tick}", actor.Id, town.Id, "recruit", 1, 0,
            source, ActionKind.RecruitOrganizationMember,
            "在到訪的聚落依招募政策邀請成員，保留組織周轉金", OrganizationId: owner);
        return ActionValidator.Validate(world, order) is null ? order : null;
    }

    private static ActionIntent? ChooseRecruitmentTravel(WorldState world, CharacterState actor, HexMapState map, HexCoord position,
        DecisionSource source)
    {
        if (RegionGeometry.At(map, position) is not { } region) return null;
        if (world.ExplorationIntelligence is not null)
        {
            foreach (var fact in ExplorationIntelligence.Known(world, actor.Id, IntelligenceField.Geography)
                         .Where(fact => fact.Geography?.SiteKind is SiteKind.Village or SiteKind.Town or SiteKind.City &&
                             (fact.Cell == region.Town || position.DistanceTo(fact.Cell) <= 1))
                         .OrderBy(fact => position.DistanceTo(fact.Cell)).ThenBy(fact => fact.Id))
            {
                var settlement = world.Settlements.FirstOrDefault(town => town.SiteId == fact.Geography!.SiteId);
                if (settlement is null || DemoVillageRecruitment.KnowsExhaustedSlots(world, actor, settlement)) continue;
                if (ExplorationIntelligence.TravelToward(world, actor, source, fact.Cell,
                        "沿本人已掌握的路線前往聚落，抵達後查看招募名額。") is { } trip &&
                    ActionValidator.Validate(world, trip) is null)
                    return trip;
            }
            return null;
        }
        var known = HexTravelKnowledge.Observe(world, actor.Id);
        int burden = DemoTravelLoad.For(world, actor)?.Burden?.StepTicks ?? 0;
        var knownVillages = from settlement in world.Settlements
                            join site in map.Sites on settlement.SiteId equals site.Id
                            where known.Contains(site.Anchor) && RegionGeometry.At(map, site.Anchor)?.Id == region.Id &&
                                (site.Anchor == region.Town || position.DistanceTo(site.Anchor) <= 1) &&
                                !DemoVillageRecruitment.KnowsExhaustedSlots(world, actor, settlement)
                            select site;
        foreach (var site in knownVillages.OrderBy(site => position.DistanceTo(site.Anchor)).ThenBy(site => site.Id, StringComparer.Ordinal))
        {
            var waypoint = HexTravelKnowledge.Waypoint(map, position, site.Anchor, known, burden);
            if (waypoint is null) continue;
            var order = new ActionIntent($"village-npc-travel:{actor.Id}:{world.Clock.Tick}", actor.Id, waypoint.Value.ToString(),
                "travel", 1, 0, source, ActionKind.Travel, "前往已掌握路線的聚落招募，抵達後核對名額與預算");
            if (ActionValidator.Validate(world, order) is null) return order;
        }
        return null;
    }
}
