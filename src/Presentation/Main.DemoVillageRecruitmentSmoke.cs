using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private void VerifyDemoVillageRecruitment()
    {
        try
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "sect-leader");
            var world = PlayableDemoScenario.Create("聚落招募視窗驗收", 73419, role);
            var map = world.HexMap!;
            var town = world.Settlements.First(settlement => map.Sites.Any(site =>
                site.Id == settlement.SiteId && site.Anchor == map.Regional!.Regions[0].Town));
            var location = map.Sites.Single(site => site.Id == town.SiteId);
            int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var leader = world.Characters[index];
            string owner = leader.OrganizationId!;
            world.Ledger.Add(new(world.NextSequence++, 0, "recruitment-ui-funds", "$genesis", owner, "spirit-stone", 60, "Genesis"));
            world.DemoVillageRecruitment = new()
            {
                Rules = world.DemoVillageRecruitment!.Rules with { BaseConsentPercent = 99, MaximumSlots = 1 }
            };
            var simulation = new SimulationEngine(world);
            var panel = new OrganizationLaborPanel { ReadWorld = () => simulation.Snapshot(), PlayerKnowledgeOnly = true };
            AddChild(panel);
            panel.Requested += request =>
            {
                if (!simulation.ExecutePlayerActivity(request).Accepted)
                    throw new InvalidOperationException("The normal member invitation could not execute");
            };
            panel.Refresh(world);
            var invite = panel.FindChildren("*", "Button", true, false).OfType<Button>()
                .Single(button => button.Text == "邀請當地成員");
            if (!invite.Disabled || panel.DetailsText.Contains("0/1") || panel.DetailsText.Contains("候選年齡") ||
                panel.DetailsText.Contains("本組織可用名額"))
                throw new InvalidOperationException("The recruitment panel exposed a distant settlement's quota");

            world.Characters[index] = leader with { HexPosition = location.Anchor, DemoLocationId = RegionGeometry.LocalPlace(map, location.Anchor) };
            int building = town.Buildings.FindIndex(item => item.EmployeeCount > 1);
            town.Buildings[building] = town.Buildings[building] with { EmployeeCount = town.Buildings[building].EmployeeCount - 2 };
            simulation = new SimulationEngine(world);
            panel.Refresh(world);
            panel.ChooseOrganization(owner);
            if (invite.Disabled || !panel.DetailsText.Contains("0/1") || !panel.DetailsText.Contains("候選年齡") ||
                !panel.DetailsText.Contains("本組織可用名額 1"))
                throw new InvalidOperationException("A present leader could not invite a qualified resident");
            var hire = (Button)panel.FindChild("OrganizationLaborRecruitOrganizationLabor", true, false);
            var assign = (Button)panel.FindChild("OrganizationLaborSetOrganizationLabor", true, false);
            if (!hire.Visible || !hire.Disabled || !assign.IsVisibleInTree() || !assign.Disabled ||
                !panel.DetailsText.Contains("每人每日工資", StringComparison.Ordinal))
                throw new InvalidOperationException("The normal player interface hid labor controls or ignored a missing workplace.");
            GD.Print("DEMO_VILLAGE_LABOR_CONTROLS_PASS");
            invite.EmitSignal(Button.SignalName.Pressed);
            var after = simulation.Snapshot();
            panel.Refresh(after);
            if (after.DemoVillageRecruitment!.Attempts.Single() is not { Accepted: true } ||
                after.Settlements.Single(item => item.Id == town.Id).Population != town.Population - 1 ||
                !invite.Disabled || panel.DetailsText.Contains("候選年齡") ||
                !panel.DetailsText.Contains("1/1") || !panel.DetailsText.Contains("已接受") ||
                !panel.DetailsText.Contains("本組織可用名額 0"))
                throw new InvalidOperationException("Recruitment did not update the actual population, quota and consent feedback");

            GD.Print("DEMO_VILLAGE_RECRUITMENT_PASS local_quota=true consent_feedback=true resident_transfer=true");
            GD.Print("DEMO_VILLAGE_ASSESSMENT_PASS nearby_only=true age_estimate=true filled_slot_hidden=true");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
