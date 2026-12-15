using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Sessions;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Panel;
using Underdome.Server.Tests.Support;
using Underdome.Tools.FakeAgent;

namespace Underdome.Server.Tests.Agents;

// Req: SC-13, CV-01, CV-02, CV-03, AG-02, AG-03, AG-04, FE-09, FE-10, PN-01, PN-02, PN-03, PN-05, TR-03, TR-04, TR-06, D-19, SC-10, NF-09
// Piano 021: test unitari e end-to-end del simulatore interattivo tools/Underdome.FakeAgent.
public sealed class FakeAgentSimulatorTests
{
    private static readonly string[] FortniteMatchers = ["FortniteClient-Win64-Shipping.exe"];

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-09")]
    public void FakeAgentOptions_NewCliOptions_ParseAndValidateCorrectly()
    {
        var withTokenOnly = FakeAgentOptions.Parse([
            "--server", "https://localhost:5443",
            "--token-file", @"C:\temp\pc1.tok",
            "--auto-cleanup", "false",
            "--no-interactive",
            "--trust-dev-certificate",
        ]);

        Assert.Equal(new Uri("https://localhost:5443"), withTokenOnly.Server);
        Assert.Null(withTokenOnly.Code);
        Assert.Equal(@"C:\temp\pc1.tok", withTokenOnly.TokenFile);
        Assert.False(withTokenOnly.AutoCleanup);
        Assert.False(withTokenOnly.Interactive);
        Assert.True(withTokenOnly.TrustDevelopmentCertificate);

        var withNoAutoCleanupAlias = FakeAgentOptions.Parse([
            "--server", "https://localhost:5443",
            "--code", "ABCD-EFGH",
            "--no-auto-cleanup",
            "--interactive",
        ]);

        Assert.Equal("ABCD-EFGH", withNoAutoCleanupAlias.Code);
        Assert.Null(withNoAutoCleanupAlias.TokenFile);
        Assert.False(withNoAutoCleanupAlias.AutoCleanup);
        Assert.True(withNoAutoCleanupAlias.Interactive);

        // Mancano sia --code sia --token-file
        Assert.Throws<ArgumentException>(() => FakeAgentOptions.Parse(["--server", "https://localhost:5443"]));

        // --auto-cleanup non booleano
        Assert.Throws<ArgumentException>(() => FakeAgentOptions.Parse([
            "--server", "https://localhost:5443",
            "--code", "ABCD-EFGH",
            "--auto-cleanup", "maybe",
        ]));

        // --token-file vuoto
        Assert.Throws<ArgumentException>(() => FakeAgentOptions.Parse([
            "--server", "https://localhost:5443",
            "--token-file", "   ",
        ]));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void DevTokenStore_SaveAndLoad_RoundTripsDpapiAndNeverWritesPlaintext()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory("fake-agent-token-store");
        var tokenPath = Path.Combine(temp.Path, "nested", "pc1.token.dpapi");
        const string secretToken = "ud_agent_secret_test_token_0123456789abcdef";

        Assert.False(DevTokenStore.TryLoad(tokenPath, out var missing));
        Assert.Null(missing);

        DevTokenStore.Save(tokenPath, secretToken);
        Assert.True(File.Exists(tokenPath));

        // Verifica che il file su disco non contenga il token in chiaro (ne' UTF-8 ne' UTF-16).
        var rawBytes = File.ReadAllBytes(tokenPath);
        Assert.True(rawBytes.Length > 0);
        Assert.Equal(-1, rawBytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(secretToken)));
        Assert.Equal(-1, rawBytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(secretToken)));

        // Round-trip Load e TryLoad.
        Assert.Equal(secretToken, DevTokenStore.Load(tokenPath));
        Assert.True(DevTokenStore.TryLoad(tokenPath, out var loaded));
        Assert.Equal(secretToken, loaded);

        // File corrotto -> CryptographicException.
        var corruptPath = Path.Combine(temp.Path, "corrupt.dpapi");
        File.WriteAllBytes(corruptPath, [1, 2, 3, 4, 5, 6, 7, 8]);
        Assert.Throws<CryptographicException>(() => DevTokenStore.Load(corruptPath));
    }

    [Fact]
    [Trait("Req", "CV-01")]
    [Trait("Req", "TR-06")]
    public void ConsoleCommandParser_ValidAndInvalidInputs_ParsesExpectedCommands()
    {
        Assert.True(ConsoleCommandParser.TryParse("req", out var req, out var err));
        Assert.Null(err);
        Assert.Equal(ConsoleCommandKind.RequestAccess, req!.Kind);

        Assert.True(ConsoleCommandParser.TryParse("CANCEL", out var cancel, out _));
        Assert.Equal(ConsoleCommandKind.CancelAccess, cancel!.Kind);

        Assert.True(ConsoleCommandParser.TryParse("game Fortnite", out var game, out _));
        Assert.Equal(ConsoleCommandKind.StartGame, game!.Kind);
        Assert.Equal("Fortnite", game.Argument);

        Assert.True(ConsoleCommandParser.TryParse("game 1", out var gameIdx, out _));
        Assert.Equal(ConsoleCommandKind.StartGame, gameIdx!.Kind);
        Assert.Equal("1", gameIdx.Argument);

        Assert.True(ConsoleCommandParser.TryParse("stop", out var stop, out _));
        Assert.Equal(ConsoleCommandKind.StopGame, stop!.Kind);

        Assert.True(ConsoleCommandParser.TryParse("end", out var end, out _));
        Assert.Equal(ConsoleCommandKind.EndSession, end!.Kind);

        Assert.True(ConsoleCommandParser.TryParse("staff Serve cuffia", out var staff, out _));
        Assert.Equal(ConsoleCommandKind.StaffCall, staff!.Kind);
        Assert.Equal("Serve cuffia", staff.Argument);

        Assert.True(ConsoleCommandParser.TryParse("clean-ok", out var cleanOk, out _));
        Assert.Equal(ConsoleCommandKind.CleanupOk, cleanOk!.Kind);

        Assert.True(ConsoleCommandParser.TryParse("clean-fail disk-full", out var cleanFail, out _));
        Assert.Equal(ConsoleCommandKind.CleanupFail, cleanFail!.Kind);
        Assert.Equal("disk-full", cleanFail.Argument);

        Assert.True(ConsoleCommandParser.TryParse("gap 10", out var gap, out _));
        Assert.Equal(ConsoleCommandKind.Gap, gap!.Kind);
        Assert.Equal(10, gap.Minutes);

        Assert.True(ConsoleCommandParser.TryParse("catalog", out var catalog, out _));
        Assert.Equal(ConsoleCommandKind.Catalog, catalog!.Kind);

        Assert.True(ConsoleCommandParser.TryParse("status", out var status, out _));
        Assert.Equal(ConsoleCommandKind.Status, status!.Kind);

        Assert.True(ConsoleCommandParser.TryParse("help", out var help, out _));
        Assert.Equal(ConsoleCommandKind.Help, help!.Kind);

        Assert.True(ConsoleCommandParser.TryParse("quit", out var quit, out _));
        Assert.Equal(ConsoleCommandKind.Quit, quit!.Kind);

        // Riga vuota -> false senza errore
        Assert.False(ConsoleCommandParser.TryParse("   ", out var empty, out var emptyErr));
        Assert.Null(empty);
        Assert.Null(emptyErr);

        // gap invalido -> false con errore
        Assert.False(ConsoleCommandParser.TryParse("gap", out _, out var gapErr1));
        Assert.NotNull(gapErr1);
        Assert.False(ConsoleCommandParser.TryParse("gap 0", out _, out var gapErr2));
        Assert.NotNull(gapErr2);
        Assert.False(ConsoleCommandParser.TryParse("gap -5", out _, out var gapErr3));
        Assert.NotNull(gapErr3);
        Assert.False(ConsoleCommandParser.TryParse("gap abc", out _, out var gapErr4));
        Assert.NotNull(gapErr4);

        // Comando sconosciuto
        Assert.False(ConsoleCommandParser.TryParse("foobar", out _, out var unknownErr));
        Assert.NotNull(unknownErr);
    }

    [Fact]
    [Trait("Req", "PN-02")]
    [Trait("Req", "TR-03")]
    [Trait("Req", "TR-06")]
    [Trait("Req", "D-19")]
    public async Task SimulatedStation_EndToEndSessionFlow_ReqGrantGameGapStaffEndSettleAutoCleanup()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = CreateHost(time);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (panelHttp, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _panelHttp = panelHttp;
        var ct = TestContext.Current.CancellationToken;

        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        // Piano 035: il tempo parte solo per una voce Game assegnata alla postazione.
        await CatalogSeed.AddItemAsync(factory, CatalogSeed.DefaultGameId, CatalogItemKind.Game, [enrolled.StationId], matchers: FortniteMatchers);
        await using var harness = CreateStationHarness(factory, enrolled.Token, time, autoCleanup: true);

        await harness.Station.StartAsync(ct);
        Assert.Equal(StationState.Ready, harness.Station.State);
        Assert.Equal(StationState.Ready, await GetDbStationStateAsync(factory, enrolled.StationId, ct));
        Assert.Contains(harness.Station.Catalog, i => i.Id == CatalogSeed.DefaultGameId);

        // 1. req -> AccessRequested
        var reqAck = await harness.Station.RequestAccessAsync(ct);
        Assert.Empty(reqAck.Rejected);
        Assert.Equal(StationState.AccessRequested, harness.Station.State);

        var pendingReqId = await factory.WithDbAsync(db => db.AccessRequests.AsNoTracking()
            .Where(r => r.StationId == enrolled.StationId && r.Status == AccessRequestStatus.Pending)
            .Select(r => r.Id)
            .SingleAsync(ct));

        // 2. Pannello accetta -> GrantAccess -> SessionOpen
        Guid sessionId;
        using (var acceptRes = await SendPanelPostAsync(panelHttp, csrf, $"/api/access-requests/{pendingReqId:D}/accept", null, ct))
        {
            Assert.Equal(HttpStatusCode.OK, acceptRes.StatusCode);
            using var doc = JsonDocument.Parse(await acceptRes.Content.ReadAsStringAsync(ct));
            sessionId = doc.RootElement.GetProperty("sessionId").GetGuid();
        }

        await WaitUntilAsync(() => harness.Station.State == StationState.SessionOpen && harness.Station.OpenSessionId == sessionId, ct);

        // 3. game -> FirstGameStarted -> InGame
        time.Advance(TimeSpan.FromMinutes(1));
        var gameAck = await harness.Station.StartGameAsync(null, ct);
        Assert.NotNull(gameAck);
        Assert.Empty(gameAck.Rejected);
        Assert.Equal(StationState.InGame, harness.Station.State);
        Assert.StartsWith("Valorant", harness.Station.ForegroundApp, StringComparison.Ordinal);
        Assert.Equal(StationState.InGame, await GetDbStationStateAsync(factory, enrolled.StationId, ct));

        // 4. gap 10 -> GapDetected + Alert SessionGap (11 min < 15 min idle timeout pannello, >= 10 min per gap 10)
        time.Advance(TimeSpan.FromMinutes(11));
        var gapAck = await harness.Station.ReportGapAsync(10, ct);
        Assert.NotNull(gapAck);
        Assert.Empty(gapAck.Rejected);

        // 5. staff -> Alert StaffCall
        await harness.Station.ReportStaffCallAsync("Serve assistenza controller", ct);

        // 6. stop + end -> Closing
        var stopAck = await harness.Station.StopGameAsync(ct);
        Assert.NotNull(stopAck);
        Assert.Empty(stopAck.Rejected);
        Assert.Null(harness.Station.ForegroundApp);

        var endAck = await harness.Station.RequestCloseSessionAsync(ct);
        Assert.NotNull(endAck);
        Assert.Empty(endAck.Rejected);
        Assert.Equal(StationState.Closing, harness.Station.State);

        // 7. Pannello chiude il conto (settle) -> BeginCleanup -> auto-cleanup -> Ready
        using (var settleRes = await SendPanelPostAsync(panelHttp, csrf, $"/api/sessions/{sessionId:D}/settle", new { paid = true }, ct))
        {
            Assert.Equal(HttpStatusCode.OK, settleRes.StatusCode);
        }

        await WaitUntilAsync(() => harness.Station.State == StationState.Ready, ct);
        Assert.Equal(StationState.Ready, await GetDbStationStateAsync(factory, enrolled.StationId, ct));

        // Verifica avvisi (SessionGap + StaffCall) e conto salvato sul server
        var alerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == enrolled.StationId)
            .Select(a => a.Type)
            .ToListAsync(ct));
        Assert.Contains(AlertType.SessionGap, alerts);
        Assert.Contains(AlertType.StaffCall, alerts);

        var session = await factory.WithDbAsync(db => db.Sessions.AsNoTracking()
            .SingleAsync(s => s.Id == sessionId, ct));
        Assert.Equal(SessionStatus.Closed, session.Status);
        Assert.Equal(PaymentStatus.Paid, session.PaymentStatus);
        Assert.True(session.AmountCents > 0);

        // Il token non deve mai comparire nell'output console
        Assert.DoesNotContain(enrolled.Token, harness.Output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "AG-03")]
    [Trait("Req", "PN-03")]
    [Trait("Req", "SC-10")]
    public async Task SimulatedStation_ServerCommandsAndManualCleanup_CompleteSucceededWithCoherentState()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = CreateHost(time);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (panelHttp, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _panelHttp = panelHttp;
        var ct = TestContext.Current.CancellationToken;

        var enrolled = await FakeAgent.EnrollAsync(factory, 2);
        await using var harness = CreateStationHarness(factory, enrolled.Token, time, autoCleanup: false);

        // Con autoCleanup = false, al boot arriva in Cleaning; completiamo con clean-ok.
        await harness.Station.StartAsync(ct);
        Assert.Equal(StationState.Cleaning, harness.Station.State);

        var cleanFailAck = await harness.Station.ReportCleanupFailedAsync("disk-locked", ct);
        Assert.Empty(cleanFailAck.Rejected);
        Assert.Equal(StationState.Blocked, harness.Station.State);

        // Pannello invia RetryCleanup -> Cleaning -> clean-ok -> Ready
        var retryCmdId = await IssueStationCommandAsync(panelHttp, csrf, enrolled.StationId, "RetryCleanup", null, ct);
        await WaitUntilAsync(() => harness.Station.State == StationState.Cleaning, ct);
        await WaitForCommandSucceededAsync(factory, retryCmdId, ct);

        var cleanOkAck = await harness.Station.ReportCleanupSucceededAsync(ct);
        Assert.Empty(cleanOkAck.Rejected);
        Assert.Equal(StationState.Ready, harness.Station.State);

        // ShowMessage
        var msgCmdId = await IssueStationCommandAsync(panelHttp, csrf, enrolled.StationId, "ShowMessage", new { text = "Torneo tra 5 minuti!" }, ct);
        await WaitForCommandSucceededAsync(factory, msgCmdId, ct);
        Assert.Contains("[MESSAGGIO DAL GESTORE] Torneo tra 5 minuti!", harness.Output.ToString(), StringComparison.Ordinal);

        // OpenSession -> PauseSession -> ResumeSession -> EndSession -> Settle -> clean-ok
        Guid sessionId;
        using (var openRes = await SendPanelPostAsync(panelHttp, csrf, $"/api/stations/{enrolled.StationId:D}/sessions", null, ct))
        {
            Assert.Equal(HttpStatusCode.Created, openRes.StatusCode);
            using var doc = JsonDocument.Parse(await openRes.Content.ReadAsStringAsync(ct));
            sessionId = doc.RootElement.GetProperty("sessionId").GetGuid();
        }

        await WaitUntilAsync(() => harness.Station.State == StationState.SessionOpen, ct);

        using (var pauseRes = await SendPanelPostAsync(panelHttp, csrf, $"/api/sessions/{sessionId:D}/pause", null, ct))
        {
            Assert.Equal(HttpStatusCode.OK, pauseRes.StatusCode);
        }

        await WaitUntilAsync(() => harness.Station.IsPaused, ct);

        using (var resumeRes = await SendPanelPostAsync(panelHttp, csrf, $"/api/sessions/{sessionId:D}/resume", null, ct))
        {
            Assert.Equal(HttpStatusCode.OK, resumeRes.StatusCode);
        }

        await WaitUntilAsync(() => !harness.Station.IsPaused, ct);

        using (var endRes = await SendPanelPostAsync(panelHttp, csrf, $"/api/sessions/{sessionId:D}/end", null, ct))
        {
            Assert.Equal(HttpStatusCode.OK, endRes.StatusCode);
        }

        await WaitUntilAsync(() => harness.Station.State == StationState.Closing, ct);

        using (var settleRes = await SendPanelPostAsync(panelHttp, csrf, $"/api/sessions/{sessionId:D}/settle", new { paid = true }, ct))
        {
            Assert.Equal(HttpStatusCode.OK, settleRes.StatusCode);
        }

        await WaitUntilAsync(() => harness.Station.State == StationState.Cleaning, ct);
        Assert.Empty((await harness.Station.ReportCleanupSucceededAsync(ct)).Rejected);
        Assert.Equal(StationState.Ready, harness.Station.State);

        // Lock
        var lockCmdId = await IssueStationCommandAsync(panelHttp, csrf, enrolled.StationId, "Lock", null, ct);
        await WaitForCommandSucceededAsync(factory, lockCmdId, ct);
        Assert.Equal(StationState.Ready, harness.Station.State);

        // EnterMaintenance -> ExitMaintenance -> clean-ok
        var enterMaintCmdId = await IssueStationCommandAsync(panelHttp, csrf, enrolled.StationId, "EnterMaintenance", null, ct);
        await WaitForCommandSucceededAsync(factory, enterMaintCmdId, ct);
        await WaitUntilAsync(() => harness.Station.State == StationState.Maintenance, ct);

        var exitMaintCmdId = await IssueStationCommandAsync(panelHttp, csrf, enrolled.StationId, "ExitMaintenance", null, ct);
        await WaitForCommandSucceededAsync(factory, exitMaintCmdId, ct);
        await WaitUntilAsync(() => harness.Station.State == StationState.Cleaning, ct);
        Assert.Empty((await harness.Station.ReportCleanupSucceededAsync(ct)).Rejected);
        Assert.Equal(StationState.Ready, harness.Station.State);

        // Shutdown -> Off + ShutdownRequested(false)
        var shutdownCmdId = await IssueStationCommandAsync(panelHttp, csrf, enrolled.StationId, "Shutdown", null, ct);
        await WaitForCommandSucceededAsync(factory, shutdownCmdId, ct);
        var isRestart = await harness.Station.ShutdownRequested.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.False(isRestart);
        Assert.Equal(StationState.Off, harness.Station.State);
    }

    // Piano 035, criterio 7: 'game' sceglie solo voci Game; 'app' manda un GameStarted non fatturabile.
    [Fact]
    [Trait("Req", "TR-03")]
    public async Task SimulatedStation_LauncherOnlyCatalog_GameSendsNothing_AppDoesNotStartTime()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = CreateHost(time);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (panelHttp, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _panelHttp = panelHttp;
        var ct = TestContext.Current.CancellationToken;

        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        var launcherId = await CatalogSeed.AddItemAsync(
            factory, Guid.CreateVersion7(TestData.T0), CatalogItemKind.Launcher, [enrolled.StationId], matchers: ["steam.exe"]);
        await using var harness = CreateStationHarness(factory, enrolled.Token, time, autoCleanup: true);
        await harness.Station.StartAsync(ct);
        Assert.Single(harness.Station.Catalog);

        Guid sessionId;
        using (var openRes = await SendPanelPostAsync(panelHttp, csrf, $"/api/stations/{enrolled.StationId:D}/sessions", null, ct))
        {
            Assert.Equal(HttpStatusCode.Created, openRes.StatusCode);
            using var doc = JsonDocument.Parse(await openRes.Content.ReadAsStringAsync(ct));
            sessionId = doc.RootElement.GetProperty("sessionId").GetGuid();
        }

        await WaitUntilAsync(() => harness.Station.State == StationState.SessionOpen && harness.Station.OpenSessionId == sessionId, ct);

        // game: nessun gioco nel catalogo -> nessun evento.
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(await harness.Station.StartGameAsync(null, ct));
        Assert.Contains("Nessun gioco nel catalogo: aggiungine uno dal pannello", harness.Output.ToString(), StringComparison.Ordinal);
        Assert.False(await factory.WithDbAsync(db => db.SessionEvents.AsNoTracking()
            .AnyAsync(e => e.SessionId == sessionId && (e.Type == SessionEventType.GameStarted || e.Type == SessionEventType.FirstGameStarted), ct)));

        // app 1 (via console): GameStarted salvato, tempo non partito, stato SessionOpen.
        using var scriptInput = new StringReader("app 1\nquit\n");
        using var scriptOutput = new StringWriter();
        await ConsoleCommandLoop.RunAsync(harness.Station, scriptInput, scriptOutput, ct).WaitAsync(TimeSpan.FromSeconds(10), ct);

        Assert.Contains("il tempo non parte", harness.Output.ToString(), StringComparison.Ordinal);
        Assert.Equal(StationState.SessionOpen, harness.Station.State);
        Assert.Equal(StationState.SessionOpen, await GetDbStationStateAsync(factory, enrolled.StationId, ct));
        var saved = await factory.WithDbAsync(db => db.SessionEvents.AsNoTracking()
            .Where(e => e.SessionId == sessionId && (e.Type == SessionEventType.GameStarted || e.Type == SessionEventType.FirstGameStarted))
            .ToListAsync(ct));
        Assert.Equal(SessionEventType.GameStarted, Assert.Single(saved).Type);
        Assert.Contains(launcherId.ToString(), saved[0].PayloadJson!, StringComparison.OrdinalIgnoreCase);
        Assert.True(await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .AnyAsync(a => a.Action == AuditActions.SessionGameStartedNotBillable && a.TargetId == sessionId.ToString(), ct)));
    }

    [Fact]
    [Trait("Req", "FE-09")]
    [Trait("Req", "FE-10")]
    public async Task SimulatedStation_CatalogChanged_DownloadsCatalogAndReportsInstalled()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = CreateHost(time);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (panelHttp, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _panelHttp = panelHttp;
        var ct = TestContext.Current.CancellationToken;

        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        await using var harness = CreateStationHarness(factory, enrolled.Token, time, autoCleanup: true);

        await harness.Station.StartAsync(ct);
        Assert.Empty(harness.Station.Catalog);

        // Il pannello crea una voce del catalogo assegnata a PC 1 mentre FakeAgent e' online.
        Guid itemId;
        using (var createRes = await SendPanelPostAsync(panelHttp, csrf, "/api/catalog", new
        {
            name = "Fortnite",
            kind = "Game",
            launcher = "Epic",
            launchCommand = "com.epicgames.launcher://apps/Fortnite?action=launch",
            executableMatchers = FortniteMatchers,
            stationIds = new[] { enrolled.StationId },
        }, ct))
        {
            Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
            using var doc = JsonDocument.Parse(await createRes.Content.ReadAsStringAsync(ct));
            itemId = doc.RootElement.GetProperty("id").GetGuid();
        }

        // FakeAgent riceve CatalogChanged, riscarica GET /agent/catalog e aggiorna StationInstalledItems.
        await WaitUntilAsync(() => harness.Station.Catalog.Any(i => i.Id == itemId), ct);

        await WaitUntilAsync(async () =>
        {
            return await factory.WithDbAsync(db => db.StationInstalledItems.AsNoTracking()
                .AnyAsync(r => r.StationId == enrolled.StationId && r.CatalogItemId == itemId && r.IsInstalled, ct));
        }, ct);

        Assert.Equal(1L, harness.Station.CatalogVersion);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public async Task SimulatedStation_NonInteractiveAndConsoleLoop_ExitCleanlyOnCancelOrQuit()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = CreateHost(time);
        var ct = TestContext.Current.CancellationToken;

        var enrolled = await FakeAgent.EnrollAsync(factory, 3);
        await using var harness = CreateStationHarness(factory, enrolled.Token, time, autoCleanup: true);
        await harness.Station.StartAsync(ct);

        // 1. Modalita' non interattiva: cancellazione pulita del loop heartbeat senza bloccarsi su stdin.
        using (var stopCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var heartbeatTask = harness.Station.RunHeartbeatLoopAsync(stopCts.Token);
            await stopCts.CancelAsync();
            await heartbeatTask.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.True(heartbeatTask.IsCompletedSuccessfully);
        }

        // 2. ConsoleCommandLoop interattivo con script su TextReader: help -> status -> cancel -> quit.
        using var scriptInput = new StringReader("help\nstatus\nreq\ncancel\nquit\n");
        using var scriptOutput = new StringWriter();
        await ConsoleCommandLoop.RunAsync(harness.Station, scriptInput, scriptOutput, ct).WaitAsync(TimeSpan.FromSeconds(5), ct);

        var text = scriptOutput.ToString();
        Assert.Contains("Comandi disponibili:", text, StringComparison.Ordinal);
        Assert.Contains("Stato: Ready", text, StringComparison.Ordinal);
        Assert.Equal(StationState.Ready, harness.Station.State);
        Assert.DoesNotContain(enrolled.Token, text, StringComparison.Ordinal);
    }

    private static UnderdomeServerFactory CreateHost(TimerTimeProvider time)
        => PanelAuthTestHost.Create(
            time,
            extraSettings: new Dictionary<string, string?>
            {
                ["Agents:HubClientTimeoutSeconds"] = "3600",
                ["Agents:OfflineAfterSeconds"] = "3600",
            });

    private static StationHarness CreateStationHarness(
        UnderdomeServerFactory factory,
        string token,
        TimeProvider time,
        bool autoCleanup)
    {
        var server = factory.Server;
        var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, AgentProtocol.HubPath), o =>
            {
                o.Transports = HttpTransportType.WebSockets;
                o.SkipNegotiation = true;
                o.HttpMessageHandlerFactory = _ => server.CreateHandler();
                o.WebSocketFactory = async (context, cancellationToken) =>
                {
                    var client = server.CreateWebSocketClient();
                    client.ConfigureRequest = request =>
                    {
                        request.Headers.Authorization = "Bearer " + token;
                    };
                    return await client.ConnectAsync(context.Uri, cancellationToken);
                };
            })
            .Build();

        var http = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var output = new StringWriter();
        var station = new SimulatedStation(
            hub,
            http,
            FakeAgent.DefaultMac,
            autoCleanup: autoCleanup,
            autoCleanupDelay: TimeSpan.Zero,
            restartDelay: TimeSpan.Zero,
            timeProvider: time,
            output: output);

        return new StationHarness(station, hub, http, output);
    }

    private static async Task<HttpResponseMessage> SendPanelPostAsync(
        HttpClient panelHttp,
        string csrf,
        string path,
        object? body,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path);
        req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
        if (body is not null)
        {
            req.Content = JsonContent.Create(body);
        }

        return await panelHttp.SendAsync(req, ct);
    }

    private static async Task<Guid> IssueStationCommandAsync(
        HttpClient panelHttp,
        string csrf,
        Guid stationId,
        string type,
        object? payload,
        CancellationToken ct)
    {
        using var res = await SendPanelPostAsync(
            panelHttp,
            csrf,
            $"/api/stations/{stationId:D}/commands",
            new { type, payload },
            ct);
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        return doc.RootElement.GetProperty("commandId").GetGuid();
    }

    private static async Task WaitForCommandSucceededAsync(UnderdomeServerFactory factory, Guid commandId, CancellationToken ct)
    {
        await WaitUntilAsync(async () =>
        {
            var status = await factory.WithDbAsync(db => db.Commands.AsNoTracking()
                .Where(c => c.Id == commandId)
                .Select(c => c.Status)
                .SingleAsync(ct));
            return status == CommandStatus.Succeeded;
        }, ct);
    }

    private static Task<StationState> GetDbStationStateAsync(UnderdomeServerFactory factory, Guid stationId, CancellationToken ct)
        => factory.WithDbAsync(db => db.Stations.AsNoTracking()
            .Where(s => s.Id == stationId)
            .Select(s => s.CurrentState)
            .SingleAsync(ct));

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(25, ct);
        }

        Assert.True(condition(), "Condizione attesa non raggiunta entro il timeout.");
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(25, ct);
        }

        Assert.True(await condition(), "Condizione asincrona attesa non raggiunta entro il timeout.");
    }

    private sealed class StationHarness(SimulatedStation station, HubConnection hub, HttpClient http, StringWriter output) : IAsyncDisposable
    {
        public SimulatedStation Station { get; } = station;

        public StringWriter Output { get; } = output;

        public async ValueTask DisposeAsync()
        {
            await Station.DisposeAsync();
            await hub.DisposeAsync();
            http.Dispose();
            await Output.DisposeAsync();
        }
    }
}
