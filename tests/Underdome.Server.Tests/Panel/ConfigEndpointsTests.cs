using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Domain.Stations;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Tests.Sessions;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: PN-12, PN-13, TR-01, TR-02, D-23, FE-07, FE-08, NF-06, NF-09 - tariffe, profili, impostazioni e ConfigChanged (piano 020, criteri 1-3).
public sealed class ConfigEndpointsTests
{
    private static readonly string[] SimExcludedDevices = ["Fanatec Wheel Base", "Fanatec Pedals"];

    [Fact]
    [Trait("Req", "PN-12")]
    [Trait("Req", "TR-01")]
    [Trait("Req", "NF-06")]
    public async Task PutStationRate_InsertsNewRate_PreservesOpenSessionSnapshot_AndNotifiesOnlineAgent()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = CreateHostWithAgentAndPanel(time);
        var ct = TestContext.Current.CancellationToken;

        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _agent = agent;

        // Apre una sessione a 300 c/h (tariffa iniziale da seed) e avvia un gioco.
        var opened = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.OpenSessionAsync(stationId, Actor.Operator(admin.Id), ct));
        Assert.True(opened.IsOk);
        var sessionId = opened.SessionId!.Value;

        var started = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(
                sessionId,
                Guid.CreateVersion7(time.GetUtcNow()),
                time.GetUtcNow(),
                sequence: 1,
                SessionTestHelpers.Game(sessionId),
                ct));
        Assert.True(started.IsOk);

        var (adminHttp, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _http = adminHttp;

        // T0 + 10 min: cambia tariffa di PC 1 a 450 c/h via REST.
        time.Advance(TimeSpan.FromMinutes(10));
        using (var req = SendWithCsrf(HttpMethod.Put, $"/api/stations/{stationId}/rate", csrf, new { centsPerHour = 450L }))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Equal(450L, doc.RootElement.GetProperty("centsPerHour").GetInt64());
            Assert.Equal(admin.Id, doc.RootElement.GetProperty("createdBy").GetGuid());
        }

        // L'agente online riceve ConfigChanged con la nuova tariffa (450 c/h).
        var config = await WaitForConfigAsync(agent, c => c.RateCentsPerHour == 450L, ct);
        Assert.Equal(1, config.StationNumber);
        Assert.Equal(450L, config.RateCentsPerHour);

        // GET /api/stations/{id}/rate restituisce 450 come corrente e storico con entrambe le voci (300 + 450).
        using (var getRes = await adminHttp.GetAsync($"/api/stations/{stationId}/rate", ct))
        {
            Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await getRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Equal(450L, doc.RootElement.GetProperty("centsPerHour").GetInt64());
            var history = doc.RootElement.GetProperty("history");
            Assert.Equal(2, history.GetArrayLength());
            Assert.Equal(450L, history[0].GetProperty("centsPerHour").GetInt64());
            Assert.Equal(300L, history[1].GetProperty("centsPerHour").GetInt64());
        }

        // Audit StationRateUpdated registrato con l'operatore.
        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.Contains(audits, a => a.Action == AuditActions.StationRateUpdated
            && a.ActorId == admin.Id
            && a.TargetId == stationId.ToString());

        // Validazione intervallo tariffa (0, negativo, > 100_000 -> 400) e postazione inesistente -> 404.
        foreach (var badRate in new long[] { 0, -50, 100_001 })
        {
            using var badReq = SendWithCsrf(HttpMethod.Put, $"/api/stations/{stationId}/rate", csrf, new { centsPerHour = badRate });
            using var badRes = await adminHttp.SendAsync(badReq, ct);
            Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);
        }

        using (var missingReq = SendWithCsrf(HttpMethod.Put, $"/api/stations/{Guid.NewGuid()}/rate", csrf, new { centsPerHour = 400L }))
        using (var missingRes = await adminHttp.SendAsync(missingReq, ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, missingRes.StatusCode);
        }

        // Chiusura sessione a T0 + 60 min: vale lo snapshot 300 c/h -> 300 c (TR-01, caso 11 billing-rules).
        time.Advance(TimeSpan.FromMinutes(50));
        var ended = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.EndSessionAsync(sessionId, Actor.Operator(admin.Id), cancellationToken: ct));
        Assert.True(ended.IsOk);
        Assert.NotNull(ended.Bill);
        Assert.Equal(300L, ended.Bill.RateCentsPerHour);
        Assert.Equal(300L, ended.Bill.AmountCents);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    [Trait("Req", "D-23")]
    [Trait("Req", "TR-02")]
    [Trait("Req", "PN-12")]
    [Trait("Req", "NF-06")]
    public async Task PutSettings_ValidatesRangesAndUnknownKeys_PreservesOpenSessionMinimum_AndNotifiesOnlineAgents()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = CreateHostWithAgentAndPanel(time);
        var ct = TestContext.Current.CancellationToken;

        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _agent = agent;

        // Apre una sessione con minimo iniziale 30 min e avvia un gioco.
        var opened = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.OpenSessionAsync(stationId, Actor.Operator(admin.Id), ct));
        Assert.True(opened.IsOk);
        var sessionId = opened.SessionId!.Value;

        var started = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(
                sessionId,
                Guid.CreateVersion7(time.GetUtcNow()),
                time.GetUtcNow(),
                sequence: 1,
                SessionTestHelpers.Game(sessionId),
                ct));
        Assert.True(started.IsOk);

        var (adminHttp, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _http = adminHttp;

        // GET /api/settings restituisce i valori iniziali tipizzati + catalogVersion.
        using (var getRes = await adminHttp.GetAsync("/api/settings", ct))
        {
            Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await getRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Equal(30, doc.RootElement.GetProperty("billingMinimumMinutes").GetInt32());
            Assert.True(doc.RootElement.TryGetProperty("catalogVersion", out _));
        }

        // Aggiorna billingMinimumMinutes = 45 e alertsSessionHourly = false.
        time.Advance(TimeSpan.FromMinutes(5));
        using (var req = SendWithCsrf(HttpMethod.Put, "/api/settings", csrf, new
        {
            billingMinimumMinutes = 45,
            alertsSessionHourly = false,
            panelInactivityMinutes = 20,
            accessRequestTimeoutSeconds = 180,
            wakeTimeoutSeconds = 240,
        }))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Equal(45, doc.RootElement.GetProperty("billingMinimumMinutes").GetInt32());
            Assert.False(doc.RootElement.GetProperty("alertsSessionHourly").GetBoolean());
            Assert.Equal(20, doc.RootElement.GetProperty("panelInactivityMinutes").GetInt32());
            Assert.Equal(180, doc.RootElement.GetProperty("accessRequestTimeoutSeconds").GetInt32());
            Assert.Equal(240, doc.RootElement.GetProperty("wakeTimeoutSeconds").GetInt32());
        }

        // L'agente online riceve ConfigChanged con MinimumMinutes == 45.
        var config = await WaitForConfigAsync(agent, c => c.MinimumMinutes == 45, ct);
        Assert.Equal(45, config.MinimumMinutes);

        // Chiusura sessione dopo 10 min di gioco: vale lo snapshot 30 min (D-23) -> 150 c, non 45 min (225 c).
        time.Advance(TimeSpan.FromMinutes(5));
        var ended = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.EndSessionAsync(sessionId, Actor.Operator(admin.Id), cancellationToken: ct));
        Assert.True(ended.IsOk);
        Assert.NotNull(ended.Bill);
        Assert.Equal(30, ended.Bill.MinimumMinutes);
        Assert.Equal(150L, ended.Bill.AmountCents);

        // Audit SettingsUpdated presente.
        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.Contains(audits, a => a.Action == AuditActions.SettingsUpdated && a.ActorId == admin.Id);

        // Casi invalidi (range fuori limite, chiavi sconosciute, catalogVersion read-only, oggetto vuoto -> 400).
        string[] invalidBodies =
        [
            """{"billingMinimumMinutes":0}""",
            """{"billingMinimumMinutes":481}""",
            """{"panelInactivityMinutes":9999}""",
            """{"accessRequestTimeoutSeconds":10}""",
            """{"wakeTimeoutSeconds":9999}""",
            """{"alertsSessionHourly":"true"}""",
            """{"unknownKey":123}""",
            """{"catalogVersion":99}""",
            """{}""",
        ];

        foreach (var json in invalidBodies)
        {
            using var badReq = SendRawJsonWithCsrf(HttpMethod.Put, "/api/settings", csrf, json);
            using var badRes = await adminHttp.SendAsync(badReq, ct);
            Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "PN-13")]
    [Trait("Req", "FE-07")]
    [Trait("Req", "FE-08")]
    [Trait("Req", "NF-06")]
    public async Task ProfilesAndStationProfileAssignment_UpdateDbAndNotifyAffectedAgents()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = CreateHostWithAgentAndPanel(time);
        var ct = TestContext.Current.CancellationToken;

        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (station1Id, agent1) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _agent1 = agent1;
        var (station11Id, agent11) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 11, ct);
        await using var _agent11 = agent11;

        var (adminHttp, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _http = adminHttp;

        // GET /api/profiles restituisce i profili iniziali (Normale e Simulatore).
        Guid normalProfileId;
        Guid simProfileId;
        using (var getRes = await adminHttp.GetAsync("/api/profiles", ct))
        {
            Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await getRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var profiles = doc.RootElement.EnumerateArray().ToList();
            Assert.True(profiles.Count >= 2);
            normalProfileId = profiles.Single(p => p.GetProperty("name").GetString() == "Normale").GetProperty("id").GetGuid();
            simProfileId = profiles.Single(p => p.GetProperty("name").GetString() == "Simulatore").GetProperty("id").GetGuid();
        }

        // PUT /api/profiles/{simProfileId}: aggiorna overlayCombo e excludedInputDevices.
        using (var req = SendWithCsrf(HttpMethod.Put, $"/api/profiles/{simProfileId}", csrf, new
        {
            name = "Simulatore Fanatec",
            overlayCombo = "LB+RB+Back",
            excludedInputDevices = SimExcludedDevices,
        }))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Equal("Simulatore Fanatec", doc.RootElement.GetProperty("name").GetString());
            Assert.Equal("LB+RB+Back", doc.RootElement.GetProperty("overlayCombo").GetString());
            Assert.Equal(2, doc.RootElement.GetProperty("excludedInputDevices").GetArrayLength());
        }

        // PC 11 (profilo Simulatore) riceve ConfigChanged; PC 1 (Normale) non lo riceve.
        var simConfig = await WaitForConfigAsync(agent11, c => c.ProfileName == "Simulatore Fanatec", ct);
        Assert.Equal("LB+RB+Back", simConfig.OverlayCombo);
        Assert.Empty(agent1.Configs);

        // Nome duplicato su PUT /api/profiles/{normalProfileId} -> 409 Conflict.
        using (var dupReq = SendWithCsrf(HttpMethod.Put, $"/api/profiles/{normalProfileId}", csrf, new
        {
            name = "Simulatore Fanatec",
            overlayCombo = "Guide",
            excludedInputDevices = Array.Empty<string>(),
        }))
        using (var dupRes = await adminHttp.SendAsync(dupReq, ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, dupRes.StatusCode);
        }

        // PUT /api/stations/{station1Id}/profile: assegna il profilo Simulatore Fanatec e cambia displayName.
        using (var assignReq = SendWithCsrf(HttpMethod.Put, $"/api/stations/{station1Id}/profile", csrf, new
        {
            profileId = simProfileId,
            displayName = "PC 01 Sim",
        }))
        using (var assignRes = await adminHttp.SendAsync(assignReq, ct))
        {
            Assert.Equal(HttpStatusCode.OK, assignRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await assignRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Equal("PC 01 Sim", doc.RootElement.GetProperty("displayName").GetString());
            Assert.Equal("Simulatore Fanatec", doc.RootElement.GetProperty("profileName").GetString());
        }

        // PC 1 riceve ConfigChanged con nuovo profilo e displayName.
        var reassignedConfig = await WaitForConfigAsync(agent1, c => c.DisplayName == "PC 01 Sim", ct);
        Assert.Equal("Simulatore Fanatec", reassignedConfig.ProfileName);
        Assert.Equal("LB+RB+Back", reassignedConfig.OverlayCombo);

        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.Contains(audits, a => a.Action == AuditActions.StationProfileUpdated && a.TargetId == simProfileId.ToString());
        Assert.Contains(audits, a => a.Action == AuditActions.StationProfileAssigned && a.TargetId == station1Id.ToString());
    }

    private static UnderdomeServerFactory CreateHostWithAgentAndPanel(TimerTimeProvider time)
        => SessionTestHelpers.CreateHost(time, new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Panel:Auth:Pbkdf2Iterations"] = PanelAuthTestHost.FastTestIterations.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });

    private static HttpRequestMessage SendWithCsrf(HttpMethod method, string url, string csrf, object body)
    {
        var req = new HttpRequestMessage(method, url)
        {
            Content = JsonContent.Create(body),
        };
        req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
        return req;
    }

    private static HttpRequestMessage SendRawJsonWithCsrf(HttpMethod method, string url, string csrf, string json)
    {
        var req = new HttpRequestMessage(method, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
        return req;
    }

    private static async Task<StationConfig> WaitForConfigAsync(
        FakeAgent agent,
        Func<StationConfig, bool> predicate,
        CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            while (agent.Configs.TryDequeue(out var cfg))
            {
                if (predicate(cfg))
                {
                    return cfg;
                }
            }

            await Task.Delay(25, ct);
        }

        throw new TimeoutException("ConfigChanged atteso non ricevuto dall'agente entro 5 secondi.");
    }
}
