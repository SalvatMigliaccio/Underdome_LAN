using Underdome.Server.Catalog.Remote;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Catalog.Remote;

// Req: NF-06, PN-14, D-35 - piano 050, criterio 1: al massimo una voce del 429 per operatore per finestra.
public sealed class RemoteFetchRateLimitAuditTests
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    [Fact]
    [Trait("Req", "NF-06")]
    [Trait("Req", "PN-14")]
    public void TryReserve_FirstPerOperatorPerWindow_ThenAgainAfterWindow()
    {
        var time = new ManualTimeProvider(TestData.T0);
        var audit = new RemoteFetchRateLimitAudit();
        var op1 = Guid.Parse("0193a000-0000-7000-8000-000000000001");
        var op2 = Guid.Parse("0193a000-0000-7000-8000-000000000002");

        Assert.True(audit.TryReserve(op1, time.GetUtcNow(), Window));

        time.SetUtcNow(TestData.T0.AddSeconds(1));
        Assert.False(audit.TryReserve(op1, time.GetUtcNow(), Window));
        // Un operatore diverso ha la sua finestra.
        Assert.True(audit.TryReserve(op2, time.GetUtcNow(), Window));

        time.SetUtcNow(TestData.T0.AddSeconds(59));
        Assert.False(audit.TryReserve(op1, time.GetUtcNow(), Window));

        time.SetUtcNow(TestData.T0.AddSeconds(61));
        Assert.True(audit.TryReserve(op1, time.GetUtcNow(), Window));
        // La nuova finestra parte dal rifiuto registrato a 61 s.
        time.SetUtcNow(TestData.T0.AddSeconds(91));
        Assert.False(audit.TryReserve(op1, time.GetUtcNow(), Window));
    }

    [Fact]
    [Trait("Req", "NF-06")]
    public async Task TryReserve_ConcurrentSameOperator_ReservesExactlyOnce()
    {
        var audit = new RemoteFetchRateLimitAudit();
        var op = Guid.Parse("0193a000-0000-7000-8000-000000000003");
        var now = TestData.T0;

        var results = await Task.WhenAll(Enumerable.Range(0, 64)
            .Select(_ => Task.Run(() => audit.TryReserve(op, now, Window), TestContext.Current.CancellationToken)));

        Assert.Equal(1, results.Count(r => r));
    }
}
