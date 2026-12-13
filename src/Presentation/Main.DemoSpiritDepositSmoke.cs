using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private void VerifyDemoSpiritDeposit()
    {
        try
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("靈石礦視窗驗收", 73419, role);
            var map = world.HexMap!;
            var deposit = map.DemoSpiritDeposits!.Deposits[0];
            int index = world.Characters.FindIndex(person => person.Id == world.ControlledCharacterId);
            var player = world.Characters[index];
            string spiritStone = MarketOrders.SpiritStoneResource(world)!;
            var simulation = new SimulationEngine(world);
            var panel = new HexMapPanel { ReadWorld = () => simulation.Snapshot() };
            AddChild(panel);
            panel.Requested += intent => simulation.Submit(intent);
            panel.Select(deposit.Cell);
            panel.Refresh(world);
            var button = (Button)panel.FindChild("MineSpiritDeposit", true, false);
            if (button.Visible) throw new InvalidOperationException("Unvisited spirit deposit exposed a mining action");

            world.Characters[index] = player with
            {
                HexPosition = deposit.Cell,
                RegionId = RegionGeometry.At(map, deposit.Cell)!.Id,
                DemoLocationId = RegionGeometry.LocalPlace(map, deposit.Cell)
            };
            simulation = new SimulationEngine(world);
            panel.Select(deposit.Cell);
            panel.Refresh(world);
            if (!button.Visible || button.Disabled) throw new InvalidOperationException("Local spirit deposit was not actionable");
            button.EmitSignal(Button.SignalName.Pressed);
            simulation.AdvanceTo(0);
            var pending = simulation.Snapshot();
            var task = pending.Scheduled.Single(item => item.Intent.TargetId == deposit.Id);
            simulation.AdvanceTo(task.DueAtSeconds ?? task.DueTick * DiscreteTime.SecondsPerStep(pending));
            var completed = simulation.Snapshot();
            if (Inventory.Balance(completed, deposit.Id, spiritStone) != deposit.InitialStock - 1 ||
                Inventory.Balance(completed, player.Id, spiritStone) != Inventory.Balance(world, player.Id, spiritStone) + 1)
                throw new InvalidOperationException("The map did not settle one real unit of the finite deposit");
            GD.Print("DEMO_SPIRIT_DEPOSIT_PASS remote_hidden=true owned_stock=true finite_withdrawal=true");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
