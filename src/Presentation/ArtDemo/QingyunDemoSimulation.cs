using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class QingyunDemoSimulation : Node
{
    private SimulationEngine engine = null!;

    public override void _Ready() => engine = new SimulationEngine(LifeEventScenario.Create());

    public bool IsAutomatic() => engine.Snapshot().PlayerAutoSchedule;

    public void SetAutomatic(bool enabled) => engine.SetPlayerAutonomy(enabled);

    public void AdvanceAutomatic()
    {
        if (engine.RequiresControlSelection)
        {
            engine.SetPlayerAutonomy(false);
            return;
        }
        var world = engine.Snapshot();
        if (!world.PlayerAutoSchedule) return;
        var actor = world.Characters.Single(candidate => candidate.Id == world.ControlledCharacterId);
        var map = world.HexMap!;
        string home = map.Regional!.Regions[0].Id;
        if (actor.RegionId != home && !map.Journeys.Any(journey => journey.ActorId == actor.Id))
        {
            // Full player planning is local to the home region in this scenario.
            var travel = new ActionIntent("demo-auto-return:" + world.NextSequence, actor.Id,
                RegionGeometry.PlaceId(map, home, "town"), "travel", 1, 0, DecisionSource.Player, ActionKind.Travel);
            if (ActionValidator.Validate(world, travel) is null) engine.Submit(travel);
        }
        engine.Step(true);
    }

    public long WorldSeconds() => engine.WorldTimeSeconds ?? 0;

    public bool PlayerInHomeRegion()
    {
        var world = engine.Snapshot();
        string home = world.HexMap!.Regional!.Regions[0].Id;
        return world.Characters.Any(actor => actor.Id == world.ControlledCharacterId && actor.RegionId == home);
    }

    public long Balance(string item)
    {
        var world = engine.Snapshot();
        return Inventory.Balance(world, world.ControlledCharacterId, item);
    }

    public long PlayerActions()
    {
        var world = engine.Snapshot();
        return world.Time!.ActionRuntime!.Actions.Values.Count(action => action.ActorId == world.ControlledCharacterId);
    }

    public string InventoryText()
    {
        var world = engine.Snapshot();
        return string.Join("\n", world.Items
            .Select(item => (item.Name, Quantity: Inventory.Balance(world, world.ControlledCharacterId, item.Id)))
            .Where(item => item.Quantity > 0)
            .Select(item => $"{item.Name} × {item.Quantity}"));
    }

    public string ActivityText()
    {
        var world = engine.Snapshot();
        var player = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
        string location = player.DemoLocationId switch
        {
            "grove" => "採藥地",
            "town" => "市集",
            "sect" => "青雲宗",
            _ => player.DemoLocationId
        };
        var time = world.Time!;
        int ap = time.Budgets.FirstOrDefault(budget => budget.ActorId == player.Id)?.Remaining ?? time.Rules.DailyActionPoints;
        var current = time.ActionRuntime!.Actions.Values
            .Where(action => action.ActorId == player.Id && action.Phase == ActionPhase.Running)
            .MaxBy(action => action.StartedAt);
        string activity = current?.Kind switch
        {
            ActionKind.Travel => "旅行中",
            ActionKind.Rest => "休息中",
            ActionKind.TrainMortalAttribute or ActionKind.MeditateQi => "修練中",
            ActionKind.Gather => "採藥中",
            { } kind => kind.ToString(),
            _ when world.PlayerAutoSchedule && player.RegionId != world.HexMap!.Regional!.Regions[0].Id => "等待可返回本區",
            _ when world.PlayerAutoSchedule => "等待下一次自主決策",
            _ => "手動操作"
        };
        return $"世界時間 {time.DiscreteEvents!.WorldTime} 秒｜{location}｜AP {ap}｜{activity}";
    }

    public string RunOuting(string action)
    {
        if (action is not ("gather" or "buy")) return "未知的外出行動。";
        bool automatic = IsAutomatic();
        if (automatic) SetAutomatic(false);
        try
        {
            var world = engine.Snapshot();
            string actorId = world.ControlledCharacterId;
            var actor = world.Characters.Single(c => c.Id == actorId);
            bool gather = action == "gather";
            string location = gather ? "grove" : "town";
            var map = world.HexMap!;
            // The home herb garden is reserved for sect work. Use an open regional resource site.
            string region = map.Regional!.Regions[gather ? 1 : 0].Id;
            string resource = gather ? "herb" : world.RecoveryResourceId;
            if (actor.DemoLocationId != location || actor.RegionId != region)
            {
                var travel = engine.ExecutePlayerActivity(new("demo-travel:" + world.NextSequence, actorId,
                    RegionGeometry.PlaceId(map, region, location), "travel", 1, 0, DecisionSource.Player, ActionKind.Travel));
                if (!travel.Accepted) return $"外出失敗｜{travel.Reason}";
                world = engine.Snapshot();
                actor = world.Characters.Single(c => c.Id == actorId);
                if (actor.DemoLocationId != location || actor.RegionId != region)
                    return "旅行已開始，抵達後可執行外出行動。";
            }

            long before = Inventory.Balance(world, actorId, resource);
            var result = engine.ExecutePlayerActivity(new("demo-outing:" + world.NextSequence, actorId,
                gather ? location : "market", resource, 1, 0, DecisionSource.Player,
                gather ? ActionKind.Gather : ActionKind.Buy));
            if (!result.Accepted) return $"行動未執行｜{result.Reason}";
            var after = engine.Snapshot();
            long gained = Inventory.Balance(after, actorId, resource) - before;
            string itemName = after.Items.Single(item => item.Id == resource).Name;
            return gained > 0 ? $"已取得 {itemName} × {gained}" : "行動已提交，請查看世界時間與背包。";
        }
        catch (InvalidOperationException error)
        {
            return $"外出失敗｜{error.Message}";
        }
        finally
        {
            if (automatic && !engine.RequiresControlSelection) SetAutomatic(true);
        }
    }
}
