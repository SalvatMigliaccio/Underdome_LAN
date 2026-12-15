namespace Underdome.Agent.Lifecycle;

/// <summary>Ora dell'agente corretta con lo scarto del server (piano 037, par. 5.3; docs/04 par. 3 "Orologi"). Tutti gli
/// eventi usano <see cref="UtcNow"/> per <c>OccurredAt</c>.</summary>
// Req: TR-04
internal interface IAgentClock
{
    DateTimeOffset UtcNow { get; }

    /// <summary>Scarto <c>ora del server - ora locale</c>.</summary>
    TimeSpan Offset { get; }

    void SetOffset(TimeSpan offset);
}

/// <inheritdoc cref="IAgentClock"/>
internal sealed class AgentClock : IAgentClock
{
    private readonly TimeProvider _time;
    private long _offsetTicks;

    public AgentClock(TimeProvider time)
    {
        _time = time;
    }

    public DateTimeOffset UtcNow => _time.GetUtcNow().AddTicks(Interlocked.Read(ref _offsetTicks));

    public TimeSpan Offset => TimeSpan.FromTicks(Interlocked.Read(ref _offsetTicks));

    public void SetOffset(TimeSpan offset) => Interlocked.Exchange(ref _offsetTicks, offset.Ticks);
}
