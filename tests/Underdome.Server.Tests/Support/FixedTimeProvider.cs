namespace Underdome.Server.Tests.Support;

/// <summary>Orologio fermo per i test (nessun pacchetto in piu').</summary>
public sealed class FixedTimeProvider : TimeProvider
{
    private readonly DateTimeOffset _now;

    public FixedTimeProvider(DateTimeOffset now)
    {
        _now = now;
    }

    public override DateTimeOffset GetUtcNow() => _now;
}
