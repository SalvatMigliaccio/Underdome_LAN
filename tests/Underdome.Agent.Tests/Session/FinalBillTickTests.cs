using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Underdome.Agent.Catalog;
using Underdome.Agent.Commands;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Pipes;
using Underdome.Agent.Session;
using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Session;

// Req: TR-07, TR-02, PN-06, TR-04, NF-03 - piano 058, par. 5.2, criteri 1, 2 e 4.
public sealed class SessionTickClosingTests
{
    private static readonly Guid SessionId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Theory]
    [Trait("Req", "TR-07")]
    [Trait("Req", "TR-02")]
    [Trait("Req", "PN-06")]
    [InlineData(300L, 6000L, 500L)] // billing-rules caso 4: 100 min a 3,00 €/h
    [InlineData(400L, 6000L, 667L)] // billing-rules caso 5: 100 min a 4,00 €/h, nessun ricalcolo
    public async Task Closing_ClosedServerView_FinalTickCopiesServerValues(long rate, long seconds, long amount)
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        var now = AgentUnit.T0;
        await kit.Unit.Journal.SaveStateAsync(Closing(now.AddMinutes(-110), now.AddMinutes(-100), now.AddMinutes(-1)), ct);
        // Tariffa diversa nella configurazione: il tick non deve usarla.
        await kit.Unit.ServerData.SaveConfigAsync(AgentUnit.Config() with { RateCentsPerHour = 999 }, ct);
        await kit.Unit.ServerData.SaveSessionAsync(ClosedView(now.AddMinutes(-100), seconds, amount, rate, now.AddMinutes(-1)), ct);

        var tick = await kit.Ticks.ComputeAsync(ct);
        var snapshot = await kit.Snapshots.BuildAsync(ct);

        Assert.NotNull(tick);
        Assert.True(tick.IsFinal);
        Assert.False(tick.IsEstimate);
        Assert.True(tick.TimeStarted);
        Assert.Equal(seconds, tick.EffectiveSeconds);
        Assert.Equal(amount, tick.EstimatedAmountCents);
        Assert.Equal(SessionId, tick.SessionId);
        Assert.Equal(tick with { AsOf = default }, snapshot.Session! with { AsOf = default });
    }

    [Fact]
    [Trait("Req", "TR-07")]
    [Trait("Req", "TR-02")]
    public async Task Closing_ClosedViewWithoutGames_Minimum150Cents_TimeNotStarted()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        var now = AgentUnit.T0;
        await kit.Unit.Journal.SaveStateAsync(Closing(now.AddMinutes(-20), null, now.AddMinutes(-1)), ct);
        await kit.Unit.ServerData.SaveSessionAsync(ClosedView(null, 0, 150, 300, now.AddMinutes(-1)), ct); // caso 9

        var tick = await kit.Ticks.ComputeAsync(ct);

        Assert.NotNull(tick);
        Assert.True(tick.IsFinal);
        Assert.False(tick.TimeStarted);
        Assert.Equal(0, tick.EffectiveSeconds);
        Assert.Equal(150, tick.EstimatedAmountCents);
    }

    [Fact]
    [Trait("Req", "TR-07")]
    [Trait("Req", "TR-04")]
    public async Task Closing_NoView_LocalEstimateFrozen_NotFinal()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        var now = AgentUnit.T0;
        var firstGame = now.AddMinutes(-40);
        await kit.Unit.Journal.AppendEventAsync(AgentEventType.FirstGameStarted, new GamePayload(SessionId, null, "game.exe"), firstGame, ct);
        await kit.Unit.Journal.SaveStateAsync(Closing(now.AddMinutes(-45), firstGame, now), ct);
        await kit.Unit.ServerData.SaveConfigAsync(AgentUnit.Config() with { RateCentsPerHour = 300, MinimumMinutes = 30 }, ct);

        var first = await kit.Ticks.ComputeAsync(ct);
        kit.Unit.Time.Advance(TimeSpan.FromSeconds(10));
        var second = await kit.Ticks.ComputeAsync(ct);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(40 * 60, first.EffectiveSeconds);
        Assert.Equal(first.EffectiveSeconds, second.EffectiveSeconds);
        Assert.Equal(first.EstimatedAmountCents, second.EstimatedAmountCents);
        Assert.False(second.IsFinal);
        Assert.True(second.IsEstimate);
    }

    [Fact]
    [Trait("Req", "TR-07")]
    public async Task Closing_OpenViewNotYetClosed_EstimateFrozenAtClosing_MarkedEstimate()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        var now = AgentUnit.T0;
        await kit.Unit.Journal.SaveStateAsync(Closing(now.AddMinutes(-60), now.AddMinutes(-40), now), ct);
        await kit.Unit.ServerData.SaveSessionAsync(
            new SessionView(SessionId, SessionStatusView.Open, now.AddMinutes(-60), now.AddMinutes(-40), false, 1200, 0, PaymentStatusView.Unpaid, now.AddMinutes(-20), 300, 30),
            ct);

        var first = await kit.Ticks.ComputeAsync(ct);
        kit.Unit.Time.Advance(TimeSpan.FromSeconds(10));
        var second = await kit.Ticks.ComputeAsync(ct);

        Assert.Equal(2400, first!.EffectiveSeconds);
        Assert.Equal(2400, second!.EffectiveSeconds);
        Assert.True(second.IsEstimate);
        Assert.False(second.IsFinal);
    }

    [Fact]
    [Trait("Req", "NF-03")]
    public async Task Closing_UnchangedView_OneTickOnly_FinalTickSentWhenBillArrives()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        var now = AgentUnit.T0;
        await kit.Unit.Journal.SaveStateAsync(Closing(now.AddMinutes(-60), now.AddMinutes(-40), now), ct);
        using var outbox = new ShellOutbox();
        kit.Notifier.Attach(outbox);

        for (var i = 0; i < 5; i++)
        {
            await kit.Ticks.TickOnceAsync(ct);
            kit.Unit.Time.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(1, outbox.Count);
        var estimate = Assert.IsType<SessionTickNotification>(await outbox.DequeueAsync(ct));
        Assert.False(estimate.Tick.IsFinal);

        await kit.Unit.ServerData.SaveSessionAsync(ClosedView(now.AddMinutes(-40), 2400, 300, 300, now), ct);
        Assert.True(await kit.Ticks.TickOnceAsync(ct));
        Assert.False(await kit.Ticks.TickOnceAsync(ct));
        var final = Assert.IsType<SessionTickNotification>(await outbox.DequeueAsync(ct));
        Assert.True(final.Tick.IsFinal);
        Assert.Equal(0, outbox.Count);
    }

    [Fact]
    [Trait("Req", "TR-07")]
    public async Task SessionUpdatedClosed_ImmediateFinalTick()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        var now = AgentUnit.T0;
        await kit.Unit.Journal.SaveStateAsync(Closing(now.AddMinutes(-60), now.AddMinutes(-40), now), ct);
        using var outbox = new ShellOutbox();
        kit.Notifier.Attach(outbox);
        await kit.Ticks.StartAsync(ct);

        // Nessun Advance del tempo: il tick arriva solo dalla richiesta immediata.
        await kit.Unit.ServerData.SaveSessionAsync(ClosedView(now.AddMinutes(-40), 2400, 300, 300, now), ct);
        await Underdome.Server.Tests.Support.TimerTimeProvider.WaitUntilAsync(() => outbox.Count > 0, "tick finale");
        await kit.Ticks.StopAsync(ct);

        var tick = Assert.IsType<SessionTickNotification>(await outbox.DequeueAsync(ct));
        Assert.True(tick.Tick.IsFinal);
        Assert.Equal(300, tick.Tick.EstimatedAmountCents);
    }

    internal static LocalStationState Closing(DateTimeOffset openedAt, DateTimeOffset? timeStartedAt, DateTimeOffset updatedAt) =>
        new(StationState.Closing, SessionId, openedAt, timeStartedAt, false, false, false, LocalAccessRequestStatus.Accepted, updatedAt);

    private static SessionView ClosedView(DateTimeOffset? timeStarted, long seconds, long amount, long rate, DateTimeOffset serverTime) =>
        new(SessionId, SessionStatusView.Closed, serverTime.AddHours(-2), timeStarted, false, seconds, amount, PaymentStatusView.Unpaid, serverTime, rate, 30);
}

// Req: TR-07 - piano 058, par. 5.2, criterio 3.
public sealed class ShellNotificationsClosingTests
{
    [Fact]
    [Trait("Req", "TR-07")]
    public async Task SessionEnded_StateChangedClosingWithId_ThenCleaning_NoTick()
    {
        await using var pipe = new PipeKit();
        await pipe.InitializeAsync();
        await using var commands = new CommandKit(pipe.Unit);
        var ct = TestContext.Current.CancellationToken;
        var sessionId = Guid.NewGuid();
        await pipe.Unit.Journal.SaveStateAsync(PipeStates.Session(sessionId, AgentUnit.T0.AddMinutes(-60), AgentUnit.T0.AddMinutes(-40)), ct);

        await commands.RunAsync(CommandKit.Command(CommandType.EndSession, new SessionPayload(sessionId)));
        var closing = await pipe.Ticks.ComputeAsync(ct);
        var ticksAfterClosing = commands.Notifier.Ticks;
        await commands.RunAsync(CommandKit.Command(CommandType.BeginCleanup, new SessionPayload(sessionId)));

        Assert.Contains((StationState.Closing, (Guid?)sessionId), commands.Notifier.States);
        // Dopo Cleaning la pulizia (senza passi nel test) porta avanti lo stato: in nessuno di questi c'è un tick.
        Assert.Contains(StationState.Cleaning, commands.Notifier.States.Select(s => s.State));
        Assert.True(ticksAfterClosing > 0);
        Assert.NotNull(closing);
        Assert.Equal(sessionId, closing.SessionId);
        Assert.Null(await pipe.Ticks.ComputeAsync(ct));
    }

    [Fact]
    [Trait("Req", "TR-07")]
    public async Task Ready_NoTick()
    {
        await using var pipe = new PipeKit();
        await pipe.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        await pipe.Unit.Journal.SaveStateAsync(LocalStationState.Initial(AgentUnit.T0) with { State = StationState.Ready }, ct);

        Assert.Null(await pipe.Ticks.ComputeAsync(ct));
    }
}

// Req: FE-07, NF-09, AG-02 - piano 058, par. 5.3, criteri 5 e 6.
public sealed class SnapshotExcludedDevicesTests
{
    private static readonly string[] Fanatec = ["Fanatec"];

    [Fact]
    [Trait("Req", "FE-07")]
    public async Task Snapshot_ProfileDevices_OrEmptyWithoutField()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;

        Assert.Empty((await kit.Snapshots.BuildAsync(ct)).ExcludedInputDevices!);

        await kit.Unit.ServerData.SaveConfigAsync(AgentUnit.Config(), ct);
        Assert.Empty((await kit.Snapshots.BuildAsync(ct)).ExcludedInputDevices!);

        await kit.Unit.ServerData.SaveConfigAsync(AgentUnit.Config() with { ExcludedInputDevices = Fanatec }, ct);
        Assert.Equal(Fanatec, (await kit.Snapshots.BuildAsync(ct)).ExcludedInputDevices);
    }

    [Fact]
    [Trait("Req", "FE-07")]
    [Trait("Req", "AG-02")]
    public async Task Snapshot_DevicesSurviveAgentRestartWithoutServer()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        await kit.Unit.ServerData.SaveConfigAsync(AgentUnit.Config() with { ExcludedInputDevices = Fanatec }, ct);

        // Riavvio: nuovo archivio dei dati del server sullo stesso journal SQLite, server non raggiungibile.
        using var restarted = new ServerDataStore(kit.Unit.Journal);
        await restarted.EnsureLoadedAsync(ct);
        var notifier = new ShellNotifier(kit.Unit.Link, kit.Catalog.Store, restarted, NullLogger<ShellNotifier>.Instance);
        using var ticks = new SessionTickProducer(kit.Unit.State, restarted, kit.Unit.Journal, kit.Unit.Clock, notifier, kit.Unit.Time);
        var builder = new SnapshotBuilder(
            kit.Unit.State, restarted, kit.Unit.Link, kit.Catalog.Store, new ShellCatalogBuilder(kit.Catalog.Store, kit.Catalog.Media), ticks, kit.Pending, kit.Options);

        var snapshot = await builder.BuildAsync(ct);

        Assert.False(snapshot.ServerOnline);
        Assert.Equal(Fanatec, snapshot.ExcludedInputDevices);
    }

    [Fact]
    [Trait("Req", "FE-07")]
    public async Task ConfigChanged_NewDeviceList_CatalogChangedSentOnce()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        await kit.Unit.ServerData.SaveConfigAsync(AgentUnit.Config(), ct);
        await kit.Catalog.Store.ReplaceAsync(5, [], ct);
        await kit.Notifier.StartAsync(ct);
        using var outbox = new ShellOutbox();
        kit.Notifier.Attach(outbox);

        await kit.Unit.ServerData.SaveConfigAsync(AgentUnit.Config(), ct); // identica (es. Hello dopo una riconnessione)
        Assert.Equal(0, outbox.Count);

        await kit.Unit.ServerData.SaveConfigAsync(AgentUnit.Config() with { ExcludedInputDevices = Fanatec }, ct);
        await kit.Notifier.StopAsync(ct);

        Assert.Equal(1, outbox.Count);
        var changed = Assert.IsType<CatalogChangedNotification>(await outbox.DequeueAsync(ct));
        Assert.Equal(5, changed.CatalogVersion);
    }

    [Fact]
    [Trait("Req", "FE-07")]
    public void AffectsShellSnapshot_OnlySnapshotFields()
    {
        var config = AgentUnit.Config() with { ExcludedInputDevices = Fanatec };

        Assert.True(ServerDataStore.AffectsShellSnapshot(null, config));
        Assert.False(ServerDataStore.AffectsShellSnapshot(config, config with { ExcludedInputDevices = ["Fanatec"] }));
        Assert.False(ServerDataStore.AffectsShellSnapshot(config, config with { HeartbeatIntervalSeconds = 99 }));
        Assert.False(ServerDataStore.AffectsShellSnapshot(AgentUnit.Config(), AgentUnit.Config() with { ExcludedInputDevices = [] }));
        Assert.True(ServerDataStore.AffectsShellSnapshot(config, config with { ExcludedInputDevices = ["ClubSport"] }));
        Assert.True(ServerDataStore.AffectsShellSnapshot(config, config with { RateCentsPerHour = 400 }));
        Assert.True(ServerDataStore.AffectsShellSnapshot(config, config with { DisplayName = "Simulatore" }));
    }
}

// Req: AG-07, TR-07, FE-07 - piano 058, par. 5.1, criterio 7.
public sealed class ShellFixtureTests
{
    [Fact]
    [Trait("Req", "AG-07")]
    public void CurrentFixtures_CarryNewFields()
    {
        var snapshot = Assert.IsType<SnapshotResult>(Read("snapshot.json"));
        var tick = Assert.IsType<SessionTickNotification>(Read("sessionTick.json"));
        var final = Assert.IsType<SessionTickNotification>(Read(Path.Combine("variants", "sessionTick-final.json")));

        Assert.Equal(["Fanatec"], snapshot.Snapshot.ExcludedInputDevices);
        Assert.False(snapshot.Snapshot.Session!.IsFinal);
        Assert.False(tick.Tick.IsFinal);
        Assert.True(final.Tick.IsFinal);
        Assert.False(final.Tick.IsEstimate);
        Assert.Equal(6000, final.Tick.EffectiveSeconds);
        Assert.Equal(500, final.Tick.EstimatedAmountCents);
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public void FinalTickFixture_MatchesSerialization()
    {
        var expected = new SessionTickNotification(new SessionTick(
            Guid.Parse("33333333-3333-3333-3333-333333333333"), TimeStarted: true, IsPaused: false, EffectiveSeconds: 6000,
            EstimatedAmountCents: 500, IsEstimate: false, AgentUnit.T0, IsFinal: true));

        var json = Encoding(expected);

        Assert.Equal(File.ReadAllText(Path.Combine(Directory(), "variants", "sessionTick-final.json")).Trim(), json);
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public void OldFixturesWithoutNewFields_StillDeserialize()
    {
        var snapshot = Assert.IsType<SnapshotResult>(Read(Path.Combine("compat", "snapshot-m4.json")));
        var tick = Assert.IsType<SessionTickNotification>(Read(Path.Combine("compat", "sessionTick-m4.json")));

        Assert.Null(snapshot.Snapshot.ExcludedInputDevices);
        Assert.False(snapshot.Snapshot.Session!.IsFinal);
        Assert.False(tick.Tick.IsFinal);
        Assert.Equal(2430, tick.Tick.EffectiveSeconds);
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public async Task SnapshotJson_NoCommandsArgumentsOrMatchers()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        await kit.Unit.ServerData.SaveConfigAsync(AgentUnit.Config() with { ExcludedInputDevices = ["Fanatec"] }, ct);
        var game = CatalogSamples.Item("Fortnite", launchCommand: @"D:\Games\Fortnite\fn.exe");
        await kit.Catalog.Store.ReplaceAsync(7, [CatalogItemValidator.Validate(game).Item!], ct);
        await kit.Catalog.Store.SetInstalledAsync(new Dictionary<Guid, bool> { [game.Id] = true }, AgentUnit.T0, ct);

        var json = Encoding(new SnapshotResult(Guid.NewGuid(), await kit.Snapshots.BuildAsync(ct)));

        Assert.Contains("\"excludedInputDevices\":[\"Fanatec\"]", json, StringComparison.Ordinal);
        Assert.DoesNotContain("launchCommand", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("arguments", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("matchers", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fn.exe", json, StringComparison.OrdinalIgnoreCase);
    }

    private static string Encoding(ShellMessage message) => System.Text.Encoding.UTF8.GetString(ShellMessageCodec.Encode(message));

    private static ShellMessage? Read(string relative) =>
        JsonSerializer.Deserialize<ShellMessage>(File.ReadAllText(Path.Combine(Directory(), relative)), ShellMessageCodec.Options);

    private static string Directory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Underdome.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine(dir.FullName, "tests", "fixtures", "shell-protocol");
    }
}
