using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private void VerifySettlementMaintenance()
    {
        try
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var operations = PlayableDemoScenario.Create("聚落維護驗收", 73419, role);
            var digest = WorldCodec.Digest(operations);
            var maintenance = operations.SettlementDailyEconomy!.Maintenance!;
            var panel = new SettlementPanel { ReadWorld = () => operations };
            AddChild(panel);
            panel.Refresh(operations);
            if (!panel.QueryText.Contains("耐久", StringComparison.Ordinal))
                throw new InvalidOperationException("The normal settlement view omitted productive building condition");

            var display = WorldCodec.Clone(operations);
            var buildings = display.Settlements[0].Buildings;
            int production = buildings.FindIndex(building => display.SettlementRules!.Outputs.ContainsKey(building.Kind));
            buildings[production] = buildings[production] with { Condition = maintenance.MinimumCondition - 1 };
            panel.Refresh(display);
            if (!panel.QueryText.Contains("停工待維護", StringComparison.Ordinal) || WorldCodec.Digest(operations) != digest)
                throw new InvalidOperationException("The condition preview hid a stoppage or changed the real settlement");
            GD.Print("SETTLEMENT_MAINTENANCE_UI_PASS condition_visible=true stopped_visible=true readonly=true");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
