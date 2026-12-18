namespace Cultivation.Domain;

public enum AutonomousActionCategory
{
    Survival, Treatment, Rest, Mindset, Cultivation, Learning, Work,
    Gathering, Crafting, Trade, Combat, Exploration, Social, Management
}

public static class AutonomousActionCategories
{
    public static AutonomousActionCategory For(ActionKind action) => action switch
    {
        ActionKind.EatFood => AutonomousActionCategory.Survival,
        ActionKind.Heal or ActionKind.CombatHeal or ActionKind.MedicalTreatment or
            ActionKind.TreatSevereInjury or ActionKind.UseMedicine or ActionKind.UseCombatMedicine or
            ActionKind.RequestLifeService => AutonomousActionCategory.Treatment,
        ActionKind.Rest or ActionKind.Wait or ActionKind.WaitParty => AutonomousActionCategory.Rest,
        ActionKind.Cultivate or ActionKind.MeditateQi or ActionKind.TrainMortalAttribute or
            ActionKind.Breakthrough or ActionKind.FirstRealmBreakthrough => AutonomousActionCategory.Cultivation,
        ActionKind.LearnMethod or ActionKind.StudyWithMentor => AutonomousActionCategory.Learning,
        ActionKind.AcceptMission or ActionKind.DeliverMission or ActionKind.AcceptSectWork or
            ActionKind.ConstructBuilding or ActionKind.CancelBuilding or ActionKind.BuildSettlement or ActionKind.PlantDemoCrop or ActionKind.OpenPrivateClinic =>
            AutonomousActionCategory.Work,
        ActionKind.Gather or ActionKind.SectGather or ActionKind.HuntSmallGame or ActionKind.GatherWildFood or ActionKind.HarvestDemoCrop =>
            AutonomousActionCategory.Gathering,
        ActionKind.Brew or ActionKind.SectBrew or ActionKind.CraftLifeItem or ActionKind.RepairEquipment =>
            AutonomousActionCategory.Crafting,
        ActionKind.Transfer or ActionKind.Buy or ActionKind.Sell or ActionKind.BuyContribution or
            ActionKind.RedeemContribution or ActionKind.SettlementBuy or ActionKind.SettlementSell or
            ActionKind.ExternalMarketBuy or ActionKind.ExternalMarketSell or ActionKind.PlaceMarketBuy or
            ActionKind.PlaceMarketSell or ActionKind.CancelMarketOrder or ActionKind.SettlementBarter or ActionKind.StoreAtHome or ActionKind.TakeFromHome or
            ActionKind.StoreInPouch or ActionKind.TakeFromPouch or ActionKind.ReportIntelligence or ActionKind.AcquireIntelligence =>
            AutonomousActionCategory.Trade,
        ActionKind.EquipWeapon or ActionKind.UnequipWeapon or ActionKind.EquipCraftedItem or
            ActionKind.UnequipCraftedItem or ActionKind.Engage or ActionKind.Retreat or ActionKind.PowerStrike or
            ActionKind.AcceptHunt or ActionKind.BoardTurn or ActionKind.SetBoardAutoCombat or
            ActionKind.SetBoardAutoRetreat => AutonomousActionCategory.Combat,
        ActionKind.Travel or ActionKind.ExploreDungeon or ActionKind.SurveyIntelligence or ActionKind.AcceptExplorationCommission =>
            AutonomousActionCategory.Exploration,
        ActionKind.InviteCooperation or ActionKind.InviteApprentice or ActionKind.InviteRecruit or ActionKind.InviteNonAggression or
            ActionKind.AcceptSocialOffer or ActionKind.DeclineSocialOffer or ActionKind.AssistPartner or
            ActionKind.ApplyToOrganization or ActionKind.LeaveOrganization or ActionKind.InviteParty or
            ActionKind.AcceptParty or ActionKind.DeclineParty or ActionKind.LeaveParty => AutonomousActionCategory.Social,
        ActionKind.PublishMission or ActionKind.CancelMission or ActionKind.SetOrganizationPolicy or
            ActionKind.PromoteMember or ActionKind.DemoteMember or ActionKind.ExpelMember or ActionKind.RewardMember or
            ActionKind.InviteSuccessor or ActionKind.SetSectStockReservation or ActionKind.SetSettlementEmployees or
            ActionKind.SupportSettlement or ActionKind.UpgradeSettlement or ActionKind.CreateOrganizationSite or
            ActionKind.UpgradeOrganizationSite or ActionKind.UpgradeSettlementBuilding or ActionKind.InvestSettlementPopulation or
            ActionKind.RecruitOrganizationLabor or ActionKind.RecruitOrganizationMember or ActionKind.SetOrganizationLabor or ActionKind.ChangeAttachedResidence =>
            AutonomousActionCategory.Management,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unmapped autonomous action")
    };
}
