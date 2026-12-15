using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: PN-01, NF-09 - GET /api/stations restituisce tutte le postazioni dal DB con stato, tariffa, gioco, richiesta e sessione (criterio 1).
public sealed class PanelStationsApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "PN-01")]
    [Trait("Req", "NF-09")]
    public async Task GetStations_ReturnsAllSeededStationsWithActiveSessionAndPendingRequest()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(
            clock,
            extraSettings: new Dictionary<string, string?>
            {
                ["Agents:OfflineAfterSeconds"] = "3600",
                ["Agents:PresenceCheckSeconds"] = "3600",
                ["AccessRequests:SweepIntervalSeconds"] = "3600",
            });

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Operatore1", "123456", OperatorRole.Operator);
        var (http, _, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        Guid station1Id;
        Guid station7Id;
        Guid session1Id;
        Guid request7Id;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var presence = scope.ServiceProvider.GetRequiredService<StationPresenceTracker>();
            var stateService = scope.ServiceProvider.GetRequiredService<IStationStateService>();
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            var alerts = scope.ServiceProvider.GetRequiredService<IAlertWriter>();

            var st1 = await db.Stations.SingleAsync(s => s.Number == 1, Ct);
            var st7 = await db.Stations.SingleAsync(s => s.Number == 7, Ct);
            station1Id = st1.Id;
            station7Id = st7.Id;

            // PC 1: Online -> Booting -> Cleaning -> Ready -> SessionOpen -> InGame (10 min di gioco) + ForegroundApp + 1 avviso aperto.
            presence.MarkOnline(station1Id, clock.GetUtcNow());
            await stateService.ApplyAsync(station1Id, StationTrigger.AgentStarted, Actor.Agent(station1Id), cancellationToken: Ct);
            await stateService.ApplyAsync(station1Id, StationTrigger.BootCompletedNoSession, Actor.Agent(station1Id), cancellationToken: Ct);
            await stateService.ApplyAsync(station1Id, StationTrigger.CleanupSucceeded, Actor.Agent(station1Id), cancellationToken: Ct);

            var openResult = await sessions.OpenSessionAsync(station1Id, Actor.Operator(op.Id), Ct);
            Assert.True(openResult.IsOk);
            session1Id = openResult.SessionId!.Value;

            // Piano 035 (TR-03): il tempo parte solo per una voce Game assegnata alla postazione.
            var catalogItemId = await CatalogSeed.AddItemAsync(db, Guid.CreateVersion7(clock.GetUtcNow()), CatalogItemKind.Game, [station1Id]);
            var gameStart = await sessions.RecordGameStartedAsync(
                session1Id,
                Guid.CreateVersion7(clock.GetUtcNow()),
                clock.GetUtcNow(),
                sequence: 1,
                new GamePayload(session1Id, catalogItemId, "cs2.exe"),
                Ct);
            Assert.True(gameStart.IsOk);

            presence.Touch(station1Id, clock.GetUtcNow(), new StationStatus(StationState.InGame, "cs2.exe", catalogItemId, 12.5m, 1024));
            await alerts.RaiseAsync(AlertType.StaffCall, stationId: station1Id, sessionId: session1Id, details: new { note = "aiuto" }, cancellationToken: Ct);

            // PC 7: Online -> Booting -> Cleaning -> Ready -> AccessRequested.
            presence.MarkOnline(station7Id, clock.GetUtcNow());
            await stateService.ApplyAsync(station7Id, StationTrigger.AgentStarted, Actor.Agent(station7Id), cancellationToken: Ct);
            await stateService.ApplyAsync(station7Id, StationTrigger.BootCompletedNoSession, Actor.Agent(station7Id), cancellationToken: Ct);
            await stateService.ApplyAsync(station7Id, StationTrigger.CleanupSucceeded, Actor.Agent(station7Id), cancellationToken: Ct);
            var reqResult = await sessions.CreateAccessRequestAsync(station7Id, clock.GetUtcNow(), Ct);
            Assert.True(reqResult.IsOk);
            request7Id = reqResult.AccessRequestId!.Value;
        }

        // Avanza di 10 minuti cosi' EffectiveSeconds = 600 e scatta il minimo (30 min).
        clock.Advance(TimeSpan.FromMinutes(10));

        var stations = await http.GetFromJsonAsync<List<PanelStationView>>("/api/stations", Ct);
        Assert.NotNull(stations);
        Assert.Equal(11, stations.Count);
        Assert.Equal(Enumerable.Range(1, 11), stations.Select(s => s.Number));

        var pc1 = stations.Single(s => s.Number == 1);
        Assert.Equal(StationState.InGame, pc1.State);
        Assert.Equal(ConnectivityState.Online, pc1.Connectivity);
        Assert.Equal("cs2.exe", pc1.ForegroundApp);
        Assert.NotNull(pc1.RunningCatalogItemId);
        Assert.Equal(1, pc1.OpenAlertsCount);
        Assert.True(pc1.RateCentsPerHour > 0);
        Assert.False(string.IsNullOrWhiteSpace(pc1.ProfileName));
        Assert.NotNull(pc1.ActiveSession);
        Assert.Equal(session1Id, pc1.ActiveSession.SessionId);
        Assert.Equal(SessionStatus.Open, pc1.ActiveSession.Status);
        Assert.Equal(600, pc1.ActiveSession.EffectiveSeconds);
        Assert.True(pc1.ActiveSession.MinimumApplied);
        Assert.True(pc1.ActiveSession.AmountCents > 0);

        var pc7 = stations.Single(s => s.Number == 7);
        Assert.Equal(StationState.AccessRequested, pc7.State);
        Assert.NotNull(pc7.PendingAccessRequest);
        Assert.Equal(request7Id, pc7.PendingAccessRequest.Id);
        Assert.Null(pc7.ActiveSession);

        // Singola postazione e 404.
        var single = await http.GetFromJsonAsync<PanelStationView>($"/api/stations/{station1Id:D}", Ct);
        Assert.NotNull(single);
        Assert.Equal(1, single.Number);

        using var notFound = await http.GetAsync($"/api/stations/{Guid.NewGuid():D}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
    }
}
