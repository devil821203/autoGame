using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class SettlementConstruction
{
    internal static string? Validate(WorldState w, SettlementState s, ActionIntent i)
    {
        if (w.SettlementConstructionRules is null) return "Settlement construction not enabled in this save";
        if (!Enum.TryParse<SettlementBuildingKind>(i.ResourceId, out var kind) ||
            w.SettlementConstructionRules.SingleOrDefault(r => r.Kind == kind) is not { } cost ||
            i.Quantity != 1 || i.SettlementBuildPosition is not { } coord)
            return "Invalid settlement building kind, quantity or position";
        bool publicClinic = kind == SettlementBuildingKind.Clinic && i.OrganizationId == s.OrganizationId &&
            w.HexMap?.DemoClinic?.EnableSettlementClinics == true;
        if (publicClinic)
        {
            var actor = w.Characters.Single(person => person.Id == i.ActorId);
            bool authorized = SettlementInfluenceShare.Read(s).Any(share =>
                share.MeetsPolicyThreshold && share.OrganizationId == actor.OrganizationId) &&
                w.Organizations.Any(owner => owner.Id == actor.OrganizationId && owner.LeaderId == actor.Id);
            if (!authorized || s.Buildings.Any(building => building.Kind == SettlementBuildingKind.Clinic))
                return "須具有聚落政策權且尚無公共醫館。";
            if (w.HexMap!.Sites.Single(site => site.Id == s.SiteId).Anchor != coord)
                return "公共醫館須設於聚落中心。";
        }
        else if (i.OrganizationId is null || i.OrganizationId == s.OrganizationId || kind == SettlementBuildingKind.Clinic ||
            !w.Organizations.Any(o => o.Id == i.OrganizationId && o.LeaderId == i.ActorId) ||
            w.OrganizationSiteRules is null&&!w.Organizations.Any(o => o.Id == s.OrganizationId && o.LeaderId == i.ActorId))
            return "Sponsor and settlement management permission required";
        if(!publicClinic && w.OrganizationSiteRules is { } siteRules)
        {
            var site=w.OrganizationSites.SingleOrDefault(site=>site.OrganizationId==i.OrganizationId&&site.SettlementId==s.Id);
            if(site is null)return "Organization site required before settlement construction";
            if(OrganizationSiteCapacity.Used(w,site)>=OrganizationSiteCapacity.Limit(siteRules,site))return "Organization site building capacity reached";
        }
        var tile = w.HexMap!.Tiles.SingleOrDefault(t => t.Coord == coord);
        bool hasLandPermission = tile?.LocalOrganizationId == s.OrganizationId ||
            tile?.LocalOrganizationId is null && w.OrganizationLaborRules?.RecruitFromDemographics == true;
        if (tile is null || !s.Territory.Contains(coord) || !publicClinic && !hasLandPermission ||
            !SettlementPlacement.Allows(w.SettlementBuildingRules!.Single(r => r.Kind == kind), tile) ||
            w.HexMap.Buildings.Any(b => b.Coord == coord && b.Status is BuildingStatus.Complete or BuildingStatus.Constructing))
            return "Invalid building terrain or unavailable settlement land";
        long Available(string item) => publicClinic ? SettlementDailyEconomy.Available(w, s, s.OrganizationId, item) :
            Inventory.Balance(w, i.OrganizationId!, item);
        if (Available("spirit-stone") < cost.Stones || Available("wood") < cost.Wood) return "Insufficient sponsor construction assets";
        var runtime = w.SettlementRules!;
        if (!publicClinic && s.Influence.GetValueOrDefault(i.OrganizationId!) > long.MaxValue-runtime.BuildingInfluence ||
            kind == SettlementBuildingKind.Housing && s.PopulationCapacity > int.MaxValue-runtime.HousingCapacity)
            return "Building influence or capacity overflow";
        return null;
    }

    internal static void Execute(WorldState w, SettlementState s, ActionIntent i)
    {
        var kind=Enum.Parse<SettlementBuildingKind>(i.ResourceId);
        Build(w, s, kind, i.SettlementBuildPosition!.Value, i.OrganizationId!, i.Id);
    }

    internal static void BuildPublicHousing(WorldState world, SettlementState settlement, HexCoord anchor, string actionId) =>
        Build(world, settlement, SettlementBuildingKind.Housing, anchor, settlement.OrganizationId, actionId);

    private static void Build(WorldState w, SettlementState s, SettlementBuildingKind kind, HexCoord position,
        string sponsor, string actionId)
    {
        var cost=w.SettlementConstructionRules!.Single(r=>r.Kind==kind);
        foreach(var (item,amount) in new[] { ("spirit-stone",cost.Stones),("wood",cost.Wood) })
            w.Ledger.Add(new(w.NextSequence++,w.Clock.Tick,actionId,sponsor,"consumed",item,amount,"SettlementConstruction"));
        string buildingId="settlement-building:"+actionId;
        bool staffed=w.SettlementBuildingRules!.Single(r=>r.Kind==kind).RequiresEmployees;
        bool recordsOwner = w.SettlementOperationRules is not null ||
            sponsor != s.OrganizationId && w.OrganizationLaborRules?.RecruitFromDemographics == true &&
            (kind == SettlementBuildingKind.Dormitory || w.SettlementTaxRules is not null);
        s.Buildings.Add(new(buildingId,kind,position,0,staffed ? w.SettlementRules!.EmployeeLimit : 0)
            { PaidThroughTick=w.Clock.Tick,OwnerOrganizationId=recordsOwner?sponsor:null,
                Level=w.SettlementOperationRules?.InitialBuildingLevel,
                OreRemaining = kind == SettlementBuildingKind.Mine ? w.SettlementDailyEconomy?.Mines?.OrePerDeposit : null });
        if(kind==SettlementBuildingKind.Housing) s.PopulationCapacity=checked(s.PopulationCapacity+w.SettlementRules!.HousingCapacity);
        long points = sponsor == s.OrganizationId ? 0 : w.SettlementRules!.BuildingInfluence;
        w.SettlementConstruction.Add(new(actionId,s.Id,buildingId,sponsor,w.Clock.Tick,kind,position,cost.Stones,cost.Wood,points));
        if (sponsor != s.OrganizationId)
        {
            s.Influence[sponsor]=checked(s.Influence.GetValueOrDefault(sponsor)+points);
            w.SettlementInfluence.Add(new(actionId,s.Id,sponsor,"building:"+buildingId,1,points));
        }
        EventDecisions.OrganizationChanged(w,sponsor);
        if(kind==SettlementBuildingKind.Housing)EventDecisions.SettlementPlanningChanged(w,s);
    }
}

public static class SettlementConstructionIntegrity
{
    public static void ValidateRules(List<SettlementConstructionRule> rules, bool enableClinic = false)
    {
        var allowed=new[] { SettlementBuildingKind.Housing,SettlementBuildingKind.Farm,SettlementBuildingKind.Forestry,
            SettlementBuildingKind.Mine,SettlementBuildingKind.Shop,SettlementBuildingKind.Dormitory,SettlementBuildingKind.SeniorDormitory };
        int baseCount = rules.Count - (enableClinic ? 1 : 0);
        if(baseCount is not (5 or 7)||!allowed.Take(5).All(k=>rules.Any(r=>r.Kind==k)) || rules.Select(r=>r.Kind).Distinct().Count()!=rules.Count ||
            rules.Any(rule => rule.Kind == SettlementBuildingKind.Clinic) != enableClinic ||
            rules.Any(r=>!allowed.Contains(r.Kind) && r.Kind != SettlementBuildingKind.Clinic || r.Stones<=0||r.Wood<=0))
            throw new InvalidDataException("config/settlements/construction.json: Kind must cover five enabled types, Stones/Wood must be positive");
    }
    public static void Validate(WorldState w)
    {
        if(w.SettlementConstructionRules is not { } rules)
        {
            if(w.SettlementConstruction.Count>0) throw new InvalidDataException("Construction receipts without rules");
            return;
        }
        bool settlementClinics = w.HexMap?.DemoClinic?.EnableSettlementClinics == true;
        ValidateRules(rules, settlementClinics);
        if(w.SettlementRules is null || w.SettlementConstruction.Select(r=>r.Id).Distinct().Count()!=w.SettlementConstruction.Count ||
            w.SettlementConstruction.Select(r=>r.BuildingId).Distinct().Count()!=w.SettlementConstruction.Count)
            throw new InvalidDataException("Invalid settlement construction state");
        foreach(var r in w.SettlementConstruction)
        {
            var s=w.Settlements.SingleOrDefault(s=>s.Id==r.SettlementId);
            var b=s?.Buildings.SingleOrDefault(b=>b.Id==r.BuildingId);
            var cost=rules.SingleOrDefault(c=>c.Kind==r.Kind);
            bool publicHousing = w.SettlementRules.RankProgression is not null && s is not null && s.OrganizationId == r.SponsorId &&
                r.Kind == SettlementBuildingKind.Housing && r.Id == SettlementRankProgression.HousingActionId(s.Id) &&
                w.HexMap!.Sites.Single(site => site.Id == s.SiteId).Anchor == r.Position;
            bool publicClinic = settlementClinics && r.Kind == SettlementBuildingKind.Clinic && s is not null && s.OrganizationId == r.SponsorId &&
                w.HexMap!.Sites.Single(site => site.Id == s.SiteId).Anchor == r.Position;
            bool publicWork = publicHousing || publicClinic;
            if(s is null||b is null||cost is null||b.Kind!=r.Kind||b.Position!=r.Position||r.Tick<=0||r.Tick>w.Clock.Tick||
                (w.SettlementOperationRules is not null ||
                    r.SponsorId != s.OrganizationId && w.OrganizationLaborRules?.RecruitFromDemographics == true &&
                    (r.Kind == SettlementBuildingKind.Dormitory || w.SettlementTaxRules is not null)) &&
                    b.OwnerOrganizationId!=r.SponsorId||
                r.Stones!=cost.Stones||r.Wood!=cost.Wood||r.Points!=(publicWork?0:w.SettlementRules.BuildingInfluence)||
                !publicWork&&r.SponsorId==s.OrganizationId||!w.Organizations.Any(o=>o.Id==r.SponsorId)||
                w.Ledger.Count(e=>e.ActionId==r.Id&&e.Tick==r.Tick&&e.From==r.SponsorId&&e.To=="consumed"&&
                    e.ResourceId=="spirit-stone"&&e.Quantity==r.Stones&&e.Reason=="SettlementConstruction")!=1||
                w.Ledger.Count(e=>e.ActionId==r.Id&&e.Tick==r.Tick&&e.From==r.SponsorId&&e.To=="consumed"&&
                    e.ResourceId=="wood"&&e.Quantity==r.Wood&&e.Reason=="SettlementConstruction")!=1||
                w.SettlementInfluence.Count(d=>d.Id==r.Id&&d.SettlementId==s.Id&&d.OrganizationId==r.SponsorId&&
                    d.ResourceId=="building:"+b.Id&&d.Quantity==1&&d.Points==r.Points)!=(publicWork?0:1))
                throw new InvalidDataException("Invalid settlement construction source/ownership/influence");
        }
    }
}
