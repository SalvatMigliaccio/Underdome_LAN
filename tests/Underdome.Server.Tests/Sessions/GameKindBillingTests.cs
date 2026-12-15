using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Sessions;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Sessions;

// Req: TR-03, TR-02, TR-04, TR-01, SC-13, D-07, D-23, NF-06 - il tempo parte solo per una voce Game abilitata e
// assegnata alla postazione; gli altri avvii si salvano come GameStarted senza far partire il tempo (piano 035, par. 7).
public sealed class GameKindBillingTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);

    private static readonly Guid GameId = Guid.Parse("0000035a-0000-7000-8000-0000000000a1");
    private static readonly Guid LauncherId = Guid.Parse("0000035a-0000-7000-8000-0000000000a2");
    private static readonly Guid AppId = Guid.Parse("0000035a-0000-7000-8000-0000000000a3");
    private static readonly Guid DisabledGameId = Guid.Parse("0000035a-0000-7000-8000-0000000000a4");
    private static readonly Guid OtherStationGameId = Guid.Parse("0000035a-0000-7000-8000-0000000000a5");
    private static readonly Guid MissingId = Guid.Parse("0000035a-0000-7000-8000-0000000000ff");

    public static TheoryData<string, string> NotBillableCases() => new()
    {
        { "null", "no-catalog-item" },
        { "missing", "unknown-item" },
        { "launcher", "not-a-game" },
        { "app", "not-a-game" },
        { "disabled", "unknown-item" },
        { "other-station", "not-assigned" },
    };

    // Criterio 1: caso obbligatorio "tempo prima del primo gioco".
    [Fact]
    [Trait("Req", "TR-03")]
    [Trait("Req", "D-07")]
    public async Task FirstGameStarted_AssignedGame_StartsTime_40MinBills200Cents()
    {
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var (stationId, agent, sessionId) = await OpenSessionWithCatalogAsync(factory, time, ct);
        await using var _ = agent;

        time.Advance(TimeSpan.FromMinutes(10));
        var ack = await agent.ReportEventsAsync(GameEvent(1, AgentEventType.FirstGameStarted, time.GetUtcNow(), sessionId, GameId));
        Assert.Empty(ack.Rejected);
        Assert.Equal(StationState.InGame, await GetStateAsync(factory, stationId, ct));

        time.Advance(TimeSpan.FromMinutes(40));
        var bill = await EndAndBillAsync(factory, sessionId, ct);
        Assert.Equal(200L, bill.AmountCents);
        Assert.Equal(2400L, bill.EffectiveSeconds);
        Assert.Equal(T0.AddMinutes(10), bill.TimeStartedAt);
    }

    // Criterio 2: launcher, app, voce nulla, inesistente, disabilitata, non assegnata.
    [Theory]
    [MemberData(nameof(NotBillableCases))]
    [Trait("Req", "TR-03")]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-06")]
    public async Task FirstGameStarted_NotBillableItem_SavedAsGameStartedWithoutStartingTime(string itemCase, string expectedReason)
    {
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var (stationId, agent, sessionId) = await OpenSessionWithCatalogAsync(factory, time, ct);
        await using var _ = agent;

        var itemId = ItemFor(itemCase);
        time.Advance(TimeSpan.FromMinutes(5));
        var eventId = Guid.CreateVersion7(time.GetUtcNow());
        var ack = await agent.ReportEventsAsync(new AgentEvent(
            eventId, 1, AgentEventType.FirstGameStarted, time.GetUtcNow(), new GamePayload(sessionId, itemId, "steam.exe")));

        Assert.Empty(ack.Rejected);
        Assert.Equal(1, ack.LastSequence);
        Assert.Equal(StationState.SessionOpen, await GetStateAsync(factory, stationId, ct));

        var saved = await factory.WithDbAsync(db => db.SessionEvents.AsNoTracking().SingleAsync(e => e.Id == eventId, ct));
        Assert.Equal(SessionEventType.GameStarted, saved.Type);
        Assert.False(await factory.WithDbAsync(db => db.SessionEvents.AsNoTracking()
            .AnyAsync(e => e.SessionId == sessionId && e.Type == SessionEventType.FirstGameStarted, ct)));

        var audit = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.SessionGameStartedNotBillable && a.TargetId == sessionId.ToString())
            .ToListAsync(ct));
        var entry = Assert.Single(audit);
        using (var details = JsonDocument.Parse(entry.DetailsJson!))
        {
            Assert.Equal(expectedReason, details.RootElement.GetProperty("reason").GetString());
            Assert.Equal("steam.exe", details.RootElement.GetProperty("processName").GetString());
        }

        Assert.Contains(factory.Logs.GetSnapshot(), r => r.Id.Name == "SessionGameStartedNotBillable");
    }

    // Criterio 2: caso obbligatorio "nessun gioco avviato" con un solo launcher.
    [Fact]
    [Trait("Req", "TR-02")]
    [Trait("Req", "TR-03")]
    public async Task LauncherOnly_ClosedAt20Min_BillsMinimum150Cents()
    {
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var (_, agent, sessionId) = await OpenSessionWithCatalogAsync(factory, time, ct);
        await using var __ = agent;

        time.Advance(TimeSpan.FromMinutes(2));
        Assert.Empty((await agent.ReportEventsAsync(GameEvent(1, AgentEventType.FirstGameStarted, time.GetUtcNow(), sessionId, LauncherId))).Rejected);
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Empty((await agent.ReportEventsAsync(GameEvent(2, AgentEventType.GameStarted, time.GetUtcNow(), sessionId, AppId))).Rejected);

        time.Advance(TimeSpan.FromMinutes(17));
        var bill = await EndAndBillAsync(factory, sessionId, ct);
        Assert.Equal(150L, bill.AmountCents);
        Assert.True(bill.MinimumApplied);
        Assert.Equal(0L, bill.EffectiveSeconds);
        Assert.Null(bill.TimeStartedAt);
    }

    // Criterio 3: il primo gioco vero dopo un launcher fa partire il tempo da quell'istante.
    [Fact]
    [Trait("Req", "TR-03")]
    [Trait("Req", "D-07")]
    public async Task LauncherThenGame_TimeStartsAtGame_60MinBills300Cents()
    {
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var (stationId, agent, sessionId) = await OpenSessionWithCatalogAsync(factory, time, ct);
        await using var _ = agent;

        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Empty((await agent.ReportEventsAsync(GameEvent(1, AgentEventType.FirstGameStarted, time.GetUtcNow(), sessionId, LauncherId))).Rejected);
        Assert.Equal(StationState.SessionOpen, await GetStateAsync(factory, stationId, ct));

        time.Advance(TimeSpan.FromMinutes(10));
        Assert.Empty((await agent.ReportEventsAsync(GameEvent(2, AgentEventType.FirstGameStarted, time.GetUtcNow(), sessionId, GameId))).Rejected);
        Assert.Equal(StationState.InGame, await GetStateAsync(factory, stationId, ct));

        time.Advance(TimeSpan.FromMinutes(60));
        var bill = await EndAndBillAsync(factory, sessionId, ct);
        Assert.Equal(300L, bill.AmountCents);
        Assert.Equal(3600L, bill.EffectiveSeconds);
        Assert.Equal(T0.AddMinutes(15), bill.TimeStartedAt);
    }

    // Criterio 3: caso obbligatorio "eventi duplicati dopo riconnessione".
    [Fact]
    [Trait("Req", "TR-04")]
    [Trait("Req", "TR-03")]
    public async Task LauncherThenGame_BatchResentTwice_SingleFirstGame_300Cents()
    {
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var (_, agent, sessionId) = await OpenSessionWithCatalogAsync(factory, time, ct);
        await using var __ = agent;

        time.Advance(TimeSpan.FromMinutes(15));
        var batch = new EventBatch(
        [
            GameEvent(1, AgentEventType.FirstGameStarted, T0.AddMinutes(5), sessionId, LauncherId),
            GameEvent(2, AgentEventType.FirstGameStarted, T0.AddMinutes(15), sessionId, GameId),
        ]);

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var ack = await agent.ReportEventsAsync(batch);
            Assert.Empty(ack.Rejected);
            Assert.Equal(2, ack.LastSequence);
        }

        var gameEvents = await factory.WithDbAsync(db => db.SessionEvents.AsNoTracking()
            .Where(e => e.SessionId == sessionId
                && (e.Type == SessionEventType.FirstGameStarted || e.Type == SessionEventType.GameStarted))
            .ToListAsync(ct));
        Assert.Single(gameEvents, e => e.Type == SessionEventType.FirstGameStarted);
        Assert.Single(gameEvents, e => e.Type == SessionEventType.GameStarted);

        time.Advance(TimeSpan.FromMinutes(60));
        var bill = await EndAndBillAsync(factory, sessionId, ct);
        Assert.Equal(300L, bill.AmountCents);
    }

    // Criterio 5: caso obbligatorio "tariffa cambiata durante la sessione" (snapshot verso l'agente).
    [Fact]
    [Trait("Req", "TR-01")]
    [Trait("Req", "D-23")]
    [Trait("Req", "TR-07")]
    public async Task SessionUpdated_AfterRateChange_CarriesFrozenRateAndMinimum()
    {
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(T0);
        var op = Actor.Operator(opId);
        var (stationId, agent, sessionId) = await OpenSessionWithCatalogAsync(factory, time, ct);
        await using var _ = agent;

        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Empty((await agent.ReportEventsAsync(GameEvent(1, AgentEventType.FirstGameStarted, time.GetUtcNow(), sessionId, GameId))).Rejected);

        time.Advance(TimeSpan.FromMinutes(10));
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

        while (agent.Sessions.TryDequeue(out var _))
        {
        }

        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.PauseAsync(sessionId, op, ct))).IsOk);
        await TimerTimeProvider.WaitUntilAsync(() => !agent.Sessions.IsEmpty, "notifica SessionUpdated");
        Assert.True(agent.Sessions.TryDequeue(out var view));

        Assert.Equal(sessionId, view.SessionId);
        Assert.True(view.IsPaused);
        Assert.Equal(300L, view.RateCentsPerHourSnapshot);
        Assert.Equal(30, view.MinimumMinutesSnapshot);
    }

    private static Guid? ItemFor(string itemCase) => itemCase switch
    {
        "null" => null,
        "missing" => MissingId,
        "launcher" => LauncherId,
        "app" => AppId,
        "disabled" => DisabledGameId,
        "other-station" => OtherStationGameId,
        _ => throw new ArgumentOutOfRangeException(nameof(itemCase)),
    };

    private static AgentEvent GameEvent(long sequence, AgentEventType type, DateTimeOffset at, Guid sessionId, Guid? itemId) =>
        new(Guid.CreateVersion7(at.AddTicks(sequence)), sequence, type, at, new GamePayload(sessionId, itemId, "game.exe"));

    /// <summary>Postazione 1 online in <c>Ready</c>, catalogo di prova, sessione aperta dal gestore a <see cref="T0"/>.</summary>
    private static async Task<(Guid StationId, FakeAgent Agent, Guid SessionId)> OpenSessionWithCatalogAsync(
        UnderdomeServerFactory factory,
        TimerTimeProvider time,
        CancellationToken ct)
    {
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        var station2Id = await factory.WithDbAsync(db => db.Stations.AsNoTracking().Where(s => s.Number == 2).Select(s => s.Id).SingleAsync(ct));

        await CatalogSeed.AddItemAsync(factory, GameId, CatalogItemKind.Game, [stationId]);
        await CatalogSeed.AddItemAsync(factory, LauncherId, CatalogItemKind.Launcher, [stationId]);
        await CatalogSeed.AddItemAsync(factory, AppId, CatalogItemKind.App, [stationId]);
        await CatalogSeed.AddItemAsync(factory, DisabledGameId, CatalogItemKind.Game, [stationId], isEnabled: false);
        await CatalogSeed.AddItemAsync(factory, OtherStationGameId, CatalogItemKind.Game, [station2Id]);

        var opened = await SessionTestHelpers.WithSessionsAsync(
            factory, s => s.OpenSessionAsync(stationId, Actor.Operator(Guid.CreateVersion7(time.GetUtcNow())), ct));
        Assert.True(opened.IsOk);
        Assert.Equal(StationState.SessionOpen, await GetStateAsync(factory, stationId, ct));
        return (stationId, agent, opened.SessionId!.Value);
    }

    private static async Task<Underdome.Server.Sessions.BillView> EndAndBillAsync(UnderdomeServerFactory factory, Guid sessionId, CancellationToken ct)
    {
        var op = Actor.Operator(Guid.CreateVersion7(T0));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, op, cancellationToken: ct))).IsOk);
        var bill = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(sessionId, ct));
        Assert.NotNull(bill);
        return bill;
    }

    private static Task<StationState> GetStateAsync(UnderdomeServerFactory factory, Guid stationId, CancellationToken ct) =>
        factory.WithDbAsync(db => db.Stations.AsNoTracking().Where(s => s.Id == stationId).Select(s => s.CurrentState).SingleAsync(ct));
}
