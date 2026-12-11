using Microsoft.EntityFrameworkCore;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Sessions;

// Req: TR-01, TR-02, TR-03, TR-04, TR-05, D-06, D-23 - tutti i casi obbligatori della skill billing-rules
// eseguiti attraverso il servizio completo (apertura, eventi, chiusura, GetBillAsync) (piano 012, par. 7).
public sealed class SessionBillingCasesTests
{
    public static TheoryData<string, int, int, long, bool> MandatoryDurationCases() => new()
    {
        // Descrizione, Numero postazione (1=300 c/h, 11=400 c/h), Minuti di gioco, Importo atteso (c), Minimo applicato
        { "Sotto il minimo (3,00 EUR/h, 20 min)", 1, 20, 150L, true },
        { "Sotto il minimo, simulatore (4,00 EUR/h, 20 min)", 11, 20, 200L, true },
        { "Esattamente il minimo (3,00 EUR/h, 30 min)", 1, 30, 150L, false },
        { "Normale (3,00 EUR/h, 1 h 40 min)", 1, 100, 500L, false },
        { "Simulatore con decimali (4,00 EUR/h, 1 h 40 min)", 11, 100, 667L, false },
        { "Simulatore (4,00 EUR/h, 50 min)", 11, 50, 333L, false },
        { "Normale (3,00 EUR/h, 1 h 12 min)", 1, 72, 360L, false },
        { "Normale (3,00 EUR/h, 2 h 05 min)", 1, 125, 625L, false },
    };

    [Theory]
    [MemberData(nameof(MandatoryDurationCases))]
    [Trait("Req", "TR-01")]
    [Trait("Req", "TR-02")]
    [Trait("Req", "TR-04")]
    public async Task BillingRules_DurationCases_ThroughFullService(
        string description,
        int stationNumber,
        int durationMinutes,
        long expectedCents,
        bool expectedMinimumApplied)
    {
        Assert.False(string.IsNullOrWhiteSpace(description));
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var op = Actor.Operator(Guid.CreateVersion7(SessionTestHelpers.T0));

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, stationNumber, ct);
        await using var _ = agent;

        var opened = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, op, ct));
        Assert.True(opened.IsOk);
        var sessionId = opened.SessionId!.Value;

        Assert.True((await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(
                sessionId,
                Guid.CreateVersion7(SessionTestHelpers.T0),
                SessionTestHelpers.T0,
                sequence: 1,
                SessionTestHelpers.Game(sessionId),
                ct))).IsOk);

        time.Advance(TimeSpan.FromMinutes(durationMinutes));
        var ended = await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, op, cancellationToken: ct));
        Assert.True(ended.IsOk);

        var bill = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(sessionId, ct));
        Assert.NotNull(bill);
        Assert.Equal(expectedCents, bill.AmountCents);
        Assert.Equal(expectedMinimumApplied, bill.MinimumApplied);
        Assert.Equal(durationMinutes * 60L, bill.EffectiveSeconds);
    }

    [Fact]
    [Trait("Req", "TR-02")]
    public async Task BillingRules_NoGameStarted_ChargesMinimum150Cents()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var op = Actor.Operator(Guid.CreateVersion7(SessionTestHelpers.T0));

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var opened = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, op, ct));
        var sessionId = opened.SessionId!.Value;

        time.Advance(TimeSpan.FromMinutes(10));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, op, cancellationToken: ct))).IsOk);

        var bill = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(sessionId, ct));
        Assert.NotNull(bill);
        Assert.Equal(150L, bill.AmountCents);
        Assert.True(bill.MinimumApplied);
    }

    [Fact]
    [Trait("Req", "TR-05")]
    public async Task BillingRules_Pause15MinOutOf60Min_Charges45Min225Cents()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var op = Actor.Operator(Guid.CreateVersion7(SessionTestHelpers.T0));

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var opened = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, op, ct));
        var sessionId = opened.SessionId!.Value;

        Assert.True((await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(
                sessionId,
                Guid.CreateVersion7(SessionTestHelpers.T0),
                SessionTestHelpers.T0,
                sequence: 1,
                SessionTestHelpers.Game(sessionId),
                ct))).IsOk);

        time.Advance(TimeSpan.FromMinutes(20));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.PauseAsync(sessionId, op, ct))).IsOk);

        time.Advance(TimeSpan.FromMinutes(15));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.ResumeAsync(sessionId, op, ct))).IsOk);

        time.Advance(TimeSpan.FromMinutes(25));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, op, cancellationToken: ct))).IsOk);

        var bill = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(sessionId, ct));
        Assert.NotNull(bill);
        Assert.Equal(225L, bill.AmountCents);
        Assert.Equal(2700L, bill.EffectiveSeconds);
        Assert.Equal(900L, bill.PausedSeconds);
    }

    [Fact]
    [Trait("Req", "TR-01")]
    [Trait("Req", "D-23")]
    public async Task BillingRules_RateChangedDuringSession_KeepsSnapshot300Cents()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(SessionTestHelpers.T0);
        var op = Actor.Operator(opId);

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var opened = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, op, ct));
        var sessionId = opened.SessionId!.Value;

        Assert.True((await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(
                sessionId,
                Guid.CreateVersion7(SessionTestHelpers.T0),
                SessionTestHelpers.T0,
                sequence: 1,
                SessionTestHelpers.Game(sessionId),
                ct))).IsOk);

        time.Advance(TimeSpan.FromMinutes(30));
        await factory.WithDbAsync(async db =>
        {
            db.StationRates.Add(new StationRate
            {
                Id = Guid.CreateVersion7(time.GetUtcNow()),
                StationId = stationId,
                CentsPerHour = 500,
                EffectiveFrom = time.GetUtcNow(),
                CreatedBy = opId,
            });
            await db.SaveChangesAsync(ct);
            return 0;
        });

        time.Advance(TimeSpan.FromMinutes(30));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, op, cancellationToken: ct))).IsOk);

        var bill = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(sessionId, ct));
        Assert.NotNull(bill);
        Assert.Equal(300L, bill.AmountCents);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task BillingRules_DuplicateGameEventsAfterReconnect_Idempotent300Cents()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var op = Actor.Operator(Guid.CreateVersion7(SessionTestHelpers.T0));

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var opened = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, op, ct));
        var sessionId = opened.SessionId!.Value;

        var firstGameEventId = Guid.CreateVersion7(SessionTestHelpers.T0);
        Assert.True((await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(
                sessionId,
                firstGameEventId,
                SessionTestHelpers.T0,
                sequence: 1,
                SessionTestHelpers.Game(sessionId),
                ct))).IsOk);

        // Stesso evento ripresentato dopo riconnessione -> idempotente.
        Assert.True((await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(
                sessionId,
                firstGameEventId,
                SessionTestHelpers.T0,
                sequence: 1,
                SessionTestHelpers.Game(sessionId),
                ct))).IsOk);

        time.Advance(TimeSpan.FromMinutes(60));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, op, cancellationToken: ct))).IsOk);

        var bill = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(sessionId, ct));
        Assert.NotNull(bill);
        Assert.Equal(300L, bill.AmountCents);

        var firstGameCount = await factory.WithDbAsync(db =>
            db.SessionEvents.AsNoTracking()
                .CountAsync(e => e.SessionId == sessionId && e.Id == firstGameEventId, ct));
        Assert.Equal(1, firstGameCount);
    }

    [Fact]
    [Trait("Req", "TR-03")]
    public async Task BillingRules_TimeBeforeFirstGame_10MinWaitPlus40MinPlay_Charges40Min200Cents()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var op = Actor.Operator(Guid.CreateVersion7(SessionTestHelpers.T0));

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var opened = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, op, ct));
        var sessionId = opened.SessionId!.Value;

        // 10 min di attesa prima del primo gioco (non si pagano).
        time.Advance(TimeSpan.FromMinutes(10));
        var firstGameAt = time.GetUtcNow();
        Assert.True((await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(
                sessionId,
                Guid.CreateVersion7(firstGameAt),
                firstGameAt,
                sequence: 1,
                SessionTestHelpers.Game(sessionId),
                ct))).IsOk);

        // 40 min di gioco -> 200 c.
        time.Advance(TimeSpan.FromMinutes(40));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, op, cancellationToken: ct))).IsOk);

        var bill = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(sessionId, ct));
        Assert.NotNull(bill);
        Assert.Equal(200L, bill.AmountCents);
        Assert.Equal(2400L, bill.EffectiveSeconds);
        Assert.Equal(firstGameAt, bill.TimeStartedAt);
    }
}
