using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Tests.Sessions;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Agents;

// Req: AG-02, TR-07, TR-01, D-23 - HelloResponse porta lo stato autorevole della postazione e la sessione aperta
// con tariffa e minimo congelati (piano 035, par. 5.2-5.3; Q72).
public sealed class HelloStateTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    [Trait("Req", "AG-02")]
    [Trait("Req", "TR-07")]
    public async Task Hello_ReturnsServerStateAndOpenSession()
    {
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        const string mac = "AA-BB-CC-DD-EE-01";

        // Ready, senza sessione.
        var enrolled = await FakeAgent.EnrollAsync(factory, 1, mac);
        await SessionTestHelpers.BringStationToReadyAsync(factory, enrolled.StationId, ct);
        await CatalogSeed.AddGameAsync(factory, enrolled.StationId);
        await using var first = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        var readyHello = await first.HelloAsync(mac: mac);
        Assert.Equal(StationState.Ready, readyHello.ServerState);
        Assert.Null(readyHello.OpenSession);

        // InGame, con sessione aperta e tempo partito; la seconda connessione sostituisce la prima (Q23).
        var opened = await SessionTestHelpers.WithSessionsAsync(
            factory, s => s.OpenSessionAsync(enrolled.StationId, Actor.Operator(Guid.CreateVersion7(T0)), ct));
        Assert.True(opened.IsOk);
        var sessionId = opened.SessionId!.Value;

        time.Advance(TimeSpan.FromMinutes(5));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(sessionId, Guid.CreateVersion7(time.GetUtcNow()), time.GetUtcNow(), 1, SessionTestHelpers.Game(sessionId), ct))).IsOk);
        time.Advance(TimeSpan.FromMinutes(40));

        await using (var second = await FakeAgent.ConnectAsync(factory, enrolled.Token))
        {
            var hello = await second.HelloAsync(mac: mac, localState: StationState.InGame, lastAckedSequence: 0);
            Assert.Equal(StationState.InGame, hello.ServerState);

            var session = Assert.IsType<SessionView>(hello.OpenSession);
            Assert.Equal(sessionId, session.SessionId);
            Assert.Equal(SessionStatusView.Open, session.Status);
            Assert.Equal(T0.AddMinutes(5), session.TimeStartedAt);
            Assert.False(session.IsPaused);
            Assert.Equal(2400L, session.EffectiveSeconds);
            Assert.Equal(200L, session.AmountCents);
            Assert.Equal(300L, session.RateCentsPerHourSnapshot);
            Assert.Equal(30, session.MinimumMinutesSnapshot);
            Assert.Equal(time.GetUtcNow(), session.ServerTime);
        }
    }
}
