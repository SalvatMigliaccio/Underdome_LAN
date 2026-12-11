using System.Net;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: PN-14, SC-13, SC-14 - tutte le rotte e /hubs/panel rifiutano anonimi (401); endpoint Admin rifiutano Operator (403) (criterio 2).
public sealed class PanelAuthorizationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "SC-13")]
    [Trait("Req", "PN-14")]
    public async Task AnonymousRequests_AreRejectedWith401_OnAllEndpointsAndPanelHub()
    {
        await using var factory = PanelAuthTestHost.Create();
        var stationId = await PanelAuthTestHost.WithDbAsync(factory, db => db.Stations.Select(s => s.Id).FirstAsync(Ct));
        var randomId = Guid.NewGuid();

        using var anon = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);

        var getRoutes = new[]
        {
            "/api/stations",
            $"/api/stations/{stationId:D}",
            "/api/access-requests",
            "/api/alerts",
        };
        foreach (var route in getRoutes)
        {
            using var res = await anon.GetAsync(route, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        // Anche senza cookie, la policy di autorizzazione gira prima del filtro CSRF o restituisce 401.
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
            using var res = await anon.SendAsync(req, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        // Hub /hubs/panel rifiuta connessioni anonime.
        await using var anonHub = FakePanelClient.Create(factory, cookieHeader: null);
        await Assert.ThrowsAnyAsync<Exception>(() => anonHub.Connection.StartAsync(Ct));
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "SC-13")]
    public async Task Operator_Gets403OnAdminEndpoints_WhileAdminSucceeds()
    {
        await using var factory = PanelAuthTestHost.Create();
        var stationId = await PanelAuthTestHost.WithDbAsync(factory, db => db.Stations.Select(s => s.Id).FirstAsync(Ct));

        var oper = await PanelAuthTestHost.SeedOperatorAsync(factory, "StaffOp", "112233", OperatorRole.Operator);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "BossAdmin", "445566", OperatorRole.Admin);

        var (opHttp, opCsrf, _) = await FakePanelClient.LoginAsync(factory, oper.Id, "112233");
        var (adminHttp, adminCsrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "445566");
        using var _1 = opHttp;
        using var _2 = adminHttp;

        // Operator puo' leggere /api/stations, ma riceve 403 su enrollment-code e revoke-token.
        using (var stationsRes = await opHttp.GetAsync("/api/stations", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, stationsRes.StatusCode);
        }

        using (var opEnroll = await opHttp.SendAsync(FakePanelClient.PostWithCsrf($"/api/stations/{stationId:D}/enrollment-code", opCsrf), Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, opEnroll.StatusCode);
        }

        using (var opRevoke = await opHttp.SendAsync(FakePanelClient.PostWithCsrf($"/api/stations/{stationId:D}/revoke-token", opCsrf), Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, opRevoke.StatusCode);
        }

        // Mutazione senza CSRF header -> 403 anche per Admin.
        using (var noCsrf = await adminHttp.PostAsync($"/api/stations/{stationId:D}/enrollment-code", content: null, Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, noCsrf.StatusCode);
        }

        // Admin con CSRF -> 200 su enrollment-code (con Cache-Control: no-store) e 204 su revoke-token.
        using (var adminEnroll = await adminHttp.SendAsync(FakePanelClient.PostWithCsrf($"/api/stations/{stationId:D}/enrollment-code", adminCsrf), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, adminEnroll.StatusCode);
            Assert.Contains("no-store", adminEnroll.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        using (var adminRevoke = await adminHttp.SendAsync(FakePanelClient.PostWithCsrf($"/api/stations/{stationId:D}/revoke-token", adminCsrf), Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, adminRevoke.StatusCode);
        }
    }
}
