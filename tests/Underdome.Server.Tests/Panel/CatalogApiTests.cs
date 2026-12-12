using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Underdome.Domain.Stations;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: PN-10, NF-06, SC-14 - CRUD catalogo, ordinamento, assegnazioni, soft-delete (Q50) e autorizzazione ruoli (piano 019, criteri 1 e 8).
public sealed class CatalogApiTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly string[] Cs2Matchers = ["cs2.exe"];

    [Fact]
    [Trait("Req", "PN-10")]
    [Trait("Req", "NF-06")]
    public async Task CrudReorderAssignAndSoftDelete_IncrementsCatalogVersionAndWritesAudit()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var nonAdmin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Staff", "654321", OperatorRole.Operator);

        var stationIds = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Stations.AsNoTracking().OrderBy(s => s.Number).Select(s => s.Id).ToListAsync());
        Assert.True(stationIds.Count >= 10);
        var firstTen = stationIds.Take(10).ToList();

        var (adminHttp, adminCsrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _adminHttp = adminHttp;
        var (opHttp, opCsrf, _) = await FakePanelClient.LoginAsync(factory, nonAdmin.Id, "654321");
        using var _opHttp = opHttp;
        var ct = TestContext.Current.CancellationToken;

        // Operator non-admin riceve 403 sulle mutazioni, ma 200 su GET /api/catalog
        using (var getOp = await opHttp.GetAsync("/api/catalog", ct))
        {
            Assert.Equal(HttpStatusCode.OK, getOp.StatusCode);
        }

        using (var postOp = SendWithCsrf(HttpMethod.Post, "/api/catalog", opCsrf, new
        {
            name = "Denied",
            kind = "App",
            launcher = "None",
            launchCommand = "C:\\Apps\\Discord.exe",
        }))
        using (var resOp = await opHttp.SendAsync(postOp, ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, resOp.StatusCode);
        }

        // 1. Create item A (version -> 1)
        Guid itemAId;
        using (var req = SendWithCsrf(HttpMethod.Post, "/api/catalog", adminCsrf, new
        {
            name = "Counter-Strike 2",
            kind = "Game",
            launcher = "Steam",
            launchCommand = "steam://rungameid/730",
            executableMatchers = Cs2Matchers,
            description = "FPS tattico",
            stationIds = firstTen,
        }))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            itemAId = doc.RootElement.GetProperty("id").GetGuid();
            Assert.Equal("games", doc.RootElement.GetProperty("row").GetString());
            Assert.Equal(10, doc.RootElement.GetProperty("stationIds").GetArrayLength());
        }

        Assert.Equal(1L, await GetCatalogVersionAsync(adminHttp, ct));

        // 2. Create item B (version -> 2)
        Guid itemBId;
        using (var req = SendWithCsrf(HttpMethod.Post, "/api/catalog", adminCsrf, new
        {
            name = "Discord",
            kind = "App",
            launcher = "None",
            launchCommand = "C:\\Program Files\\Discord\\Discord.exe",
            description = "Chat vocale",
        }))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            itemBId = doc.RootElement.GetProperty("id").GetGuid();
            Assert.Equal("apps", doc.RootElement.GetProperty("row").GetString());
        }

        Assert.Equal(2L, await GetCatalogVersionAsync(adminHttp, ct));

        // 3. Update item A (version -> 3)
        using (var req = SendWithCsrf(HttpMethod.Put, $"/api/catalog/{itemAId}", adminCsrf, new
        {
            name = "CS2",
            kind = "Game",
            launcher = "Steam",
            launchCommand = "steam://rungameid/730",
            executableMatchers = Cs2Matchers,
            description = "Counter-Strike 2 aggiornato",
        }))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Equal("CS2", doc.RootElement.GetProperty("name").GetString());
            Assert.Equal(2L, doc.RootElement.GetProperty("version").GetInt64());
            // stationIds non passato => assegnazioni preservate
            Assert.Equal(10, doc.RootElement.GetProperty("stationIds").GetArrayLength());
        }

        Assert.Equal(3L, await GetCatalogVersionAsync(adminHttp, ct));

        // 4. Reorder: B prima di A (version -> 4)
        using (var req = SendWithCsrf(HttpMethod.Put, "/api/catalog/order", adminCsrf, new
        {
            orderedIds = new[] { itemBId, itemAId },
        }))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        using (var getRes = await adminHttp.GetAsync("/api/catalog", ct))
        {
            Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await getRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Equal(4L, doc.RootElement.GetProperty("catalogVersion").GetInt64());
            var items = doc.RootElement.GetProperty("items");
            Assert.Equal(2, items.GetArrayLength());
            Assert.Equal(itemBId, items[0].GetProperty("id").GetGuid());
            Assert.Equal(itemAId, items[1].GetProperty("id").GetGuid());
        }

        // 5. Assign item B solo alle prime 2 postazioni (version -> 5)
        using (var req = SendWithCsrf(HttpMethod.Put, $"/api/catalog/{itemBId}/stations", adminCsrf, new
        {
            stationIds = firstTen.Take(2).ToArray(),
        }))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Equal(2, doc.RootElement.GetProperty("stationIds").GetArrayLength());
        }

        Assert.Equal(5L, await GetCatalogVersionAsync(adminHttp, ct));

        // 6. Soft-delete item A (Q50, version -> 6)
        using (var req = SendWithCsrf(HttpMethod.Delete, $"/api/catalog/{itemAId}", adminCsrf))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        }

        // Item A sparisce da GET /api/catalog ma resta in DB con IsEnabled = false e 0 assegnazioni
        using (var getRes = await adminHttp.GetAsync("/api/catalog", ct))
        {
            using var doc = await JsonDocument.ParseAsync(await getRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Equal(6L, doc.RootElement.GetProperty("catalogVersion").GetInt64());
            var items = doc.RootElement.GetProperty("items");
            Assert.Equal(1, items.GetArrayLength());
            Assert.Equal(itemBId, items[0].GetProperty("id").GetGuid());
        }

        var (dbItem, remainingAssignments) = await PanelAuthTestHost.WithDbAsync(factory, async db =>
        {
            var row = await db.CatalogItems.AsNoTracking().SingleAsync(c => c.Id == itemAId, ct);
            var count = await db.CatalogAssignments.AsNoTracking().CountAsync(a => a.CatalogItemId == itemAId, ct);
            return (row, count);
        });
        Assert.False(dbItem.IsEnabled);
        Assert.Equal(0, remainingAssignments);

        // Verifica AuditEntry con Actor.Operator(admin.Id)
        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.Contains(audits, a => a.Action == AuditActions.CatalogItemCreated && a.ActorType == ActorType.Operator && a.ActorId == admin.Id);
        Assert.Contains(audits, a => a.Action == AuditActions.CatalogItemUpdated && a.ActorType == ActorType.Operator && a.ActorId == admin.Id);
        Assert.Contains(audits, a => a.Action == AuditActions.CatalogOrderUpdated && a.ActorType == ActorType.Operator && a.ActorId == admin.Id);
        Assert.Contains(audits, a => a.Action == AuditActions.CatalogAssignmentsUpdated && a.ActorType == ActorType.Operator && a.ActorId == admin.Id);
        Assert.Contains(audits, a => a.Action == AuditActions.CatalogItemDeleted && a.ActorType == ActorType.Operator && a.ActorId == admin.Id);
    }

    private static HttpRequestMessage SendWithCsrf(HttpMethod method, string url, string csrf, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
        if (body is not null)
        {
            req.Content = JsonContent.Create(body, options: WebJson);
        }

        return req;
    }

    private static async Task<long> GetCatalogVersionAsync(HttpClient http, CancellationToken ct)
    {
        using var res = await http.GetAsync("/api/catalog", ct);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return doc.RootElement.GetProperty("catalogVersion").GetInt64();
    }
}
