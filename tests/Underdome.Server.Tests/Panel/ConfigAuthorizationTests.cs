using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: PN-14, SC-14 - autorizzazione Admin vs Operator e protezione CSRF su tutte le mutazioni di configurazione (piano 020, criterio 5).
public sealed class ConfigAuthorizationTests
{
    [Fact]
    [Trait("Req", "PN-14")]
    [Trait("Req", "SC-14")]
    public async Task OperatorCanReadConfig_ButReceives403OnAllConfigMutations()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Staff", "654321", OperatorRole.Operator);
        var stationId = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Stations.AsNoTracking().OrderBy(s => s.Number).Select(s => s.Id).FirstAsync(ct));
        var profileId = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.StationProfiles.AsNoTracking().Select(p => p.Id).FirstAsync(ct));

        var (opHttp, opCsrf, _) = await FakePanelClient.LoginAsync(factory, op.Id, "654321");
        using var _http = opHttp;

        // Lettura consentita a Operator
        foreach (var path in new[] { $"/api/stations/{stationId}/rate", "/api/profiles", "/api/settings", "/api/wake-schedules" })
        {
            using var res = await opHttp.GetAsync(path, ct);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        // Mutazioni rifiutate con 403 Forbidden per Operator (anche con CSRF valido)
        (HttpMethod Method, string Url, object? Body)[] mutations =
        [
            (HttpMethod.Put, $"/api/stations/{stationId}/rate", new { centsPerHour = 400L }),
            (HttpMethod.Put, $"/api/stations/{stationId}/profile", new { profileId }),
            (HttpMethod.Put, $"/api/profiles/{profileId}", new { name = "X", overlayCombo = "Guide", excludedInputDevices = Array.Empty<string>() }),
            (HttpMethod.Put, "/api/settings", new { billingMinimumMinutes = 45 }),
            (HttpMethod.Post, "/api/wake-schedules", new { localTime = "09:00", daysOfWeek = 127 }),
            (HttpMethod.Put, $"/api/wake-schedules/{Guid.NewGuid()}", new { localTime = "09:00", daysOfWeek = 127 }),
            (HttpMethod.Delete, $"/api/wake-schedules/{Guid.NewGuid()}", null),
        ];

        foreach (var (method, url, body) in mutations)
        {
            using var req = new HttpRequestMessage(method, url);
            req.Headers.Add(PanelAuthentication.CsrfHeaderName, opCsrf);
            if (body is not null)
            {
                req.Content = JsonContent.Create(body);
            }

            using var res = await opHttp.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task AdminWithoutCsrf_Receives403OnAllConfigMutations_AndAnonymousReceives401()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;

        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var stationId = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Stations.AsNoTracking().OrderBy(s => s.Number).Select(s => s.Id).FirstAsync(ct));
        var profileId = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.StationProfiles.AsNoTracking().Select(p => p.Id).FirstAsync(ct));

        var (adminHttp, _, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _adminHttp = adminHttp;

        (HttpMethod Method, string Url, object? Body)[] mutations =
        [
            (HttpMethod.Put, $"/api/stations/{stationId}/rate", new { centsPerHour = 400L }),
            (HttpMethod.Put, $"/api/stations/{stationId}/profile", new { profileId }),
            (HttpMethod.Put, $"/api/profiles/{profileId}", new { name = "X", overlayCombo = "Guide", excludedInputDevices = Array.Empty<string>() }),
            (HttpMethod.Put, "/api/settings", new { billingMinimumMinutes = 45 }),
            (HttpMethod.Post, "/api/wake-schedules", new { localTime = "09:00", daysOfWeek = 127 }),
            (HttpMethod.Put, $"/api/wake-schedules/{Guid.NewGuid()}", new { localTime = "09:00", daysOfWeek = 127 }),
            (HttpMethod.Delete, $"/api/wake-schedules/{Guid.NewGuid()}", null),
        ];

        foreach (var (method, url, body) in mutations)
        {
            using var req = new HttpRequestMessage(method, url);
            if (body is not null)
            {
                req.Content = JsonContent.Create(body);
            }

            using var res = await adminHttp.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        // Utente non autenticato -> 401 Unauthorized su GET
        using var anon = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);
        using var anonRes = await anon.GetAsync("/api/settings", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonRes.StatusCode);
    }
}
