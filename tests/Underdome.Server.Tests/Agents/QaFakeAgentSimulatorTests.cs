using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Sessions;
using Underdome.Server.Agents;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Panel;
using Underdome.Server.Tests.Support;
using Underdome.Tools.FakeAgent;

namespace Underdome.Server.Tests.Agents;

// Req: SC-13, CV-01, CV-02, CV-03, AG-02, AG-03, AG-04, FE-09, FE-10, PN-01, PN-02, PN-03, PN-05, TR-03, TR-04, TR-06, NF-09
// Verifica indipendente qa-engineer del Piano 021 (simulatore interattivo tools/Underdome.FakeAgent).
public sealed class QaFakeAgentSimulatorTests
{
    private static readonly string[] FortniteMatchers = ["FortniteClient-Win64-Shipping.exe"];
    private static readonly string[] ValorantMatchers = ["VALORANT-Win64-Shipping.exe"];

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-09")]
    public void FakeAgentOptions_RetrocompatibilityAndEdgeCases_ValidatesAllFlags()
    {
        // Retrocompatibilita' M2: solo --server, --code, --mac, --ca (default AutoCleanup=true, Interactive=true)
        var legacy = FakeAgentOptions.Parse([
            "--server", "https://192.168.1.10:5443",
            "--code", "ABCD-EFGH",
            "--mac", "AA-BB-CC-DD-EE-FF",
            "--ca", @"C:\certs\root.cer",
        ]);

        Assert.Equal(new Uri("https://192.168.1.10:5443"), legacy.Server);
        Assert.Equal("ABCD-EFGH", legacy.Code);
        Assert.Equal("AA-BB-CC-DD-EE-FF", legacy.MacAddress);
        Assert.Equal(@"C:\certs\root.cer", legacy.CaFile);
        Assert.False(legacy.TrustDevelopmentCertificate);
        Assert.Null(legacy.TokenFile);
        Assert.True(legacy.AutoCleanup);
        Assert.True(legacy.Interactive);

        // Default MAC + combinazione --code e --token-file + override --auto-cleanup
        var combined = FakeAgentOptions.Parse([
            "--server", "https://127.0.0.1:5443",
            "--code", "WXYZ-1234",
            "--token-file", @"C:\dev\pc1.tok",
            "--no-auto-cleanup",
            "--auto-cleanup", "true",
            "--trust-dev-certificate",
        ]);

        Assert.Equal("02-00-00-00-00-01", combined.MacAddress);
        Assert.Equal("WXYZ-1234", combined.Code);
        Assert.Equal(@"C:\dev\pc1.tok", combined.TokenFile);
        Assert.True(combined.AutoCleanup);
        Assert.True(combined.TrustDevelopmentCertificate);

        // Loopback IPv6 accettato con --trust-dev-certificate
        var ipv6Loopback = FakeAgentOptions.Parse([
            "--server", "https://[::1]:5443",
            "--token-file", @"C:\dev\pc1.tok",
            "--trust-dev-certificate",
        ]);
        Assert.True(ipv6Loopback.TrustDevelopmentCertificate);

        // Prove negative: HTTPS obbligatorio anche con --token-file, flag sconosciuto, valori mancanti/vuoti
        Assert.Throws<ArgumentException>(() => FakeAgentOptions.Parse([
            "--server", "http://localhost:5443",
            "--token-file", @"C:\dev\pc1.tok",
        ]));
        Assert.Throws<ArgumentException>(() => FakeAgentOptions.Parse([
            "--code", "ABCD-EFGH",
        ]));
        Assert.Throws<ArgumentException>(() => FakeAgentOptions.Parse([
            "--server", "https://localhost:5443",
            "--code", "ABCD-EFGH",
            "--unknown-flag",
        ]));
        Assert.Throws<ArgumentException>(() => FakeAgentOptions.Parse([
            "--server", "https://localhost:5443",
            "--token-file",
        ]));
        Assert.Throws<ArgumentException>(() => FakeAgentOptions.Parse([
            "--server", "https://localhost:5443",
            "--code", "ABCD-EFGH",
            "--auto-cleanup",
        ]));
        Assert.Throws<ArgumentException>(() => FakeAgentOptions.Parse([
            "--server", "https://localhost:5443",
            "--code", "   ",
        ]));
        Assert.Throws<ArgumentException>(() => FakeAgentOptions.Parse([
            "--server", "https://localhost:5443",
            "--code", "ABCD-EFGH",
            "--mac", "   ",
        ]));
        Assert.Throws<ArgumentException>(() => FakeAgentOptions.Parse([
            "--server", "https://localhost:5443",
            "--code", "ABCD-EFGH",
            "--ca", "   ",
        ]));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void DevTokenStore_AtomicOverwriteCorruptAndInvalidInputs_HandlesSafely()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.EndsWith(
            Path.Combine("Underdome", "FakeAgent.Dev"),
            DevTokenStore.DefaultDirectory,
            StringComparison.OrdinalIgnoreCase);

        using var temp = new TempDirectory("qa-fake-agent-token");
        var tokenPath = Path.Combine(temp.Path, "pc2.dpapi");
        const string tokenV1 = "ud_tok_first_secret_value_111111";
        const string tokenV2 = "ud_tok_second_secret_value_222222";

        // File inesistente: Load lancia FileNotFoundException, TryLoad restituisce false
        Assert.Throws<FileNotFoundException>(() => DevTokenStore.Load(tokenPath));
        Assert.False(DevTokenStore.TryLoad(tokenPath, out var missing));
        Assert.Null(missing);

        // Salvataggio e sovrascrittura atomica senza residui .tmp e senza plaintext
        DevTokenStore.Save(tokenPath, tokenV1);
        DevTokenStore.Save(tokenPath, tokenV2);

        Assert.Equal(tokenV2, DevTokenStore.Load(tokenPath));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));

        var raw = File.ReadAllBytes(tokenPath);
        Assert.Equal(-1, raw.AsSpan().IndexOf(Encoding.UTF8.GetBytes(tokenV1)));
        Assert.Equal(-1, raw.AsSpan().IndexOf(Encoding.UTF8.GetBytes(tokenV2)));
        Assert.Equal(-1, raw.AsSpan().IndexOf(Encoding.Unicode.GetBytes(tokenV2)));

        // File corrotto: anche TryLoad propaga CryptographicException (non nasconde corruzione)
        var corruptPath = Path.Combine(temp.Path, "corrupt.dpapi");
        File.WriteAllBytes(corruptPath, [0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0x01]);
        Assert.Throws<CryptographicException>(() => DevTokenStore.TryLoad(corruptPath, out _));

        // Argomenti non validi
        Assert.ThrowsAny<ArgumentException>(() => DevTokenStore.Save("  ", tokenV1));
        Assert.ThrowsAny<ArgumentException>(() => DevTokenStore.Save(tokenPath, "  "));
        Assert.ThrowsAny<ArgumentException>(() => DevTokenStore.Load("  "));
        Assert.ThrowsAny<ArgumentException>(() => DevTokenStore.TryLoad("  ", out _));
    }

    [Fact]
    [Trait("Req", "CV-01")]
    [Trait("Req", "TR-06")]
    public void ConsoleCommandParser_AliasesAndMalformedInputs_HandlesAllCommands()
    {
        Assert.True(ConsoleCommandParser.TryParse("?", out var helpAlias, out var err));
        Assert.Null(err);
        Assert.Equal(ConsoleCommandKind.Help, helpAlias!.Kind);

        Assert.True(ConsoleCommandParser.TryParse("EXIT", out var quitAlias, out _));
        Assert.Equal(ConsoleCommandKind.Quit, quitAlias!.Kind);

        Assert.True(ConsoleCommandParser.TryParse("  game   Counter-Strike 2  ", out var gameWithSpaces, out _));
        Assert.Equal(ConsoleCommandKind.StartGame, gameWithSpaces!.Kind);
        Assert.Equal("Counter-Strike 2", gameWithSpaces.Argument);

        Assert.True(ConsoleCommandParser.TryParse("game", out var defaultGame, out _));
        Assert.Equal(ConsoleCommandKind.StartGame, defaultGame!.Kind);
        Assert.Null(defaultGame.Argument);

        Assert.True(ConsoleCommandParser.TryParse("staff", out var defaultStaff, out _));
        Assert.Equal(ConsoleCommandKind.StaffCall, defaultStaff!.Kind);
        Assert.Null(defaultStaff.Argument);

        Assert.True(ConsoleCommandParser.TryParse("clean-fail", out var defaultCleanFail, out _));
        Assert.Equal(ConsoleCommandKind.CleanupFail, defaultCleanFail!.Kind);
        Assert.Null(defaultCleanFail.Argument);

        // Input nullo o vuoto -> false senza errore
        Assert.False(ConsoleCommandParser.TryParse(null, out var nullCmd, out var nullErr));
        Assert.Null(nullCmd);
        Assert.Null(nullErr);

        // Overflow numerico su gap -> false con errore
        Assert.False(ConsoleCommandParser.TryParse("gap 99999999999999999999", out _, out var overflowErr));
        Assert.NotNull(overflowErr);
    }

    [Fact]
    [Trait("Req", "AG-02")]
    [Trait("Req", "CV-01")]
    public async Task SimulatedStation_ReconnectResumesMonotonicSequenceFromServerLastSequence()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = CreateHost(time);
        var ct = TestContext.Current.CancellationToken;

        var enrolled = await FakeAgent.EnrollAsync(factory, 1);

        long sequenceAfterFirstRun;
        await using (var first = CreateStationHarness(factory, enrolled.Token, time, autoCleanup: true))
        {
            await first.Station.StartAsync(ct);
            Assert.Equal(StationState.Ready, first.Station.State);

            var reqAck = await first.Station.RequestAccessAsync(ct);
            Assert.Empty(reqAck.Rejected);
            var cancelAck = await first.Station.CancelAccessAsync(ct);
            Assert.Empty(cancelAck.Rejected);

            sequenceAfterFirstRun = first.Station.LastSequence;
            Assert.True(sequenceAfterFirstRun >= 4);
        }

        // Seconda connessione sulla stessa postazione: riparte da ServerLastSequence + 1 senza rifiuti
        await using var second = CreateStationHarness(factory, enrolled.Token, time, autoCleanup: true);
        var hello = await second.Station.StartAsync(ct);

        Assert.Equal(sequenceAfterFirstRun, hello.ServerLastSequence);
        Assert.Equal(StationState.Ready, second.Station.State);
        Assert.True(second.Station.LastSequence >= sequenceAfterFirstRun);

        var seqBefore = second.Station.LastSequence;
        var req2 = await second.Station.RequestAccessAsync(ct);
        Assert.Empty(req2.Rejected);
        Assert.Equal(seqBefore + 1, second.Station.LastSequence);

        var cancel2 = await second.Station.CancelAccessAsync(ct);
        Assert.Empty(cancel2.Rejected);
        Assert.Equal(seqBefore + 2, second.Station.LastSequence);
    }

    [Fact]
    [Trait("Req", "TR-03")]
    [Trait("Req", "TR-04")]
    [Trait("Req", "AG-03")]
    [Trait("Req", "FE-09")]
    public async Task SimulatedStation_GameSwitchingByCatalogIndexAndName_FirstGameThenGameStartedAndCloseApp()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = CreateHost(time);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (panelHttp, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _panelHttp = panelHttp;
        var ct = TestContext.Current.CancellationToken;

        var enrolled = await FakeAgent.EnrollAsync(factory, 1);

        // Crea 2 giochi nel catalogo prima dell'avvio dell'agente
        var fortniteId = await CreateCatalogGameAsync(panelHttp, csrf, "Fortnite", "Epic", "com.epicgames.launcher://apps/Fortnite?action=launch", FortniteMatchers, enrolled.StationId, ct);
        var valorantId = await CreateCatalogGameAsync(panelHttp, csrf, "Valorant", "Riot", "riotclient://launch-product=valorant", ValorantMatchers, enrolled.StationId, ct);

        await using var harness = CreateStationHarness(factory, enrolled.Token, time, autoCleanup: true);
        await harness.Station.StartAsync(ct);

        Assert.Equal(2, harness.Station.Catalog.Count);

        // Pannello apre una sessione
        Guid sessionId;
        using (var openRes = await SendPanelPostAsync(panelHttp, csrf, $"/api/stations/{enrolled.StationId:D}/sessions", null, ct))
        {
            Assert.Equal(HttpStatusCode.Created, openRes.StatusCode);
            using var doc = JsonDocument.Parse(await openRes.Content.ReadAsStringAsync(ct));
            sessionId = doc.RootElement.GetProperty("sessionId").GetGuid();
        }

        await WaitUntilAsync(() => harness.Station.State == StationState.SessionOpen && harness.Station.OpenSessionId == sessionId, ct);

        // Primo gioco per indice ("1") -> FirstGameStarted
        var firstAck = await harness.Station.StartGameAsync("1", ct);
        Assert.NotNull(firstAck);
        Assert.Empty(firstAck.Rejected);
        Assert.Equal(StationState.InGame, harness.Station.State);
        Assert.Equal("Fortnite", harness.Station.ForegroundApp);
        Assert.Equal(fortniteId, harness.Station.RunningCatalogItemId);

        // Secondo gioco per nome parziale ("valor") -> GameStarted (non FirstGameStarted)
        time.Advance(TimeSpan.FromMinutes(2));
        var secondAck = await harness.Station.StartGameAsync("valor", ct);
        Assert.NotNull(secondAck);
        Assert.Empty(secondAck.Rejected);
        Assert.Equal("Valorant", harness.Station.ForegroundApp);
        Assert.Equal(valorantId, harness.Station.RunningCatalogItemId);

        // Comando server CloseApp -> CommandResult(Succeeded), invia GameStopped e azzera ForegroundApp
        var closeCmdId = await IssueStationCommandAsync(
            panelHttp,
            csrf,
            enrolled.StationId,
            "CloseApp",
            new { catalogItemId = valorantId },
            ct);

        await WaitForCommandSucceededAsync(factory, closeCmdId, ct);
        await WaitUntilAsync(() => harness.Station.ForegroundApp is null && harness.Station.RunningCatalogItemId is null, ct);

        // Il simulatore manda CommandResult e solo dopo l'evento GameStopped: si aspetta che l'evento sia salvato
        // prima di leggere la sequenza (corsa del test, non del server; QA M5).
        await WaitUntilAsync(
            () => factory.WithDbAsync(db => db.SessionEvents.AsNoTracking()
                .AnyAsync(e => e.SessionId == sessionId && e.Type == SessionEventType.GameStopped, ct)),
            ct);

        // Verifica sul DB: sequenza eventi FirstGameStarted -> GameStarted -> GameStopped
        var sessionEvents = await factory.WithDbAsync(db => db.SessionEvents.AsNoTracking()
            .Where(e => e.SessionId == sessionId)
            .OrderBy(e => e.OccurredAt)
            .Select(e => e.Type)
            .ToListAsync(ct));

        Assert.Contains(SessionEventType.FirstGameStarted, sessionEvents);
        Assert.Contains(SessionEventType.GameStarted, sessionEvents);
        Assert.Contains(SessionEventType.GameStopped, sessionEvents);
    }

    [Fact]
    [Trait("Req", "CV-02")]
    [Trait("Req", "AG-03")]
    [Trait("Req", "PN-02")]
    [Trait("Req", "PN-03")]
    public async Task SimulatedStation_DenyAccessAndRestartCommand_CompleteSucceededAndSignalRestart()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = CreateHost(time);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (panelHttp, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _panelHttp = panelHttp;
        var ct = TestContext.Current.CancellationToken;

        var enrolled = await FakeAgent.EnrollAsync(factory, 4);
        await using var harness = CreateStationHarness(factory, enrolled.Token, time, autoCleanup: true);
        await harness.Station.StartAsync(ct);

        // req -> pannello rifiuta -> DenyAccess -> Ready
        var reqAck = await harness.Station.RequestAccessAsync(ct);
        Assert.Empty(reqAck.Rejected);
        Assert.Equal(StationState.AccessRequested, harness.Station.State);

        var reqId = await factory.WithDbAsync(db => db.AccessRequests.AsNoTracking()
            .Where(r => r.StationId == enrolled.StationId && r.Status == AccessRequestStatus.Pending)
            .Select(r => r.Id)
            .SingleAsync(ct));

        using (var rejectRes = await SendPanelPostAsync(panelHttp, csrf, $"/api/access-requests/{reqId:D}/reject", null, ct))
        {
            Assert.Equal(HttpStatusCode.OK, rejectRes.StatusCode);
        }

        await WaitUntilAsync(() => harness.Station.State == StationState.Ready, ct);
        Assert.Contains("DenyAccess (Rejected)", harness.Output.ToString(), StringComparison.Ordinal);

        // Restart -> CommandStatus.Succeeded, ShutdownRequested == true, stato Off
        var restartCmdId = await IssueStationCommandAsync(panelHttp, csrf, enrolled.StationId, "Restart", null, ct);
        await WaitForCommandSucceededAsync(factory, restartCmdId, ct);
        var shouldRestart = await harness.Station.ShutdownRequested.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.True(shouldRestart);
        Assert.Equal(StationState.Off, harness.Station.State);
        Assert.Contains("[RIAVVIO SIMULATO]", harness.Output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "CV-01")]
    [Trait("Req", "NF-09")]
    public async Task SimulatedStation_CommandsWithoutOpenSessionAndConsoleLoopErrors_DoNotCrashOrCorruptState()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = CreateHost(time);
        var ct = TestContext.Current.CancellationToken;

        var enrolled = await FakeAgent.EnrollAsync(factory, 5);
        await using var harness = CreateStationHarness(factory, enrolled.Token, time, autoCleanup: true);
        await harness.Station.StartAsync(ct);

        var seqBefore = harness.Station.LastSequence;
        Assert.Null(await harness.Station.StartGameAsync(null, ct));
        Assert.Null(await harness.Station.StopGameAsync(ct));
        Assert.Null(await harness.Station.RequestCloseSessionAsync(ct));
        Assert.Null(await harness.Station.ReportGapAsync(5, ct));
        Assert.Null(await harness.Station.ReportGapAsync(0, ct));
        Assert.Null(await harness.Station.ReportGapAsync(-3, ct));
        Assert.Equal(StationState.Ready, harness.Station.State);
        Assert.Equal(seqBefore, harness.Station.LastSequence);

        // ConsoleCommandLoop gestisce comandi errati, catalog, status e EOF senza eccezioni
        using var scriptInput = new StringReader("comando-ignoto\ngap 0\ncatalog\nstatus\n");
        using var scriptOutput = new StringWriter();
        await ConsoleCommandLoop.RunAsync(harness.Station, scriptInput, scriptOutput, ct).WaitAsync(TimeSpan.FromSeconds(5), ct);

        var text = scriptOutput.ToString();
        Assert.Contains("PC 5 [Ready]>", text, StringComparison.Ordinal);
        Assert.Contains("Comando sconosciuto", text, StringComparison.Ordinal);
        Assert.Contains("Uso: gap <minuti>", text, StringComparison.Ordinal);
        Assert.Contains("Catalogo vuoto.", text, StringComparison.Ordinal);
        Assert.DoesNotContain(enrolled.Token, text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "AG-03")]
    [Trait("Req", "AG-04")]
    [Trait("Req", "PN-01")]
    [Trait("Req", "PN-03")]
    public async Task SimulatedStation_ServerCommands_ReplySucceededAndHeartbeatCarriesCurrentStateAndGame()
    {
        // Criterio 3 del piano 021: oltre a CommandResult(Succeeded), l'heartbeat deve riportare
        // lo stato effettivo e il gioco in corso (non il Ready fisso di M2).
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = CreateHost(time);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (panelHttp, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _panelHttp = panelHttp;
        var ct = TestContext.Current.CancellationToken;
        var tracker = factory.Services.GetRequiredService<StationPresenceTracker>();

        var enrolled = await FakeAgent.EnrollAsync(factory, 6);
        var fortniteId = await CreateCatalogGameAsync(panelHttp, csrf, "Fortnite", "Epic", "com.epicgames.launcher://apps/Fortnite?action=launch", FortniteMatchers, enrolled.StationId, ct);

        await using var harness = CreateStationHarness(factory, enrolled.Token, time, autoCleanup: true);
        await harness.Station.StartAsync(ct);
        AssertHeartbeat(tracker, enrolled.StationId, StationState.Ready, null, null);

        // req -> accept (GrantAccess) -> heartbeat SessionOpen
        Assert.Empty((await harness.Station.RequestAccessAsync(ct)).Rejected);
        AssertHeartbeat(tracker, enrolled.StationId, StationState.AccessRequested, null, null);
        var reqId = await factory.WithDbAsync(db => db.AccessRequests.AsNoTracking()
            .Where(r => r.StationId == enrolled.StationId && r.Status == AccessRequestStatus.Pending)
            .Select(r => r.Id)
            .SingleAsync(ct));
        Guid sessionId;
        using (var acceptRes = await SendPanelPostAsync(panelHttp, csrf, $"/api/access-requests/{reqId:D}/accept", null, ct))
        {
            Assert.Equal(HttpStatusCode.OK, acceptRes.StatusCode);
            using var doc = JsonDocument.Parse(await acceptRes.Content.ReadAsStringAsync(ct));
            sessionId = doc.RootElement.GetProperty("sessionId").GetGuid();
        }

        await WaitUntilAsync(() => tracker.Get(enrolled.StationId).LastStatus?.State == StationState.SessionOpen, ct);
        Assert.Equal(sessionId, harness.Station.OpenSessionId);

        // game -> heartbeat InGame con ForegroundApp e RunningCatalogItemId
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Empty((await harness.Station.StartGameAsync(null, ct))!.Rejected);
        AssertHeartbeat(tracker, enrolled.StationId, StationState.InGame, "Fortnite", fortniteId);

        // CloseApp -> heartbeat senza gioco, stato invariato
        var closeCmdId = await IssueStationCommandAsync(panelHttp, csrf, enrolled.StationId, "CloseApp", new { catalogItemId = fortniteId }, ct);
        await WaitForCommandSucceededAsync(factory, closeCmdId, ct);
        await WaitUntilAsync(() => tracker.Get(enrolled.StationId).LastStatus is { ForegroundApp: null, RunningCatalogItemId: null }, ct);
        Assert.Equal(StationState.InGame, tracker.Get(enrolled.StationId).LastStatus!.State);

        // Termina dal pannello (EndSession) -> heartbeat Closing; settle (BeginCleanup) -> auto-cleanup -> Ready
        using (var endRes = await SendPanelPostAsync(panelHttp, csrf, $"/api/sessions/{sessionId:D}/end", null, ct))
        {
            Assert.Equal(HttpStatusCode.OK, endRes.StatusCode);
        }

        await WaitUntilAsync(() => tracker.Get(enrolled.StationId).LastStatus?.State == StationState.Closing, ct);

        using (var settleRes = await SendPanelPostAsync(panelHttp, csrf, $"/api/sessions/{sessionId:D}/settle", new { paid = false }, ct))
        {
            Assert.Equal(HttpStatusCode.OK, settleRes.StatusCode);
        }

        await WaitUntilAsync(() => tracker.Get(enrolled.StationId).LastStatus?.State == StationState.Ready, ct);
        Assert.Equal(StationState.Ready, harness.Station.State);

        // Tutti i comandi emessi verso la postazione risultano Succeeded (nessun Failed/Expired/pendente).
        await WaitUntilAsync(async () => await factory.WithDbAsync(db => db.Commands.AsNoTracking()
            .Where(c => c.StationId == enrolled.StationId)
            .AllAsync(c => c.Status == CommandStatus.Succeeded, ct)), ct);
        var commandTypes = await factory.WithDbAsync(db => db.Commands.AsNoTracking()
            .Where(c => c.StationId == enrolled.StationId)
            .Select(c => c.Type)
            .ToListAsync(ct));
        Assert.Contains(CommandType.GrantAccess, commandTypes);
        Assert.Contains(CommandType.CloseApp, commandTypes);
        Assert.Contains(CommandType.EndSession, commandTypes);
        Assert.Contains(CommandType.BeginCleanup, commandTypes);
        Assert.All(harness.Station.ReceivedCommands, c => Assert.Contains(c.Type, commandTypes));
    }

    [Fact]
    [Trait("Req", "CV-01")]
    [Trait("Req", "TR-03")]
    [Trait("Req", "TR-04")]
    [Trait("Req", "TR-06")]
    [Trait("Req", "PN-02")]
    [Trait("Req", "PN-05")]
    [Trait("Req", "SC-10")]
    public async Task ConsoleCommandLoop_TypedCommands_SendValidMonotonicEventsAcceptedByServer()
    {
        // Criterio 2 del piano 021 passando dalla console (testo digitato), non dai metodi diretti.
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = CreateHost(time);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (panelHttp, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _panelHttp = panelHttp;
        var ct = TestContext.Current.CancellationToken;

        var enrolled = await FakeAgent.EnrollAsync(factory, 8);
        // Piano 035: 'game' sceglie solo voci Game del catalogo assegnate alla postazione (TR-03).
        await CatalogSeed.AddGameAsync(factory, enrolled.StationId);
        await using var harness = CreateStationHarness(factory, enrolled.Token, time, autoCleanup: false);
        await harness.Station.StartAsync(ct);
        Assert.Equal(StationState.Cleaning, harness.Station.State);

        var sequences = new List<long> { harness.Station.LastSequence };
        var console = new StringWriter();

        async Task TypeAsync(string script)
        {
            using var input = new StringReader(script);
            await ConsoleCommandLoop.RunAsync(harness.Station, input, console, ct).WaitAsync(TimeSpan.FromSeconds(10), ct);
            sequences.Add(harness.Station.LastSequence);
        }

        // clean-fail -> Blocked con avviso CleanupFailed (SC-10)
        await TypeAsync("clean-fail disk-locked\n");
        Assert.Equal(StationState.Blocked, harness.Station.State);
        Assert.Equal(StationState.Blocked, await GetDbStationStateAsync(factory, enrolled.StationId, ct));

        var retryId = await IssueStationCommandAsync(panelHttp, csrf, enrolled.StationId, "RetryCleanup", null, ct);
        await WaitForCommandSucceededAsync(factory, retryId, ct);
        await WaitUntilAsync(() => harness.Station.State == StationState.Cleaning, ct);
        sequences.Add(harness.Station.LastSequence);

        // clean-ok -> Ready; req/cancel -> richiesta creata e annullata (PN-02)
        await TypeAsync("clean-ok\nreq\n");
        Assert.Equal(StationState.AccessRequested, harness.Station.State);
        await TypeAsync("cancel\n");
        Assert.Equal(StationState.Ready, harness.Station.State);
        Assert.Equal(StationState.Ready, await GetDbStationStateAsync(factory, enrolled.StationId, ct));

        // Sessione aperta dal pannello, poi game / gap / staff / stop / end digitati in console
        Guid sessionId;
        using (var openRes = await SendPanelPostAsync(panelHttp, csrf, $"/api/stations/{enrolled.StationId:D}/sessions", null, ct))
        {
            Assert.Equal(HttpStatusCode.Created, openRes.StatusCode);
            using var doc = JsonDocument.Parse(await openRes.Content.ReadAsStringAsync(ct));
            sessionId = doc.RootElement.GetProperty("sessionId").GetGuid();
        }

        await WaitUntilAsync(() => harness.Station.State == StationState.SessionOpen, ct);
        sequences.Add(harness.Station.LastSequence);

        time.Advance(TimeSpan.FromMinutes(1));
        await TypeAsync("game\n");
        Assert.Equal(StationState.InGame, harness.Station.State);
        Assert.Equal(StationState.InGame, await GetDbStationStateAsync(factory, enrolled.StationId, ct));

        time.Advance(TimeSpan.FromMinutes(11));
        await TypeAsync("gap 10\nstaff Serve una cuffia\nstop\nend\nquit\nstatus\n");
        Assert.Equal(StationState.Closing, harness.Station.State);
        Assert.Equal(StationState.Closing, await GetDbStationStateAsync(factory, enrolled.StationId, ct));

        // Nessun evento rifiutato, sequenza mai decrescente e strettamente crescente dopo ogni evento
        var text = console.ToString() + harness.Output;
        Assert.DoesNotContain("rifiutato", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[ERRORE]", text, StringComparison.Ordinal);
        for (var i = 1; i < sequences.Count; i++)
        {
            Assert.True(sequences[i] >= sequences[i - 1], $"Sequenza decrescente al passo {i}: {sequences[i - 1]} -> {sequences[i]}");
        }

        // 8 eventi digitati (clean-fail, clean-ok, req, cancel, game, gap, stop, end): uno per sequenza, senza buchi.
        Assert.Equal(sequences[0] + 8, sequences[^1]);

        // 'quit' ferma il ciclo: lo 'status' successivo non viene eseguito.
        Assert.DoesNotContain("Postazione: PC 8", console.ToString(), StringComparison.Ordinal);

        var sessionEvents = await factory.WithDbAsync(db => db.SessionEvents.AsNoTracking()
            .Where(e => e.SessionId == sessionId)
            .Select(e => e.Type)
            .ToListAsync(ct));
        Assert.Contains(SessionEventType.FirstGameStarted, sessionEvents);
        Assert.Contains(SessionEventType.GapDetected, sessionEvents);
        Assert.Contains(SessionEventType.GameStopped, sessionEvents);
        Assert.Contains(SessionEventType.CloseRequested, sessionEvents);

        var alerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == enrolled.StationId)
            .Select(a => a.Type)
            .ToListAsync(ct));
        Assert.Contains(AlertType.CleanupFailed, alerts);
        Assert.Contains(AlertType.SessionGap, alerts);
        Assert.Contains(AlertType.StaffCall, alerts);

        var cancelled = await factory.WithDbAsync(db => db.AccessRequests.AsNoTracking()
            .Where(r => r.StationId == enrolled.StationId)
            .Select(r => r.Status)
            .ToListAsync(ct));
        Assert.Single(cancelled);
        Assert.NotEqual(AccessRequestStatus.Pending, cancelled[0]);

        Assert.DoesNotContain(enrolled.Token, text, StringComparison.Ordinal);
    }

    private static void AssertHeartbeat(
        StationPresenceTracker tracker,
        Guid stationId,
        StationState state,
        string? foregroundApp,
        Guid? runningCatalogItemId)
    {
        var status = tracker.Get(stationId).LastStatus;
        Assert.NotNull(status);
        Assert.Equal(state, status.State);
        Assert.Equal(foregroundApp, status.ForegroundApp);
        Assert.Equal(runningCatalogItemId, status.RunningCatalogItemId);
    }

    private static Task<StationState> GetDbStationStateAsync(UnderdomeServerFactory factory, Guid stationId, CancellationToken ct)
        => factory.WithDbAsync(db => db.Stations.AsNoTracking()
            .Where(s => s.Id == stationId)
            .Select(s => s.CurrentState)
            .SingleAsync(ct));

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

    private static async Task<Guid> CreateCatalogGameAsync(
        HttpClient panelHttp,
        string csrf,
        string name,
        string launcher,
        string launchCommand,
        string[] matchers,
        Guid stationId,
        CancellationToken ct)
    {
        using var res = await SendPanelPostAsync(panelHttp, csrf, "/api/catalog", new
        {
            name,
            kind = "Game",
            launcher,
            launchCommand,
            executableMatchers = matchers,
            stationIds = new[] { stationId },
        }, ct);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        return doc.RootElement.GetProperty("id").GetGuid();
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
