using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private static readonly TimeSpan GameStepInterval = TimeSpan.FromMilliseconds(250);
    private SimulationEngine? gameTimeSession;
    private Task<WorldState>? gameStep;
    private double queuedGameTime;

    private void ProcessGameTime(double delta)
    {
        if (!ReferenceEquals(gameTimeSession, engine))
        {
            queuedGameTime = 0;
            if (gameStep is { IsCompleted: false }) return;
            FinishGameStep();
            gameTimeSession = engine;
        }

        if (!paused) queuedGameTime += delta * speed;
        if (gameStep is { IsCompleted: false }) return;
        var observed = FinishGameStep();
        if (refreshElapsed >= 0.2)
        {
            refreshElapsed = 0;
            Render(visiblePanelsOnly: true, observed: observed);
        }
        if (engine.RequiresControlSelection || engine.WaitsForPlayerAction)
        {
            paused = true;
            return;
        }
        if (paused || queuedGameTime < GameStepInterval.TotalSeconds) return;

        queuedGameTime -= GameStepInterval.TotalSeconds;
        var session = engine;
        var activePump = pump;
        gameStep = Task.Run(() =>
        {
            activePump.Advance(GameStepInterval, maxSteps: 1);
            return session.Snapshot();
        });
    }

    private WorldState? FinishGameStep(bool wait = false)
    {
        if (gameStep is not { } step || !wait && !step.IsCompleted) return null;
        gameStep = null;
        bool current = ReferenceEquals(gameTimeSession, engine);
        try
        {
            var observed = step.GetAwaiter().GetResult();
            if (!current) return null;
            QueueGameCombatStrategy(observed);
            ObserveCharacter(observed);
            PauseOnEventStop();
            return observed;
        }
        catch (Exception error)
        {
            if (!current) return null;
            paused = true;
            notice.Text = "世界推進已暫停：" + error.Message;
            GD.PushError(error.ToString());
            return null;
        }
    }
}
