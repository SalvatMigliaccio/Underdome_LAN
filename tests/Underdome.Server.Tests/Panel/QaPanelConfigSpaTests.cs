using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Panel.Hosting;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Agents;
using Underdome.Server.Tests.Sessions;
using Underdome.Server.Tests.Support;
using Underdome.Server.Tests.Wake;
using Underdome.Server.Wake;

namespace Underdome.Server.Tests.Panel;

// Req: PN-12, PN-13, PN-14, TR-01, TR-02, D-23, WL-02, FE-07, FE-08, NF-06, NF-09, SC-13, SC-14
// Verifica QA indipendente del piano 020: tariffe (limiti, storico 20, timestamp identico, snapshot vs nuova sessione, StationChanged),
// impostazioni (limiti, chiavi duplicate/sconosciute/Catalog.Version, D-23, ConfigChanged solo su cambio minimo),
// profili (unicita' case-insensitive, limiti ExcludedInputDevices, displayName opzionale, 404),
// sveglie WoL (limiti, Location, integrazione reale con WakeScheduleService),
// isolamento auth (anonimo e token agente -> 401, CSRF errato -> 403),
// serving SPA (path traversal, prefissi riservati, asset mancanti, CSP rigorosa e preservazione CSP media).
public sealed class QaPanelConfigSpaTests
{
    private static readonly string[] DuplicateDevicesCaseInsensitive = ["Fanatec Wheel", "fanatec wheel", "Pedals"];

    [Fact]
    [Trait("Req", "PN-12")]
    [Trait("Req", "TR-01")]
    [Trait("Req", "NF-06")]
    public async Task PutStationRate_BoundaryValues_SameTimestampMonotonicity_HistoryCap20_StationChanged_AndNewSessionUsesNewRate()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = CreateHostWithAgentAndPanel(time);
        var ct = TestContext.Current.CancellationToken;

        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _agent = agent;

        var (adminHttp, csrf, cookieHeader) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _http = adminHttp;
        await using var panelHub = FakePanelClient.Create(factory, cookieHeader);
        await panelHub.Connection.StartAsync(ct);

        // Sessione 1 aperta prima del cambio tariffa (tariffa iniziale 300 c/h).
        var s1 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, Actor.Operator(admin.Id), ct));
        Assert.True(s1.IsOk);
        var s1Id = s1.SessionId!.Value;
        var s1Start = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(s1Id, Guid.CreateVersion7(time.GetUtcNow()), time.GetUtcNow(), 1, SessionTestHelpers.Game(s1Id), ct));
        Assert.True(s1Start.IsOk);

        // Valori limite validi: 1 e 100_000 allo stesso identico timestamp (nessun conflitto unique su StationId+EffectiveFrom).
        using (var minReq = SendWithCsrf(HttpMethod.Put, $"/api/stations/{stationId}/rate", csrf, new { centsPerHour = 1L }))
        using (var minRes = await adminHttp.SendAsync(minReq, ct))
        {
            Assert.Equal(HttpStatusCode.OK, minRes.StatusCode);
        }

        using (var maxReq = SendWithCsrf(HttpMethod.Put, $"/api/stations/{stationId}/rate", csrf, new { centsPerHour = 100_000L }))
        using (var maxRes = await adminHttp.SendAsync(maxReq, ct))
        {
            Assert.Equal(HttpStatusCode.OK, maxRes.StatusCode);
        }

        // 23 ulteriori aggiornamenti -> totale 26 righe in DB, ma GET restituisce al massimo 20 voci nello storico.
        for (var i = 1; i <= 23; i++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            var cents = 400L + i * 10L;
            using var req = SendWithCsrf(HttpMethod.Put, $"/api/stations/{stationId}/rate", csrf, new { centsPerHour = cents });
            using var res = await adminHttp.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        // L'ultima tariffa e' 400 + 230 = 630 c/h.
        var lastCfg = await WaitForConfigAsync(agent, c => c.RateCentsPerHour == 630L, ct);
        Assert.Equal(630L, lastCfg.RateCentsPerHour);

        // Il pannello ha ricevuto StationChanged su /hubs/panel.
        var stationChange = await WaitForStationChangeAsync(panelHub, v => v.Id == stationId && v.RateCentsPerHour == 630L, ct);
        Assert.Equal(630L, stationChange.RateCentsPerHour);

        // GET /api/stations/{id}/rate limita history a 20 voci ordinate decrescenti, mentre il DB conserva tutte le 26 righe.
        using (var getRes = await adminHttp.GetAsync($"/api/stations/{stationId}/rate", ct))
        {
            Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await getRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Equal(630L, doc.RootElement.GetProperty("centsPerHour").GetInt64());
            var history = doc.RootElement.GetProperty("history");
            Assert.Equal(20, history.GetArrayLength());
            Assert.Equal(630L, history[0].GetProperty("centsPerHour").GetInt64());
            Assert.Equal(620L, history[1].GetProperty("centsPerHour").GetInt64());
        }

        var dbRateCount = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.StationRates.AsNoTracking().CountAsync(r => r.StationId == stationId, ct));
        Assert.Equal(26, dbRateCount);

        // GET /api/stations/{missing}/rate -> 404, body mancante/malformato -> 400 (eseguiti prima di avanzare di 60 min).
        using (var missingGet = await adminHttp.GetAsync($"/api/stations/{Guid.NewGuid()}/rate", ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, missingGet.StatusCode);
        }

        foreach (var badJson in new[] { "{}", """{"centsPerHour":null}""", "not-json" })
        {
            using var badReq = SendRawJsonWithCsrf(HttpMethod.Put, $"/api/stations/{stationId}/rate", csrf, badJson);
            using var badRes = await adminHttp.SendAsync(badReq, ct);
            Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);
        }

        // Chiude sessione 1 dopo 60 min: vale lo snapshot iniziale 300 c/h (caso 11 billing-rules).
        time.Advance(TimeSpan.FromMinutes(60) - TimeSpan.FromSeconds(23));
        var ended1 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(s1Id, Actor.Operator(admin.Id), cancellationToken: ct));
        Assert.True(ended1.IsOk);
        Assert.Equal(300L, ended1.Bill!.RateCentsPerHour);
        Assert.Equal(300L, ended1.Bill.AmountCents);

        // Liquida e completa la pulizia per poter aprire una nuova sessione, che deve usare la nuova tariffa (630 c/h).
        var settled = await SessionTestHelpers.WithSessionsAsync(factory, s => s.SettleBillAsync(s1Id, paid: true, Actor.Operator(admin.Id), ct));
        Assert.True(settled.IsOk);
        using (var scope = factory.Services.CreateScope())
        {
            var states = scope.ServiceProvider.GetRequiredService<IStationStateService>();
            var cleanDone = await states.ApplyAsync(stationId, StationTrigger.CleanupSucceeded, Actor.Agent(stationId), "test", ct);
            Assert.True(cleanDone.IsSuccess);
        }

        var s2 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, Actor.Operator(admin.Id), ct));
        Assert.True(s2.IsOk);
        var s2Row = await PanelAuthTestHost.WithDbAsync(factory, db => db.Sessions.AsNoTracking().SingleAsync(x => x.Id == s2.SessionId!.Value, ct));
        Assert.Equal(630L, s2Row.RateCentsPerHourSnapshot);
    }

    [Fact]
    [Trait("Req", "PN-12")]
    [Trait("Req", "TR-02")]
    [Trait("Req", "D-23")]
    [Trait("Req", "NF-09")]
    [Trait("Req", "NF-06")]
    public async Task PutSettings_Boundaries_DuplicateKeys_CatalogVersionRejected_ConfigChangedOnlyOnMinimumChange_AndNewSessionUsesNewMinimum()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = CreateHostWithAgentAndPanel(time);
        var ct = TestContext.Current.CancellationToken;

        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (station1Id, agent1) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _agent1 = agent1;
        var (station2Id, agent2) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 2, ct);
        await using var _agent2 = agent2;

        var (adminHttp, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _http = adminHttp;

        // Sessione su PC 1 aperta con minimo iniziale 30 min.
        var s1 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(station1Id, Actor.Operator(admin.Id), ct));
        Assert.True(s1.IsOk);

        // Aggiornare solo wakeTimeoutSeconds non invia ConfigChanged agli agenti.
        DrainConfigs(agent1);
        DrainConfigs(agent2);
        using (var wakeOnlyReq = SendWithCsrf(HttpMethod.Put, "/api/settings", csrf, new { wakeTimeoutSeconds = 30 }))
        using (var wakeOnlyRes = await adminHttp.SendAsync(wakeOnlyReq, ct))
        {
            Assert.Equal(HttpStatusCode.OK, wakeOnlyRes.StatusCode);
        }

        await Task.Delay(100, ct);
        Assert.Empty(agent1.Configs);
        Assert.Empty(agent2.Configs);

        // Limiti massimi e minimi validi accettati; cambio billingMinimumMinutes -> 60 notifica TUTTI gli agenti online.
        using (var boundsMaxReq = SendWithCsrf(HttpMethod.Put, "/api/settings", csrf, new
        {
            billingMinimumMinutes = 480,
            accessRequestTimeoutSeconds = 1800,
            panelInactivityMinutes = 480,
            wakeTimeoutSeconds = 900,
            alertsSessionHourly = true,
        }))
        using (var boundsMaxRes = await adminHttp.SendAsync(boundsMaxReq, ct))
        {
            Assert.Equal(HttpStatusCode.OK, boundsMaxRes.StatusCode);
        }

        Assert.Equal(480, (await WaitForConfigAsync(agent1, c => c.MinimumMinutes == 480, ct)).MinimumMinutes);
        Assert.Equal(480, (await WaitForConfigAsync(agent2, c => c.MinimumMinutes == 480, ct)).MinimumMinutes);

        // Imposta limiti minimi validi e poi billingMinimumMinutes = 60.
        using (var boundsMinReq = SendWithCsrf(HttpMethod.Put, "/api/settings", csrf, new
        {
            billingMinimumMinutes = 1,
            accessRequestTimeoutSeconds = 30,
            panelInactivityMinutes = 1,
            wakeTimeoutSeconds = 30,
            alertsSessionHourly = false,
        }))
        using (var boundsMinRes = await adminHttp.SendAsync(boundsMinReq, ct))
        {
            Assert.Equal(HttpStatusCode.OK, boundsMinRes.StatusCode);
        }

        using (var sixtyReq = SendWithCsrf(HttpMethod.Put, "/api/settings", csrf, new { billingMinimumMinutes = 60 }))
        using (var sixtyRes = await adminHttp.SendAsync(sixtyReq, ct))
        {
            Assert.Equal(HttpStatusCode.OK, sixtyRes.StatusCode);
        }

        Assert.Equal(60, (await WaitForConfigAsync(agent1, c => c.MinimumMinutes == 60, ct)).MinimumMinutes);
        Assert.Equal(60, (await WaitForConfigAsync(agent2, c => c.MinimumMinutes == 60, ct)).MinimumMinutes);

        // Verifica UpdatedBy salvato nel DB su Billing.MinimumMinutes.
        var minSetting = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Settings.AsNoTracking().SingleAsync(s => s.Key == SettingKeys.BillingMinimumMinutes, ct));
        Assert.Equal("60", minSetting.Value);
        Assert.Equal(admin.Id, minSetting.UpdatedBy);

        // Nuova sessione su PC 2 usa il nuovo minimo 60 min; sessione 1 su PC 1 mantiene 30 min (D-23).
        var s2 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(station2Id, Actor.Operator(admin.Id), ct));
        Assert.True(s2.IsOk);

        var end1 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(s1.SessionId!.Value, Actor.Operator(admin.Id), cancellationToken: ct));
        Assert.True(end1.IsOk);
        Assert.Equal(30, end1.Bill!.MinimumMinutes);
        Assert.Equal(150L, end1.Bill.AmountCents);

        var end2 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(s2.SessionId!.Value, Actor.Operator(admin.Id), cancellationToken: ct));
        Assert.True(end2.IsOk);
        Assert.Equal(60, end2.Bill!.MinimumMinutes);
        Assert.Equal(300L, end2.Bill.AmountCents);

        // Casi invalidi: limiti fuori range, Catalog.Version, chiavi duplicate case-insensitive, non-oggetto JSON.
        string[] invalidBodies =
        [
            """{"accessRequestTimeoutSeconds":29}""",
            """{"accessRequestTimeoutSeconds":1801}""",
            """{"panelInactivityMinutes":0}""",
            """{"panelInactivityMinutes":481}""",
            """{"wakeTimeoutSeconds":29}""",
            """{"wakeTimeoutSeconds":901}""",
            """{"Catalog.Version":2}""",
            """{"catalogVersion":2}""",
            """{"billingMinimumMinutes":30,"BillingMinimumMinutes":45}""",
            """[]""",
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
    public async Task ProfilesAndStationAssignment_CaseInsensitiveConflict_ValidationEdges_OptionalDisplayName_And404()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = CreateHostWithAgentAndPanel(time);
        var ct = TestContext.Current.CancellationToken;

        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (station1Id, agent1) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _agent1 = agent1;

        var (adminHttp, csrf, cookieHeader) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _http = adminHttp;
        await using var panelHub = FakePanelClient.Create(factory, cookieHeader);
        await panelHub.Connection.StartAsync(ct);

        Guid normalProfileId;
        Guid simProfileId;
        using (var getRes = await adminHttp.GetAsync("/api/profiles", ct))
        {
            Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await getRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var profiles = doc.RootElement.EnumerateArray().ToList();
            normalProfileId = profiles.Single(p => p.GetProperty("name").GetString() == "Normale").GetProperty("id").GetGuid();
            simProfileId = profiles.Single(p => p.GetProperty("name").GetString() == "Simulatore").GetProperty("id").GetGuid();
        }

        // Conflitto case-insensitive su nome di un altro profilo -> 409 Conflict.
        using (var ciConflictReq = SendWithCsrf(HttpMethod.Put, $"/api/profiles/{normalProfileId}", csrf, new
        {
            name = "sImUlAtOrE",
            overlayCombo = "Select+Start",
            excludedInputDevices = Array.Empty<string>(),
        }))
        using (var ciConflictRes = await adminHttp.SendAsync(ciConflictReq, ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, ciConflictRes.StatusCode);
        }

        // Cambio solo maiuscole/minuscole sul medesimo profilo + deduplica case-insensitive di excludedInputDevices -> 200 OK.
        using (var selfRenameReq = SendWithCsrf(HttpMethod.Put, $"/api/profiles/{normalProfileId}", csrf, new
        {
            name = "NORMALE",
            overlayCombo = "Guide+Start",
            excludedInputDevices = DuplicateDevicesCaseInsensitive,
        }))
        using (var selfRenameRes = await adminHttp.SendAsync(selfRenameReq, ct))
        {
            Assert.Equal(HttpStatusCode.OK, selfRenameRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await selfRenameRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Equal("NORMALE", doc.RootElement.GetProperty("name").GetString());
            Assert.Equal(2, doc.RootElement.GetProperty("excludedInputDevices").GetArrayLength());
        }

        // Validazione profilo: > 32 dispositivi, dispositivo > 128 car., dispositivo vuoto, control char, nome > 64 car. -> 400.
        object[] invalidProfilePayloads =
        [
            new { name = "Valid", overlayCombo = "Guide", excludedInputDevices = Enumerable.Range(1, 33).Select(i => $"Dev{i}").ToArray() },
            new { name = "Valid", overlayCombo = "Guide", excludedInputDevices = new[] { new string('a', 129) } },
            new { name = "Valid", overlayCombo = "Guide", excludedInputDevices = new[] { "   " } },
            new { name = "Valid", overlayCombo = "Guide", excludedInputDevices = new[] { "Fanatec\u0007" } },
            new { name = new string('n', 65), overlayCombo = "Guide", excludedInputDevices = Array.Empty<string>() },
            new { name = "Valid", overlayCombo = "Guide\nBad", excludedInputDevices = Array.Empty<string>() },
            new { name = "", overlayCombo = "Guide", excludedInputDevices = Array.Empty<string>() },
        ];

        foreach (var payload in invalidProfilePayloads)
        {
            using var badReq = SendWithCsrf(HttpMethod.Put, $"/api/profiles/{normalProfileId}", csrf, payload);
            using var badRes = await adminHttp.SendAsync(badReq, ct);
            Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);
        }

        // 404 su profilo inesistente e su postazione inesistente.
        using (var missingProfReq = SendWithCsrf(HttpMethod.Put, $"/api/profiles/{Guid.NewGuid()}", csrf, new
        {
            name = "Altro",
            overlayCombo = "Guide",
            excludedInputDevices = Array.Empty<string>(),
        }))
        using (var missingProfRes = await adminHttp.SendAsync(missingProfReq, ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, missingProfRes.StatusCode);
        }

        using (var missingStationReq = SendWithCsrf(HttpMethod.Put, $"/api/stations/{Guid.NewGuid()}/profile", csrf, new { profileId = simProfileId }))
        using (var missingStationRes = await adminHttp.SendAsync(missingStationReq, ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, missingStationRes.StatusCode);
        }

        // PUT /api/stations/{id}/profile con profileId inesistente / Guid.Empty / displayName invalido -> 400.
        object[] invalidAssignPayloads =
        [
            new { profileId = Guid.NewGuid() },
            new { profileId = Guid.Empty },
            new { profileId = simProfileId, displayName = "   " },
            new { profileId = simProfileId, displayName = new string('x', 65) },
            new { profileId = simProfileId, displayName = "PC\t1" },
        ];

        foreach (var payload in invalidAssignPayloads)
        {
            using var badReq = SendWithCsrf(HttpMethod.Put, $"/api/stations/{station1Id}/profile", csrf, payload);
            using var badRes = await adminHttp.SendAsync(badReq, ct);
            Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);
        }

        // Assegnazione profilo senza displayName: conserva il displayName corrente e notifica agente + pannello.
        var originalDisplayName = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Stations.AsNoTracking().Where(s => s.Id == station1Id).Select(s => s.DisplayName).SingleAsync(ct));

        using (var assignReq = SendWithCsrf(HttpMethod.Put, $"/api/stations/{station1Id}/profile", csrf, new { profileId = simProfileId }))
        using (var assignRes = await adminHttp.SendAsync(assignReq, ct))
        {
            Assert.Equal(HttpStatusCode.OK, assignRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await assignRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Equal(originalDisplayName, doc.RootElement.GetProperty("displayName").GetString());
            Assert.Equal("Simulatore", doc.RootElement.GetProperty("profileName").GetString());
        }

        var cfg = await WaitForConfigAsync(agent1, c => c.ProfileName == "Simulatore", ct);
        Assert.Equal(originalDisplayName, cfg.DisplayName);

        var panelUpdate = await WaitForStationChangeAsync(panelHub, v => v.Id == station1Id && v.ProfileName == "Simulatore", ct);
        Assert.Equal(originalDisplayName, panelUpdate.DisplayName);
    }

    [Fact]
    [Trait("Req", "WL-02")]
    [Trait("Req", "NF-06")]
    public async Task WakeSchedules_ValidationEdges_AndCreatedScheduleFiresInWakeScheduleService()
    {
        var ct = TestContext.Current.CancellationToken;
        // Lunedi' 7 dicembre 2026, 14:00:10 Europe/Rome (CET +01:00 -> 13:00:10 UTC).
        var monday140010 = new DateTimeOffset(2026, 12, 7, 13, 0, 10, TimeSpan.Zero);
        var time = new TimerTimeProvider(monday140010);
        var sender = new FakeWakePacketSender(time);

        await using var factory = WakeTestHost.Create(
            time,
            sender,
            settings: new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Wake:ScheduleCheckSeconds"] = "3600",
                ["Panel:Auth:Pbkdf2Iterations"] = PanelAuthTestHost.FastTestIterations.ToString(CultureInfo.InvariantCulture),
            });
        _ = factory.Server;

        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);

        // Prepara PC 1 spenta con MAC valido.
        var station1Id = await factory.WithDbAsync(async db =>
        {
            var s = await db.Stations.SingleAsync(x => x.Number == 1, ct);
            s.MacAddress = "AA-BB-CC-DD-EE-01";
            s.LastIp = "192.168.1.21";
            s.CurrentState = StationState.Off;
            await db.SaveChangesAsync(ct);
            return s.Id;
        });

        var (adminHttp, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _http = adminHttp;

        // Casi invalidi limite (localTime "24:00", "", "09:30:00", daysOfWeek -1, stationIds con Guid.Empty).
        object[] invalidPayloads =
        [
            new { localTime = "24:00", daysOfWeek = 1 },
            new { localTime = "", daysOfWeek = 1 },
            new { localTime = "09:30:00", daysOfWeek = 1 },
            new { localTime = "09:30", daysOfWeek = -1 },
            new { localTime = "09:30", daysOfWeek = 1, stationIds = new[] { Guid.Empty } },
            new { localTime = "09:30", daysOfWeek = 1, stationIds = new[] { station1Id, Guid.NewGuid() } },
        ];

        foreach (var payload in invalidPayloads)
        {
            using var badReq = SendWithCsrf(HttpMethod.Post, "/api/wake-schedules", csrf, payload);
            using var badRes = await adminHttp.SendAsync(badReq, ct);
            Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);
        }

        // POST valida con stationIds duplicato -> deduplicato, 201 Created con Location.
        Guid scheduleId;
        using (var createReq = SendWithCsrf(HttpMethod.Post, "/api/wake-schedules", csrf, new
        {
            stationIds = new[] { station1Id, station1Id },
            localTime = "14:00",
            daysOfWeek = (int)WakeDaysOfWeek.MondayToSaturday,
            isEnabled = true,
            thenMaintenance = false,
        }))
        using (var createRes = await adminHttp.SendAsync(createReq, ct))
        {
            Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await createRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            scheduleId = doc.RootElement.GetProperty("id").GetGuid();
            Assert.Equal($"/api/wake-schedules/{scheduleId:D}", createRes.Headers.Location?.ToString());
            Assert.Single(doc.RootElement.GetProperty("stationIds").EnumerateArray());
        }

        // WakeScheduleService legge ed esegue la sveglia appena creata via API.
        var scheduler = factory.Services.GetRequiredService<WakeScheduleService>();
        Assert.Equal(1, await scheduler.CheckOnceAsync(ct));
        Assert.Equal(3, sender.Sent.Count);

        // GET /api/wake-schedules riflette LastFiredAt aggiornato.
        using (var listRes = await adminHttp.GetAsync("/api/wake-schedules", ct))
        {
            Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await listRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var item = Assert.Single(doc.RootElement.EnumerateArray());
            Assert.Equal(scheduleId, item.GetProperty("id").GetGuid());
            Assert.Equal(monday140010, item.GetProperty("lastFiredAt").GetDateTimeOffset());
        }

        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.Contains(audits, a => a.Action == AuditActions.WakeScheduleCreated && a.TargetId == scheduleId.ToString());
        Assert.Contains(audits, a => a.Action == AuditActions.WakeScheduleFired && a.TargetId == scheduleId.ToString());
    }

    [Fact]
    [Trait("Req", "PN-14")]
    [Trait("Req", "SC-13")]
    [Trait("Req", "SC-14")]
    public async Task ConfigEndpoints_RejectAnonymousAndAgentBearerTokenWith401_AndWrongCsrfWith403()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = CreateHostWithAgentAndPanel(time);
        var ct = TestContext.Current.CancellationToken;

        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var enrolled = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        var profileId = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.StationProfiles.AsNoTracking().Select(p => p.Id).FirstAsync(ct));

        (HttpMethod Method, string Url, object? Body)[] allEndpoints =
        [
            (HttpMethod.Get, $"/api/stations/{enrolled.StationId}/rate", null),
            (HttpMethod.Put, $"/api/stations/{enrolled.StationId}/rate", new { centsPerHour = 400L }),
            (HttpMethod.Put, $"/api/stations/{enrolled.StationId}/profile", new { profileId }),
            (HttpMethod.Get, "/api/profiles", null),
            (HttpMethod.Put, $"/api/profiles/{profileId}", new { name = "X", overlayCombo = "Guide", excludedInputDevices = Array.Empty<string>() }),
            (HttpMethod.Get, "/api/settings", null),
            (HttpMethod.Put, "/api/settings", new { billingMinimumMinutes = 45 }),
            (HttpMethod.Get, "/api/wake-schedules", null),
            (HttpMethod.Post, "/api/wake-schedules", new { localTime = "09:00", daysOfWeek = 127 }),
            (HttpMethod.Put, $"/api/wake-schedules/{Guid.NewGuid()}", new { localTime = "09:00", daysOfWeek = 127 }),
            (HttpMethod.Delete, $"/api/wake-schedules/{Guid.NewGuid()}", null),
        ];

        // 1. Anonimo -> 401 su tutti gli 11 endpoint.
        using (var anon = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false))
        {
            foreach (var (method, url, body) in allEndpoints)
            {
                using var req = new HttpRequestMessage(method, url);
                if (body is not null)
                {
                    req.Content = JsonContent.Create(body);
                }

                using var res = await anon.SendAsync(req, ct);
                Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
            }
        }

        // 2. Token Bearer agente -> 401 su tutti gli 11 endpoint (isolamento SC-13/SC-14).
        using (var agentClient = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false))
        {
            agentClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", enrolled.Token);
            foreach (var (method, url, body) in allEndpoints)
            {
                using var req = new HttpRequestMessage(method, url);
                if (body is not null)
                {
                    req.Content = JsonContent.Create(body);
                }

                using var res = await agentClient.SendAsync(req, ct);
                Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
            }
        }

        // 3. Admin autenticato con token CSRF errato -> 403 su tutte le 7 mutazioni.
        var (adminHttp, _, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _adminHttp = adminHttp;
        foreach (var (method, url, body) in allEndpoints.Where(e => e.Method != HttpMethod.Get))
        {
            using var req = new HttpRequestMessage(method, url);
            req.Headers.Add(PanelAuthentication.CsrfHeaderName, "wrong-csrf-token");
            if (body is not null)
            {
                req.Content = JsonContent.Create(body);
            }

            using var res = await adminHttp.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-09")]
    public async Task SpaHosting_BlocksPathTraversal_NeverServesHtmlForReservedRoutes_AndPreservesMediaCsp()
    {
        var ct = TestContext.Current.CancellationToken;
        using var parentDir = new TempDirectory("qa-spa-parent");
        var secretFile = Path.Combine(parentDir.Path, "secret.json");
        await File.WriteAllTextAsync(secretFile, """{"secret":"top-secret-value"}""", ct);

        var staticRoot = Path.Combine(parentDir.Path, "dist");
        var assetsDir = Path.Combine(staticRoot, "assets");
        Directory.CreateDirectory(assetsDir);
        await File.WriteAllTextAsync(
            Path.Combine(staticRoot, "index.html"),
            "<!doctype html><html><body><div id=\"root\">panel</div></body></html>",
            ct);
        await File.WriteAllTextAsync(Path.Combine(assetsDir, "main.hash123.js"), "console.log('spa');", ct);

        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(
            time,
            extraSettings: new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Panel:ServeStaticPanel"] = "true",
                ["Panel:StaticRoot"] = staticRoot,
            });

        using var client = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);

        // Rotte SPA richieste: /, /postazioni, /cassa -> 200 HTML, no-cache, CSP senza 'unsafe-inline', header sicurezza.
        foreach (var route in new[] { "/", "/postazioni", "/cassa" })
        {
            using var res = await client.GetAsync(route, ct);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("text/html", res.Content.Headers.ContentType?.MediaType);
            Assert.Equal("no-cache", res.Headers.CacheControl?.ToString());
            AssertStrictSecurityHeaders(res);
            var html = await res.Content.ReadAsStringAsync(ct);
            Assert.Contains("<div id=\"root\">panel</div>", html, StringComparison.Ordinal);
        }

        // Asset esistente -> immutable; asset mancante -> 404 non-HTML.
        using (var assetRes = await client.GetAsync("/assets/main.hash123.js", ct))
        {
            Assert.Equal(HttpStatusCode.OK, assetRes.StatusCode);
            Assert.Equal(PanelStaticFilesExtensions.ImmutableAssetsCacheControl, assetRes.Headers.CacheControl?.ToString());
            AssertStrictSecurityHeaders(assetRes);
        }

        using (var missingAsset = await client.GetAsync("/assets/nonexistent.js", ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, missingAsset.StatusCode);
            Assert.DoesNotContain("root", await missingAsset.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
        }

        // Prefissi riservati inesistenti -> 404/401, MAI 200 HTML.
        foreach (var reserved in new[] { "/api/nonexistent", "/agent/nonexistent", "/hubs/nonexistent", "/health/nonexistent" })
        {
            using var res = await client.GetAsync(reserved, ct);
            Assert.True(
                res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized,
                $"Atteso 404/401 per {reserved}, ottenuto {(int)res.StatusCode}");
            var body = await res.Content.ReadAsStringAsync(ct);
            Assert.DoesNotContain("<div id=\"root\">", body, StringComparison.Ordinal);
        }

        // Path traversal fuori da StaticRoot -> 404/400 e MAI il contenuto di secret.json.
        foreach (var traversal in new[]
        {
            "/../secret.json",
            "/%2e%2e/secret.json",
            "/assets/../../secret.json",
            "/assets/%2e%2e/%2e%2e/secret.json",
            "/%2e%2e%2fsecret.json",
        })
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, traversal);
            using var res = await client.SendAsync(req, ct);
            Assert.True(
                res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest,
                $"Atteso 404/400 per {traversal}, ottenuto {(int)res.StatusCode}");
            var body = await res.Content.ReadAsStringAsync(ct);
            Assert.DoesNotContain("top-secret-value", body, StringComparison.Ordinal);
        }

        // /api/media/{id} preserva la propria CSP piu' restrittiva ("default-src 'none'").
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (adminHttp, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _adminHttp = adminHttp;

        using var form = new MultipartFormDataContent();
        using var pngContent = new ByteArrayContent(TestImageFactory.CreatePng(32, 32));
        pngContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(pngContent, "file", "cover.png");
        using var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/api/media") { Content = form };
        uploadReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);

        string mediaUrl;
        using (var uploadRes = await adminHttp.SendAsync(uploadReq, ct))
        {
            Assert.Equal(HttpStatusCode.Created, uploadRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await uploadRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            mediaUrl = doc.RootElement.GetProperty("url").GetString()!;
        }

        using (var mediaRes = await adminHttp.GetAsync(mediaUrl, ct))
        {
            Assert.Equal(HttpStatusCode.OK, mediaRes.StatusCode);
            Assert.True(mediaRes.Headers.TryGetValues("Content-Security-Policy", out var mediaCsp));
            Assert.Equal("default-src 'none'", string.Join("; ", mediaCsp));
        }
    }

    private static UnderdomeServerFactory CreateHostWithAgentAndPanel(TimerTimeProvider time)
        => SessionTestHelpers.CreateHost(time, new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Panel:Auth:Pbkdf2Iterations"] = PanelAuthTestHost.FastTestIterations.ToString(CultureInfo.InvariantCulture),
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

    private static void DrainConfigs(FakeAgent agent)
    {
        while (agent.Configs.TryDequeue(out _))
        {
        }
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

    private static async Task<PanelStationView> WaitForStationChangeAsync(
        FakePanelClient panel,
        Func<PanelStationView, bool> predicate,
        CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            while (panel.StationChanges.TryDequeue(out var view))
            {
                if (predicate(view))
                {
                    return view;
                }
            }

            await Task.Delay(25, ct);
        }

        throw new TimeoutException("StationChanged atteso non ricevuto sul pannello entro 5 secondi.");
    }

    private static void AssertStrictSecurityHeaders(HttpResponseMessage response)
    {
        Assert.True(response.Headers.TryGetValues("X-Content-Type-Options", out var nosniff));
        Assert.Contains("nosniff", nosniff);

        Assert.True(response.Headers.TryGetValues("X-Frame-Options", out var frameOptions));
        Assert.Contains("DENY", frameOptions);

        Assert.True(response.Headers.TryGetValues("Referrer-Policy", out var referrer));
        Assert.Contains("no-referrer", referrer);

        Assert.True(response.Headers.TryGetValues("Permissions-Policy", out var permissions));
        Assert.Contains(PanelSecurityHeadersMiddleware.PermissionsPolicyValue, permissions);

        Assert.True(response.Headers.TryGetValues("Content-Security-Policy", out var cspValues));
        var csp = string.Join("; ", cspValues);
        Assert.DoesNotContain("unsafe-inline", csp, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("default-src 'self'", csp, StringComparison.Ordinal);
        Assert.Contains("script-src 'self'", csp, StringComparison.Ordinal);
        Assert.Contains("style-src 'self'", csp, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
        Assert.Contains("object-src 'none'", csp, StringComparison.Ordinal);
    }
}
