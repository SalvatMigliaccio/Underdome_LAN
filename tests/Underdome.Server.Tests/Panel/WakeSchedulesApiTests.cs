using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;
using Underdome.Server.Wake;

namespace Underdome.Server.Tests.Panel;

// Req: WL-02, NF-06 - CRUD sveglie programmate Wake-on-LAN e validazione (piano 020, criterio 4).
public sealed class WakeSchedulesApiTests
{
    [Fact]
    [Trait("Req", "WL-02")]
    [Trait("Req", "NF-06")]
    public async Task CrudWakeSchedules_PersistsValidSchedules_WritesAudit_AndRejectsInvalidInputs()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;

        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var stationIds = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Stations.AsNoTracking().OrderBy(s => s.Number).Select(s => s.Id).Take(2).ToListAsync(ct));
        Assert.Equal(2, stationIds.Count);

        var (adminHttp, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _http = adminHttp;

        // 1. POST /api/wake-schedules valida -> 201 Created
        Guid scheduleId;
        using (var createReq = SendWithCsrf(HttpMethod.Post, "/api/wake-schedules", csrf, new
        {
            stationIds,
            localTime = "09:30",
            daysOfWeek = (int)WakeDaysOfWeek.MondayToSaturday,
            isEnabled = true,
            thenMaintenance = true,
        }))
        using (var createRes = await adminHttp.SendAsync(createReq, ct))
        {
            Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await createRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            scheduleId = doc.RootElement.GetProperty("id").GetGuid();
            Assert.Equal("09:30", doc.RootElement.GetProperty("localTime").GetString());
            Assert.Equal((int)WakeDaysOfWeek.MondayToSaturday, doc.RootElement.GetProperty("daysOfWeek").GetInt32());
            Assert.True(doc.RootElement.GetProperty("isEnabled").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("thenMaintenance").GetBoolean());
            Assert.Equal(2, doc.RootElement.GetProperty("stationIds").GetArrayLength());
        }

        // 2. GET /api/wake-schedules restituisce la sveglia creata
        using (var listRes = await adminHttp.GetAsync("/api/wake-schedules", ct))
        {
            Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await listRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var list = doc.RootElement.EnumerateArray().ToList();
            Assert.Single(list);
            Assert.Equal(scheduleId, list[0].GetProperty("id").GetGuid());
        }

        // 3. PUT /api/wake-schedules/{id} aggiorna ora, giorni e svuota stationIds (= tutte)
        using (var updateReq = SendWithCsrf(HttpMethod.Put, $"/api/wake-schedules/{scheduleId}", csrf, new
        {
            stationIds = Array.Empty<Guid>(),
            localTime = "14:15",
            daysOfWeek = (int)WakeDaysOfWeek.All,
            isEnabled = false,
            thenMaintenance = false,
        }))
        using (var updateRes = await adminHttp.SendAsync(updateReq, ct))
        {
            Assert.Equal(HttpStatusCode.OK, updateRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await updateRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Equal("14:15", doc.RootElement.GetProperty("localTime").GetString());
            Assert.Equal(127, doc.RootElement.GetProperty("daysOfWeek").GetInt32());
            Assert.False(doc.RootElement.GetProperty("isEnabled").GetBoolean());
            Assert.Equal(0, doc.RootElement.GetProperty("stationIds").GetArrayLength());
        }

        // 4. DELETE /api/wake-schedules/{id} -> 204 No Content
        using (var delReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/wake-schedules/{scheduleId}"))
        {
            delReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var delRes = await adminHttp.SendAsync(delReq, ct);
            Assert.Equal(HttpStatusCode.NoContent, delRes.StatusCode);
        }

        // 5. GET /api/wake-schedules ora e' vuoto
        using (var emptyRes = await adminHttp.GetAsync("/api/wake-schedules", ct))
        {
            Assert.Equal(HttpStatusCode.OK, emptyRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await emptyRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Empty(doc.RootElement.EnumerateArray());
        }

        // Audit Created, Updated, Deleted presenti
        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.Contains(audits, a => a.Action == AuditActions.WakeScheduleCreated && a.TargetId == scheduleId.ToString());
        Assert.Contains(audits, a => a.Action == AuditActions.WakeScheduleUpdated && a.TargetId == scheduleId.ToString());
        Assert.Contains(audits, a => a.Action == AuditActions.WakeScheduleDeleted && a.TargetId == scheduleId.ToString());

        // Casi invalidi -> 400 Bad Request
        object[] invalidPayloads =
        [
            new { localTime = "09:00", daysOfWeek = 0 },
            new { localTime = "09:00", daysOfWeek = 128 },
            new { localTime = "25:99", daysOfWeek = 127 },
            new { localTime = "9:00", daysOfWeek = 127 },
            new { localTime = "09:00", daysOfWeek = 127, stationIds = new[] { Guid.NewGuid() } },
        ];

        foreach (var payload in invalidPayloads)
        {
            using var badReq = SendWithCsrf(HttpMethod.Post, "/api/wake-schedules", csrf, payload);
            using var badRes = await adminHttp.SendAsync(badReq, ct);
            Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);
        }

        // PUT/DELETE inesistente -> 404 Not Found
        var missingId = Guid.NewGuid();
        using (var missingPut = SendWithCsrf(HttpMethod.Put, $"/api/wake-schedules/{missingId}", csrf, new { localTime = "10:00", daysOfWeek = 1 }))
        using (var res = await adminHttp.SendAsync(missingPut, ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }

        using (var missingDel = new HttpRequestMessage(HttpMethod.Delete, $"/api/wake-schedules/{missingId}"))
        {
            missingDel.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var res = await adminHttp.SendAsync(missingDel, ct);
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }
    }

    private static HttpRequestMessage SendWithCsrf(HttpMethod method, string url, string csrf, object body)
    {
        var req = new HttpRequestMessage(method, url)
        {
            Content = JsonContent.Create(body),
        };
        req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
        return req;
    }
}
