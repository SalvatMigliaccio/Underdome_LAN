using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Panel.Endpoints;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Persistence;
using Underdome.Server.Tests.Support;
using Underdome.Server.Wake;

namespace Underdome.Server.Tests.Panel;

// Req: PN-01, PN-02, PN-03, PN-04, PN-05, PN-14, WL-02, WL-03, SC-13, SC-14, D-19, D-20, D-22, D-28, CV-02, TR-02, TR-03, TR-04, TR-05, SV-02, NF-02, NF-06, NF-09
// Verifica indipendente QA (piano 017): casi limite, prove negative, isolamento token agente, CSRF su tutte le mutazioni,
// contratto PanelHub, D-20, SessionHourlyMonitor, alerts, enrollment-code senza segreti nei log/audit e migrazione con VACUUM INTO.
public sealed class QaPanelStationsHubTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "SC-13")]
    [Trait("Req", "PN-14")]
    public async Task AgentBearerToken_IsRejectedWith401_OnAll017EndpointsAndPanelHub()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock);

        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        var stationId = enrolled.StationId;
        var randomId = Guid.NewGuid();

        using var agentHttp = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);
        agentHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", enrolled.Token);

        var getRoutes = new[]
        {
            "/api/stations",
            $"/api/stations/{stationId:D}",
            "/api/access-requests",
            "/api/alerts",
        };
        foreach (var route in getRoutes)
        {
            using var res = await agentHttp.GetAsync(route, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        var postRoutes = new[]
        {
            $"/api/stations/{stationId:D}/commands",
            $"/api/stations/{stationId:D}/end-and-shutdown",
            "/api/stations/commands",
            $"/api/stations/{stationId:D}/wake",
            $"/api/stations/{stationId:D}/enrollment-code",
            $"/api/stations/{stationId:D}/revoke-token",
            $"/api/access-requests/{randomId:D}/accept",
            $"/api/access-requests/{randomId:D}/reject",
            $"/api/alerts/{randomId:D}/ack",
        };
        foreach (var route in postRoutes)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, route);
            using var res = await agentHttp.SendAsync(req, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        // Anche /hubs/panel deve rifiutare un token agente Bearer (accetta solo PanelCookie).
        var server = factory.Server;
        await using var connection = new HubConnectionBuilder()
            .WithUrl(new Uri("https://localhost" + PanelHub.HubPath), o =>
            {
                o.Transports = HttpTransportType.WebSockets;
                o.SkipNegotiation = true;
                o.HttpMessageHandlerFactory = _ => server.CreateHandler();
                o.WebSocketFactory = async (context, ct) =>
                {
                    var wsClient = server.CreateWebSocketClient();
                    wsClient.ConfigureRequest = request =>
                    {
                        request.Scheme = "https";
                        request.Host = new Microsoft.AspNetCore.Http.HostString("localhost");
                        request.Headers.Authorization = $"Bearer {enrolled.Token}";
                    };
                    return await wsClient.ConnectAsync(context.Uri, ct).ConfigureAwait(false);
                };
            })
            .Build();

        await Assert.ThrowsAnyAsync<Exception>(() => connection.StartAsync(Ct));
    }

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task All017Mutations_WithoutCsrfHeader_Return403()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock);

        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "CsrfAdmin", "654321", OperatorRole.Admin);
        var (http, _, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "654321");
        using var _ = http;

        var stationId = await PanelAuthTestHost.WithDbAsync(factory, db => db.Stations.Select(s => s.Id).FirstAsync(Ct));
        var randomId = Guid.NewGuid();

        var postRoutes = new (string Route, object? Body)[]
        {
            ($"/api/stations/{stationId:D}/commands", new { type = "Lock" }),
            ($"/api/stations/{stationId:D}/end-and-shutdown", new { paid = true }),
            ("/api/stations/commands", new { action = "ShutdownIdle" }),
            ($"/api/stations/{stationId:D}/wake", null),
            ($"/api/stations/{stationId:D}/enrollment-code", null),
            ($"/api/stations/{stationId:D}/revoke-token", null),
            ($"/api/access-requests/{randomId:D}/accept", null),
            ($"/api/access-requests/{randomId:D}/reject", null),
            ($"/api/alerts/{randomId:D}/ack", null),
        };

        foreach (var (route, body) in postRoutes)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, route);
            if (body is not null)
            {
                req.Content = JsonContent.Create(body);
            }

            using var res = await http.SendAsync(req, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "PN-01")]
    public async Task PanelHub_ExposesNoClientCallableMethods_AndDisablesDetailedErrors()
    {
        // Solo metodi di lifecycle ereditati (OnConnectedAsync / OnDisconnectedAsync): nessun metodo invocabile dal client.
        var declaredPublicMethods = typeof(PanelHub)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName)
            .Select(m => m.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["OnConnectedAsync", "OnDisconnectedAsync"], declaredPublicMethods);

        await using var factory = PanelAuthTestHost.Create();
        var hubOptions = factory.Services.GetRequiredService<IOptions<HubOptions<PanelHub>>>().Value;
        Assert.False(hubOptions.EnableDetailedErrors);
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "PN-14")]
    public async Task PanelHub_LogoutClosesImmediately_AndRoleChangeClosesOnRevalidation()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(
            clock,
            extraSettings: new Dictionary<string, string?>
            {
                ["Agents:OfflineAfterSeconds"] = "3600",
                ["Agents:PresenceCheckSeconds"] = "3600",
            });

        var op1 = await PanelAuthTestHost.SeedOperatorAsync(factory, "LogoutOp", "123456", OperatorRole.Operator);
        var op2 = await PanelAuthTestHost.SeedOperatorAsync(factory, "RoleOp", "234567", OperatorRole.Operator);
        _ = await PanelAuthTestHost.SeedOperatorAsync(factory, "KeepAdmin", "345678", OperatorRole.Admin);

        // 1. Logout chiude subito la connessione /hubs/panel senza attendere il revalidator.
        var (http1, csrf1, cookie1) = await FakePanelClient.LoginAsync(factory, op1.Id, "123456");
        using var _1 = http1;
        await using var panel1 = await FakePanelClient.ConnectAsync(factory, cookie1);

        // Piano 029, par. 5.6: StartAsync termina all'handshake, prima di OnConnectedAsync (Register) sul server.
        await PanelAuthTestHost.WaitForPanelConnectionsAsync(factory, c => c.Any(x => x.OperatorId == op1.Id));

        using (var logoutRes = await http1.SendAsync(FakePanelClient.PostWithCsrf("/api/auth/logout", csrf1), Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, logoutRes.StatusCode);
        }

        var closed1 = await Task.WhenAny(panel1.Closed, Task.Delay(TimeSpan.FromSeconds(5), Ct));
        Assert.Same(panel1.Closed, closed1);

        // 2. Cambio ruolo ruota SecurityStamp -> il revalidator chiude la connessione /hubs/panel.
        var (http2, _, cookie2) = await FakePanelClient.LoginAsync(factory, op2.Id, "234567");
        using var _2 = http2;
        await using var panel2 = await FakePanelClient.ConnectAsync(factory, cookie2);

        // Esattamente una connessione registrata, di op2: quella di op1 deve essere gia' stata rimossa.
        await PanelAuthTestHost.WaitForPanelConnectionsAsync(factory, c => c.Count == 1 && c[0].OperatorId == op2.Id);

        using (var scope = factory.Services.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<OperatorService>();
            var updated = await service.UpdateAsync(
                op2.Id,
                new UpdateOperatorCommand(Role: OperatorRole.Admin),
                Actor.System,
                Ct);
            Assert.Equal(OperatorMutationStatus.Ok, updated.Status);

            var revalidator = scope.ServiceProvider.GetRequiredService<PanelConnectionRevalidator>();
            var closedCount = await revalidator.RevalidateAsync(Ct);
            Assert.Equal(1, closedCount);
        }

        var closed2 = await Task.WhenAny(panel2.Closed, Task.Delay(TimeSpan.FromSeconds(5), Ct));
        Assert.Same(panel2.Closed, closed2);
    }

    [Fact]
    [Trait("Req", "PN-01")]
    [Trait("Req", "TR-02")]
    [Trait("Req", "TR-04")]
    [Trait("Req", "TR-05")]
    public async Task GetStationById_RecalculatesBillingAcrossPreGamePauseAndClosing()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(
            clock,
            extraSettings: new Dictionary<string, string?>
            {
                ["Agents:OfflineAfterSeconds"] = "3600",
                ["Agents:PresenceCheckSeconds"] = "3600",
            });

        await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Settings.Where(s => s.Key == SettingKeys.PanelInactivityMinutes)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.Value, "240"), Ct));

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "BillOp", "123456", OperatorRole.Operator);
        var (http, _, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        Guid stationId;
        Guid sessionId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var presence = scope.ServiceProvider.GetRequiredService<StationPresenceTracker>();
            var stateService = scope.ServiceProvider.GetRequiredService<IStationStateService>();
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();

            stationId = (await db.Stations.SingleAsync(s => s.Number == 1, Ct)).Id;
            await CatalogSeed.AddItemAsync(db, CatalogSeed.DefaultGameId, CatalogItemKind.Game, [stationId]); // piano 035 (TR-03)
            presence.MarkOnline(stationId, clock.GetUtcNow());
            await stateService.ApplyAsync(stationId, StationTrigger.AgentStarted, Actor.Agent(stationId), cancellationToken: Ct);
            await stateService.ApplyAsync(stationId, StationTrigger.BootCompletedNoSession, Actor.Agent(stationId), cancellationToken: Ct);
            await stateService.ApplyAsync(stationId, StationTrigger.CleanupSucceeded, Actor.Agent(stationId), cancellationToken: Ct);

            var open = await sessions.OpenSessionAsync(stationId, Actor.Operator(op.Id), Ct);
            Assert.True(open.IsOk);
            sessionId = open.SessionId!.Value;
        }

        // 10 min di attesa pre-gioco: EffectiveSeconds == 0, minimo 30 min -> 150 centesimi (3,00 EUR/h).
        clock.Advance(TimeSpan.FromMinutes(10));
        var beforeGame = await http.GetFromJsonAsync<PanelStationView>($"/api/stations/{stationId:D}", Ct);
        Assert.NotNull(beforeGame?.ActiveSession);
        Assert.Equal(0, beforeGame.ActiveSession.EffectiveSeconds);
        Assert.True(beforeGame.ActiveSession.MinimumApplied);
        Assert.Equal(150, beforeGame.ActiveSession.AmountCents);
        Assert.False(beforeGame.ActiveSession.IsPaused);

        // Primo gioco avviato, poi 45 min di gioco, poi pausa di 15 min -> 45 min effettivi (2700 s) = 225 centesimi.
        using (var scope = factory.Services.CreateScope())
        {
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            var started = await sessions.RecordGameStartedAsync(
                sessionId,
                Guid.CreateVersion7(clock.GetUtcNow()),
                clock.GetUtcNow(),
                1,
                new GamePayload(sessionId, CatalogSeed.DefaultGameId, "cs2.exe"),
                Ct);
            Assert.True(started.IsOk);
        }

        clock.Advance(TimeSpan.FromMinutes(45));
        using (var scope = factory.Services.CreateScope())
        {
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            Assert.True((await sessions.PauseAsync(sessionId, Actor.Operator(op.Id), Ct)).IsOk);
        }

        clock.Advance(TimeSpan.FromMinutes(15));
        var whilePaused = await http.GetFromJsonAsync<PanelStationView>($"/api/stations/{stationId:D}", Ct);
        Assert.NotNull(whilePaused?.ActiveSession);
        Assert.True(whilePaused.ActiveSession.IsPaused);
        Assert.Equal(2700, whilePaused.ActiveSession.EffectiveSeconds);
        Assert.False(whilePaused.ActiveSession.MinimumApplied);
        Assert.Equal(225, whilePaused.ActiveSession.AmountCents);

        // Chiusura sessione -> stato Closing, ActiveSession ancora visibile con Status == Closed e ClosedAt != null.
        using (var scope = factory.Services.CreateScope())
        {
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            var ended = await sessions.EndSessionAsync(sessionId, Actor.Operator(op.Id), occurredAt: null, Ct);
            Assert.True(ended.IsOk);
        }

        var closingView = await http.GetFromJsonAsync<PanelStationView>($"/api/stations/{stationId:D}", Ct);
        Assert.NotNull(closingView);
        Assert.Equal(StationState.Closing, closingView.State);
        Assert.NotNull(closingView.ActiveSession);
        Assert.Equal(SessionStatus.Closed, closingView.ActiveSession.Status);
        Assert.NotNull(closingView.ActiveSession.ClosedAt);
        Assert.Equal(225, closingView.ActiveSession.AmountCents);
    }

    [Fact]
    [Trait("Req", "PN-03")]
    [Trait("Req", "D-22")]
    [Trait("Req", "D-28")]
    [Trait("Req", "NF-06")]
    public async Task SingleCommands_RejectsSessionCommands_ValidatesPayloads_AndAllowsRetryCleanupInBlocked()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "SingleCmdOp", "123456", OperatorRole.Operator);
        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        Guid stationId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var presence = scope.ServiceProvider.GetRequiredService<StationPresenceTracker>();
            var stateService = scope.ServiceProvider.GetRequiredService<IStationStateService>();

            stationId = (await db.Stations.SingleAsync(s => s.Number == 1, Ct)).Id;
            await CatalogSeed.AddItemAsync(db, CatalogSeed.DefaultGameId, CatalogItemKind.Game, [stationId]); // piano 035 (TR-03)
            presence.MarkOnline(stationId, clock.GetUtcNow());
            await stateService.ApplyAsync(stationId, StationTrigger.AgentStarted, Actor.Agent(stationId), cancellationToken: Ct);
            await stateService.ApplyAsync(stationId, StationTrigger.BootCompletedNoSession, Actor.Agent(stationId), cancellationToken: Ct);
            await stateService.ApplyAsync(stationId, StationTrigger.CleanupSucceeded, Actor.Agent(stationId), cancellationToken: Ct);
        }

        // Comandi di sessione rifiutati (400) sull'endpoint comandi generico.
        foreach (var forbiddenType in new[] { "EndSession", "BeginCleanup", "GrantAccess", "DenyAccess", "SessionUpdated" })
        {
            using var res = await http.SendAsync(
                FakePanelClient.PostWithCsrf($"/api/stations/{stationId:D}/commands", csrf, new { type = forbiddenType }),
                Ct);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Payload mancante/invalido -> 400.
        using (var badMsg = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{stationId:D}/commands", csrf, new { type = "ShowMessage" }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badMsg.StatusCode);
        }

        using (var badClose = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{stationId:D}/commands", csrf, new { type = "CloseApp", payload = new { catalogItemId = "not-a-guid" } }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badClose.StatusCode);
        }

        using (var badLock = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{stationId:D}/commands", csrf, new { type = "Lock", payload = new { extra = 1 } }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badLock.StatusCode);
        }

        // CloseApp con GUID valido in Ready -> 409 Conflict (ammesso solo con sessione aperta).
        using (var closeInReady = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{stationId:D}/commands", csrf, new { type = "CloseApp", payload = new { catalogItemId = Guid.NewGuid() } }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, closeInReady.StatusCode);
        }

        // Apri sessione su PC 1 -> CloseApp con GUID valido -> 202 Accepted.
        using (var scope = factory.Services.CreateScope())
        {
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            var opened = await sessions.OpenSessionAsync(stationId, Actor.Operator(op.Id), Ct);
            Assert.True(opened.IsOk);
        }

        using (var okClose = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{stationId:D}/commands", csrf, new { type = "CloseApp", payload = new { catalogItemId = Guid.NewGuid() } }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, okClose.StatusCode);
        }

        // Postazione inesistente -> 404.
        using (var notFound = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{Guid.NewGuid():D}/commands", csrf, new { type = "Lock" }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        }

        // Porta PC 2 in Blocked (Booting -> Cleaning -> CleanupFailed) e verifica RetryCleanup -> 202 Accepted (D-22).
        Guid pc2Id;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var presence = scope.ServiceProvider.GetRequiredService<StationPresenceTracker>();
            var stateService = scope.ServiceProvider.GetRequiredService<IStationStateService>();

            pc2Id = (await db.Stations.SingleAsync(s => s.Number == 2, Ct)).Id;
            presence.MarkOnline(pc2Id, clock.GetUtcNow());
            await stateService.ApplyAsync(pc2Id, StationTrigger.AgentStarted, Actor.Agent(pc2Id), cancellationToken: Ct);
            await stateService.ApplyAsync(pc2Id, StationTrigger.BootCompletedNoSession, Actor.Agent(pc2Id), cancellationToken: Ct);
            await stateService.ApplyAsync(pc2Id, StationTrigger.CleanupFailed, Actor.Agent(pc2Id), "test_fail", Ct);
        }

        using (var retryOk = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{pc2Id:D}/commands", csrf, new { type = "RetryCleanup" }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, retryOk.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "PN-04")]
    [Trait("Req", "WL-02")]
    [Trait("Req", "WL-03")]
    [Trait("Req", "NF-06")]
    public async Task GroupCommands_WakeAll_AndIdleExcludesOfflineAndDisabledStations()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        var wakeSender = new RecordingWakePacketSender();

        await using var factory = PanelAuthTestHost.Create(
            clock,
            extraSettings: new Dictionary<string, string?>
            {
                ["Wake:BroadcastAddresses:0"] = "192.168.10.255",
                ["Wake:Repeat"] = "1",
                ["Wake:RepeatDelayMilliseconds"] = "0",
            });
        factory.WithServices(services =>
        {
            services.RemoveAll<IWakePacketSender>();
            services.AddSingleton<IWakePacketSender>(wakeSender);
        });

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "WakeGroupOp", "123456", OperatorRole.Operator);
        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        Guid pc1OnlineReady;
        Guid pc2OfflineReady;
        Guid pc3DisabledReady;
        Guid pc4OffWithMac;
        Guid pc5OffNoMac;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var presence = scope.ServiceProvider.GetRequiredService<StationPresenceTracker>();
            var stateService = scope.ServiceProvider.GetRequiredService<IStationStateService>();

            var st1 = await db.Stations.SingleAsync(s => s.Number == 1, Ct);
            var st2 = await db.Stations.SingleAsync(s => s.Number == 2, Ct);
            var st3 = await db.Stations.SingleAsync(s => s.Number == 3, Ct);
            var st4 = await db.Stations.SingleAsync(s => s.Number == 4, Ct);
            var st5 = await db.Stations.SingleAsync(s => s.Number == 5, Ct);

            pc1OnlineReady = st1.Id;
            pc2OfflineReady = st2.Id;
            pc3DisabledReady = st3.Id;
            pc4OffWithMac = st4.Id;
            pc5OffNoMac = st5.Id;

            st4.MacAddress = "AA:BB:CC:DD:EE:04";
            st5.MacAddress = null;
            st3.IsEnabled = false;
            await db.SaveChangesAsync(Ct);

            // Porta PC 1, PC 2, PC 3 in Ready, ma solo PC 1 e PC 3 sono Online (PC 3 e' disabilitato).
            foreach (var sid in new[] { pc1OnlineReady, pc2OfflineReady, pc3DisabledReady })
            {
                await stateService.ApplyAsync(sid, StationTrigger.AgentStarted, Actor.Agent(sid), cancellationToken: Ct);
                await stateService.ApplyAsync(sid, StationTrigger.BootCompletedNoSession, Actor.Agent(sid), cancellationToken: Ct);
                await stateService.ApplyAsync(sid, StationTrigger.CleanupSucceeded, Actor.Agent(sid), cancellationToken: Ct);
            }

            presence.MarkOnline(pc1OnlineReady, clock.GetUtcNow());
            presence.MarkOnline(pc3DisabledReady, clock.GetUtcNow());
            // pc2OfflineReady resta Offline nel StationPresenceTracker.
        }

        // ShutdownIdle deve colpire SOLO PC 1 (abilitato + Online + Ready).
        using (var idleRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf("/api/stations/commands", csrf, new { action = "ShutdownIdle" }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, idleRes.StatusCode);
            var body = await idleRes.Content.ReadFromJsonAsync<StationEndpoints.GroupCommandResponse>(Ct);
            Assert.NotNull(body);
            var only = Assert.Single(body.Results);
            Assert.Equal(pc1OnlineReady, only.StationId);
            Assert.Equal("Issued", only.Outcome);
        }

        // WakeAll via endpoint di gruppo -> invia magic packet a PC 4 (Off con MAC).
        using (var wakeAllRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf("/api/stations/commands", csrf, new { action = "WakeAll" }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, wakeAllRes.StatusCode);
            var body = await wakeAllRes.Content.ReadFromJsonAsync<StationEndpoints.GroupCommandResponse>(Ct);
            Assert.NotNull(body);
            Assert.Equal("WakeAll", body.Action);
            Assert.Contains(body.Results, r => r.StationId == pc4OffWithMac && r.Outcome == nameof(WakeOutcome.Sent));
            Assert.True(wakeSender.SentCount >= 1);
        }

        // Wake singolo su postazione senza MAC -> 409; inesistente -> 404.
        using (var noMac = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{pc5OffNoMac:D}/wake", csrf),
            Ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, noMac.StatusCode);
        }

        using (var notFound = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{Guid.NewGuid():D}/wake", csrf),
            Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        }

        // Azione di gruppo non valida -> 400.
        using (var badAction = await http.SendAsync(
            FakePanelClient.PostWithCsrf("/api/stations/commands", csrf, new { action = "NukeAll" }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badAction.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "D-20")]
    [Trait("Req", "D-19")]
    [Trait("Req", "CV-02")]
    [Trait("Req", "NF-06")]
    public async Task EndAndShutdown_NegativeCases_PaidFalse_SessionClosedHub_AndAuditViaDetail()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(
            clock,
            extraSettings: new Dictionary<string, string?>
            {
                ["Agents:HubClientTimeoutSeconds"] = "3600",
                ["Agents:OfflineAfterSeconds"] = "3600",
                ["Agents:PresenceCheckSeconds"] = "3600",
            });

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "D20NegOp", "123456", OperatorRole.Operator);
        var (http, csrf, cookie) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;
        await using var panel = await FakePanelClient.ConnectAsync(factory, cookie);

        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();
        await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 1, AgentEventType.StateChanged, clock.GetUtcNow(), new StateChangedPayload(AgentStateTrigger.AgentStarted)),
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 2, AgentEventType.StateChanged, clock.GetUtcNow(), new StateChangedPayload(AgentStateTrigger.BootCompletedNoSession)),
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 3, AgentEventType.CleanupSucceeded, clock.GetUtcNow(), null));

        // 1. In Ready (nessuna sessione aperta) -> 409 Conflict e flag resta false.
        using (var noSession = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{enrolled.StationId:D}/end-and-shutdown", csrf, new { paid = true }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, noSession.StatusCode);
        }

        // 2. Postazione inesistente -> 404.
        using (var notFound = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{Guid.NewGuid():D}/end-and-shutdown", csrf, new { paid = true }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        }

        // 3. Campo 'paid' mancante -> 400.
        using (var missingPaid = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{enrolled.StationId:D}/end-and-shutdown", csrf, new { }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingPaid.StatusCode);
        }

        // 4. Apri sessione, chiama end-and-shutdown con paid=false -> bill.paymentStatus == Unpaid + SessionClosed su hub.
        Guid sessionId;
        using (var scope = factory.Services.CreateScope())
        {
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            var opened = await sessions.OpenSessionAsync(enrolled.StationId, Actor.Operator(op.Id), Ct);
            Assert.True(opened.IsOk);
            sessionId = opened.SessionId!.Value;
        }

        using (var unpaidRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{enrolled.StationId:D}/end-and-shutdown", csrf, new { paid = false }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, unpaidRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await unpaidRes.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
            var bill = doc.RootElement.GetProperty("bill");
            Assert.Equal(sessionId, bill.GetProperty("sessionId").GetGuid());
            var paymentStatusProp = bill.GetProperty("paymentStatus");
            var isUnpaid = paymentStatusProp.ValueKind == JsonValueKind.Number
                ? paymentStatusProp.GetInt32() == (int)PaymentStatus.Unpaid
                : string.Equals(paymentStatusProp.GetString(), nameof(PaymentStatus.Unpaid), StringComparison.OrdinalIgnoreCase);
            Assert.True(isUnpaid);
        }

        var closedBill = await FakePanelClient.WaitForAsync(panel.SessionsClosed, b => b.SessionId == sessionId);
        Assert.Equal(PaymentStatus.Unpaid, closedBill.PaymentStatus);

        // 5. CleanupSucceeded -> Shutdown automatico con dettaglio audit via="end-and-shutdown".
        var ack = await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 4, AgentEventType.CleanupSucceeded, clock.GetUtcNow(), null));
        Assert.Equal(4, ack.LastSequence);

        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.Contains(audits, a =>
            a.Action == AuditActions.CommandIssued
            && a.DetailsJson is not null
            && a.DetailsJson.Contains("end-and-shutdown", StringComparison.Ordinal)
            && a.DetailsJson.Contains("Shutdown", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "PN-05")]
    [Trait("Req", "TR-03")]
    [Trait("Req", "TR-05")]
    [Trait("Req", "NF-09")]
    public async Task SessionHourlyMonitor_Exact60MinBoundary_SecondHour_AndUpperBoundValidation()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(
            clock,
            extraSettings: new Dictionary<string, string?>
            {
                ["Sessions:HourlyAlertCheckSeconds"] = "3600",
                ["Agents:OfflineAfterSeconds"] = "3600",
                ["Agents:PresenceCheckSeconds"] = "3600",
            });

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "BoundaryOp", "123456", OperatorRole.Operator);

        Guid sessionId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var presence = scope.ServiceProvider.GetRequiredService<StationPresenceTracker>();
            var stateService = scope.ServiceProvider.GetRequiredService<IStationStateService>();
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();

            await db.Settings.Where(s => s.Key == SettingKeys.AlertsSessionHourly)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.Value, "true"), Ct);

            var stationId = (await db.Stations.SingleAsync(s => s.Number == 1, Ct)).Id;
            await CatalogSeed.AddItemAsync(db, CatalogSeed.DefaultGameId, CatalogItemKind.Game, [stationId]); // piano 035 (TR-03)
            presence.MarkOnline(stationId, clock.GetUtcNow());
            await stateService.ApplyAsync(stationId, StationTrigger.AgentStarted, Actor.Agent(stationId), cancellationToken: Ct);
            await stateService.ApplyAsync(stationId, StationTrigger.BootCompletedNoSession, Actor.Agent(stationId), cancellationToken: Ct);
            await stateService.ApplyAsync(stationId, StationTrigger.CleanupSucceeded, Actor.Agent(stationId), cancellationToken: Ct);

            var opened = await sessions.OpenSessionAsync(stationId, Actor.Operator(op.Id), Ct);
            Assert.True(opened.IsOk);
            sessionId = opened.SessionId!.Value;
            await sessions.RecordGameStartedAsync(
                sessionId,
                Guid.CreateVersion7(clock.GetUtcNow()),
                clock.GetUtcNow(),
                1,
                new GamePayload(sessionId, CatalogSeed.DefaultGameId, "cs2.exe"),
                Ct);
        }

        var monitor = factory.Services.GetRequiredService<SessionHourlyMonitor>();

        // 59m59s (3599 s) -> nessun avviso.
        clock.Advance(TimeSpan.FromSeconds(3599));
        Assert.Equal(0, await monitor.CheckOnceAsync(Ct));

        // +1 s -> 3600 s esatti -> 1 avviso (hourIndex = 1), idempotente anche se il timer background scatta in parallelo.
        clock.Advance(TimeSpan.FromSeconds(1));
        await monitor.CheckOnceAsync(Ct);
        Assert.Equal(0, await monitor.CheckOnceAsync(Ct));

        var alertsHour1 = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Alerts.AsNoTracking()
                .Where(a => a.SessionId == sessionId && a.Type == AlertType.SessionHourly)
                .ToListAsync(Ct));
        var hour1 = Assert.Single(alertsHour1);
        Assert.Contains("\"hourIndex\":1", hour1.DetailsJson ?? string.Empty, StringComparison.Ordinal);

        // +60 min -> 7200 s -> 1 nuovo avviso (hourIndex = 2), totale 2 avvisi, idempotente al tick dopo.
        clock.Advance(TimeSpan.FromMinutes(60));
        await monitor.CheckOnceAsync(Ct);
        Assert.Equal(0, await monitor.CheckOnceAsync(Ct));

        var alerts = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Alerts.AsNoTracking()
                .Where(a => a.SessionId == sessionId && a.Type == AlertType.SessionHourly)
                .ToListAsync(Ct));
        Assert.Equal(2, alerts.Count);
        Assert.Contains(alerts, a => (a.DetailsJson ?? string.Empty).Contains("\"hourIndex\":1", StringComparison.Ordinal));
        Assert.Contains(alerts, a => (a.DetailsJson ?? string.Empty).Contains("\"hourIndex\":2", StringComparison.Ordinal));

        // Limite superiore > 3600 rifiutato all'avvio con EventId 1002.
        await using var invalidFactory = PanelAuthTestHost.Create(
            extraSettings: new Dictionary<string, string?> { ["Sessions:HourlyAlertCheckSeconds"] = "3601" });
        var ex = Assert.Throws<HostStartupFailedException>(() => invalidFactory.Services);
        Assert.Contains(ex.Records, r => r.Id.Id == 1002 && r.Message.Contains("HourlyAlertCheckSeconds", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "PN-05")]
    public async Task AlertsApi_NotFoundOnUnknownAck_AndValidatesLimitParameter()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "AlertLimitOp", "123456", OperatorRole.Operator);
        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        using (var scope = factory.Services.CreateScope())
        {
            var writer = scope.ServiceProvider.GetRequiredService<IAlertWriter>();
            await writer.RaiseAsync(AlertType.StaffCall, details: new { n = 1 }, cancellationToken: Ct);
            clock.Advance(TimeSpan.FromSeconds(5));
            await writer.RaiseAsync(AlertType.StaffCall, details: new { n = 2 }, cancellationToken: Ct);
        }

        // Ack su ID inesistente -> 404.
        using (var notFound = await http.SendAsync(FakePanelClient.PostWithCsrf($"/api/alerts/{Guid.NewGuid():D}/ack", csrf), Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        }

        // limit fuori intervallo -> 400.
        using (var zeroLimit = await http.GetAsync("/api/alerts?limit=0", Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, zeroLimit.StatusCode);
        }

        using (var overLimit = await http.GetAsync("/api/alerts?limit=201", Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, overLimit.StatusCode);
        }

        // limit=1 -> restituisce esattamente 1 avviso (il piu' recente).
        var limited = await http.GetFromJsonAsync<List<AlertView>>("/api/alerts?limit=1", Ct);
        Assert.NotNull(limited);
        var only = Assert.Single(limited);
        Assert.Contains("\"n\":2", only.DetailsJson ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-06")]
    public async Task EnrollmentCode_NeverAppearsInAuditOrLogs_AndNotFoundOnUnknownStation()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock);

        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "SecretAdmin", "987654", OperatorRole.Admin);
        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "987654");
        using var _ = http;

        var stationId = await PanelAuthTestHost.WithDbAsync(factory, db => db.Stations.Where(s => s.Number == 1).Select(s => s.Id).SingleAsync(Ct));

        string plainCode;
        using (var res = await http.SendAsync(FakePanelClient.PostWithCsrf($"/api/stations/{stationId:D}/enrollment-code", csrf), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Contains("no-store", res.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
            plainCode = doc.RootElement.GetProperty("code").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(plainCode));
        }

        var normalizedCode = plainCode.Replace("-", string.Empty, StringComparison.Ordinal);

        // Il codice in chiaro non deve mai comparire in AuditEntries ne' nei log strutturati.
        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.Contains(audits, a => a.Action == AuditActions.EnrollmentCodeCreated && a.ActorId == admin.Id);
        Assert.DoesNotContain(audits, a =>
            (a.DetailsJson?.Contains(plainCode, StringComparison.OrdinalIgnoreCase) ?? false)
            || (a.DetailsJson?.Contains(normalizedCode, StringComparison.OrdinalIgnoreCase) ?? false));

        var logs = factory.Logs.GetSnapshot();
        Assert.DoesNotContain(logs, r =>
            r.Message.Contains(plainCode, StringComparison.OrdinalIgnoreCase)
            || r.Message.Contains(normalizedCode, StringComparison.OrdinalIgnoreCase));

        // 404 su postazione inesistente per entrambi gli endpoint Admin.
        using (var enroll404 = await http.SendAsync(FakePanelClient.PostWithCsrf($"/api/stations/{Guid.NewGuid():D}/enrollment-code", csrf), Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, enroll404.StatusCode);
        }

        using (var revoke404 = await http.SendAsync(FakePanelClient.PostWithCsrf($"/api/stations/{Guid.NewGuid():D}/revoke-token", csrf), Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, revoke404.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "SV-02")]
    [Trait("Req", "D-20")]
    public async Task Migration_AddStationPendingShutdown_UpgradesFrom016WithVacuumIntoBackup()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        using var dir = new TempDirectory("qa-017-mig");
        var dbDir = Path.Combine(dir.Path, "db");
        Directory.CreateDirectory(dbDir);
        var dbFile = Path.Combine(dbDir, "underdome.db");

        // 1. Crea DB fermo alla migrazione 016 (20261211104646_AddOperators) con 1 profilo + 1 postazione preesistente.
        var setupConnString = new SqliteConnectionStringBuilder(DatabaseLocation.BuildConnectionString(dbFile))
        {
            Pooling = false,
        }.ToString();
        var options = new DbContextOptionsBuilder<UnderdomeDbContext>()
            .UseSqlite(setupConnString)
            .Options;

        var profileId = Guid.CreateVersion7(TestData.T0);
        var stationId = Guid.CreateVersion7(TestData.T0);
        await using (var ctx = new UnderdomeDbContext(options))
        {
            var migrator = ctx.Database.GetService<IMigrator>();
            await migrator.MigrateAsync("20261211104646_AddOperators", Ct);

            await ctx.Database.ExecuteSqlRawAsync(
                "INSERT INTO StationProfiles (Id, Name, OverlayCombo, ExcludedInputDevicesJson) VALUES (@p0, @p1, @p2, @p3)",
                [
                    new SqliteParameter("@p0", profileId.ToString("D").ToUpperInvariant()),
                    new SqliteParameter("@p1", "Standard"),
                    new SqliteParameter("@p2", "Select+Start"),
                    new SqliteParameter("@p3", "[]"),
                ],
                Ct);

            await ctx.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO Stations (Id, Number, DisplayName, ProfileId, IsEnabled, CurrentState, StateVersion, LastAgentSequence, EnrollmentEpoch)
                VALUES (@p0, 1, 'PC 01', @p1, 1, 'Off', 0, 0, 0)
                """,
                [
                    new SqliteParameter("@p0", stationId.ToString("D").ToUpperInvariant()),
                    new SqliteParameter("@p1", profileId.ToString("D").ToUpperInvariant()),
                ],
                Ct);
        }

        SqliteConnection.ClearAllPools();

        // 2. Avvia l'host su questa cartella: deve eseguire VACUUM INTO pre-migrazione e applicare AddStationPendingShutdown.
        string backupFile;
        await using (var factory = PanelAuthTestHost.Create(
            clock,
            extraSettings: new Dictionary<string, string?>
            {
                ["Storage:DataDirectory"] = dir.Path,
                ["Storage:RestrictAcl"] = "false",
            }))
        {
            _ = factory.Services;

            var backupsDir = Path.Combine(dir.Path, "backups");
            Assert.True(Directory.Exists(backupsDir));
            var preMigrationBackups = Directory.GetFiles(backupsDir, "pre-migration-20261211104646_AddOperators-*.db");
            backupFile = Assert.Single(preMigrationBackups);
            Assert.True(new FileInfo(backupFile).Length > 0);

            // Verifica che la migrazione sia stata applicata e la postazione preesistente abbia PendingShutdownAfterCleanup == false.
            var station = await PanelAuthTestHost.WithDbAsync(
                factory,
                db => db.Stations.AsNoTracking().SingleAsync(s => s.Number == 1, Ct));
            Assert.Equal("PC 01", station.DisplayName);
            Assert.False(station.PendingShutdownAfterCleanup);
        }

        try
        {
            // Verifica che il backup VACUUM INTO sia un SQLite integro e coerente e che la migrazione sia registrata.
            var integrity = await SqliteTestHelpers.ScalarListAsync(backupFile, "PRAGMA integrity_check");
            Assert.Equal(["ok"], integrity);

            var applied = await SqliteTestHelpers.ScalarListAsync(dbFile, "SELECT MigrationId FROM __EFMigrationsHistory");
            Assert.Contains("20261211143000_AddStationPendingShutdown", applied);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            SqliteConnection.ClearAllPools();
        }
    }

    private sealed class RecordingWakePacketSender : IWakePacketSender
    {
        private int _sentCount;

        public int SentCount => Volatile.Read(ref _sentCount);

        public Task SendAsync(ReadOnlyMemory<byte> packet, IPEndPoint target, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _sentCount);
            return Task.CompletedTask;
        }
    }
}
