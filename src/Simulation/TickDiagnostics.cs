using Cultivation.Domain;

namespace Cultivation.Simulation;

public sealed record TickDiagnostics(long Tick, double TotalMilliseconds, double CloneMilliseconds,
    double AiMilliseconds, double ValidationMilliseconds, int Decisions, int PendingEvents, int Trades,
    int NpcCount, long AllocatedBytes, long ManagedMemoryBytes)
{
    public IReadOnlyList<EventCallbackTiming>? EventCallbacks { get; init; }
    public int DecisionPathSearchCount { get; init; }
    public double DecisionPathSearchMilliseconds { get; init; }
}

public sealed record EventCallbackTiming(SimulationEventKind Kind, int Count, double Milliseconds);
