using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Underdome.Domain.Stations;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: PN-14, SC-14, NF-06 - login, cookie HttpOnly/Secure/SameSite=Strict, /api/auth/me, logout,
// scadenza per inattivita', X-Underdome-Background: 1, audit e nessun segreto nei log (criteri 3, 4, 8).
public sealed class AuthEndpointsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "PN-14")]
    [Trait("Req", "SC-14")]
    public async Task GetLoginOperators_Anonymous_ReturnsOnlyEnabledIdAndNameOrdered()
    {
        await using var factory = PanelAuthTestHost.Create();
        var zoe = await PanelAuthTestHost.SeedOperatorAsync(factory, "Zoe", "111111", OperatorRole.Operator);
        var max = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "222222", OperatorRole.Admin);
        var disabled = await PanelAuthTestHost.SeedOperatorAsync(factory, "Disattivo", "333333", OperatorRole.Operator);
        await PanelAuthTestHost.WithDbAsync(factory, async db =>
        {
            var entity = await db.Operators.SingleAsync(o => o.Id == disabled.Id, Ct);
            entity.IsEnabled = false;
            await db.SaveChangesAsync(Ct);
        });

        using var client = PanelAuthTestHost.CreateHttpsClient(factory);
        using var response = await client.GetAsync("/api/auth/operators", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());

        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        var array = doc.RootElement;
        Assert.Equal(2, array.GetArrayLength());
        Assert.Equal(max.Id, array[0].GetProperty("id").GetGuid());
        Assert.Equal("Max", array[0].GetProperty("name").GetString());
        Assert.Equal(zoe.Id, array[1].GetProperty("id").GetGuid());
        Assert.Equal("Zoe", array[1].GetProperty("name").GetString());

        // Q45: mai ruoli, hash o stato lockout.
        Assert.False(array[0].TryGetProperty("role", out _));
        Assert.False(array[0].TryGetProperty("pinHash", out _));
        Assert.False(array[0].TryGetProperty("lockedUntil", out _));
        Assert.False(array[0].TryGetProperty("securityStamp", out _));
    }

    [Theory]
    [InlineData("Development", PanelAuthentication.DevelopmentCookieName)]
    [InlineData("Production", PanelAuthentication.ProductionCookieName)]
    [Trait("Req", "PN-14")]
    [Trait("Req", "SC-14")]
    public async Task Login_ValidPin_SetsHardenedCookieAndAllowsGetMe(string environment, string expectedCookieName)
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time, environment);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "246810", OperatorRole.Admin);

        using var client = PanelAuthTestHost.CreateHttpsClient(factory);
        using var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { operatorId = admin.Id, pin = "246810" },
            Ct);

        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
        Assert.True(loginResponse.Headers.CacheControl?.NoStore);

        var setCookies = loginResponse.Headers.GetValues("Set-Cookie").ToList();
        var sessionCookie = Assert.Single(setCookies, c => c.StartsWith(expectedCookieName + "=", StringComparison.Ordinal));
        Assert.Contains("httponly", sessionCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", sessionCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", sessionCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", sessionCookie, StringComparison.OrdinalIgnoreCase);

        using (var doc = await JsonDocument.ParseAsync(await loginResponse.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct))
        {
            var op = doc.RootElement.GetProperty("operator");
            Assert.Equal(admin.Id, op.GetProperty("id").GetGuid());
            Assert.Equal("Max", op.GetProperty("name").GetString());
            Assert.Equal("Admin", op.GetProperty("role").GetString());
            Assert.Equal(15, doc.RootElement.GetProperty("inactivityMinutes").GetInt32());
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("csrfToken").GetString()));
        }

        using var meResponse = await client.GetAsync("/api/auth/me", Ct);
        Assert.Equal(HttpStatusCode.OK, meResponse.StatusCode);
        using (var doc = await JsonDocument.ParseAsync(await meResponse.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct))
        {
            Assert.Equal(admin.Id, doc.RootElement.GetProperty("operator").GetProperty("id").GetGuid());
            Assert.Equal("Admin", doc.RootElement.GetProperty("operator").GetProperty("role").GetString());
        }
    }

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task UnauthenticatedMe_Returns401Never302()
    {
        await using var factory = PanelAuthTestHost.Create();
        using var client = PanelAuthTestHost.CreateHttpsClient(factory);

        using var response = await client.GetAsync("/api/auth/me", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task InactivityTimeout_ExpiresSession_AndBackgroundHeaderDoesNotRenew()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Luca", "135790", OperatorRole.Operator);

        // Sessione 1: una richiesta di background a +10 min NON rinnova la scadenza (default 15 min).
        using (var bgClient = PanelAuthTestHost.CreateHttpsClient(factory))
        {
            await PanelAuthTestHost.LoginAndGetCsrfAsync(bgClient, op.Id, "135790");

            time.SetUtcNow(TestData.T0.AddMinutes(10));
            using var bgReq = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
            bgReq.Headers.Add(PanelAuthentication.BackgroundHeaderName, "1");
            using var bgResp = await bgClient.SendAsync(bgReq, Ct);
            Assert.Equal(HttpStatusCode.OK, bgResp.StatusCode);

            // A +16 min dal login (solo +6 min dalla richiesta background) deve essere scaduta -> 401 (mai 302).
            time.SetUtcNow(TestData.T0.AddMinutes(16));
            using var expiredResp = await bgClient.GetAsync("/api/auth/me", Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, expiredResp.StatusCode);
            Assert.Null(expiredResp.Headers.Location);
        }

        // Sessione 2: una richiesta interattiva a +10 min rinnova la scadenza -> a +20 min e' ancora valida.
        time.SetUtcNow(TestData.T0.AddHours(1));
        using (var interactiveClient = PanelAuthTestHost.CreateHttpsClient(factory))
        {
            await PanelAuthTestHost.LoginAndGetCsrfAsync(interactiveClient, op.Id, "135790");

            time.SetUtcNow(TestData.T0.AddHours(1).AddMinutes(10));
            using var renewResp = await interactiveClient.GetAsync("/api/auth/me", Ct);
            Assert.Equal(HttpStatusCode.OK, renewResp.StatusCode);

            time.SetUtcNow(TestData.T0.AddHours(1).AddMinutes(20));
            using var stillValidResp = await interactiveClient.GetAsync("/api/auth/me", Ct);
            Assert.Equal(HttpStatusCode.OK, stillValidResp.StatusCode);

            // A +36 min (16 min dopo l'ultima richiesta interattiva) scade.
            time.SetUtcNow(TestData.T0.AddHours(1).AddMinutes(36));
            using var finalExpiredResp = await interactiveClient.GetAsync("/api/auth/me", Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, finalExpiredResp.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-09")]
    public async Task InactivitySettingChange_TakesEffectImmediatelyWithoutRestart()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Sara", "246810", OperatorRole.Operator);

        using var client = PanelAuthTestHost.CreateHttpsClient(factory);
        await PanelAuthTestHost.LoginAndGetCsrfAsync(client, op.Id, "246810");

        // Riduciamo Panel.InactivityMinutes da 15 a 5 nel database.
        await PanelAuthTestHost.WithDbAsync(factory, async db =>
        {
            var setting = await db.Settings.SingleAsync(s => s.Key == SettingKeys.PanelInactivityMinutes, Ct);
            setting.Value = "5";
            await db.SaveChangesAsync(Ct);
        });

        time.SetUtcNow(TestData.T0.AddMinutes(6));
        using var response = await client.GetAsync("/api/auth/me", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    [Trait("Req", "PN-14")]
    [Trait("Req", "NF-06")]
    [Trait("Req", "SC-14")]
    public async Task LoginFailSuccessLogout_WritesAuditWithActorIdAndNeverLeaksPinOrHash()
    {
        const string secretPin = "739184";
        const string wrongPin = "998877";
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", secretPin, OperatorRole.Admin);

        var pinHash = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Operators.AsNoTracking().Where(o => o.Id == op.Id).Select(o => o.PinHash).SingleAsync(Ct));

        using var client = PanelAuthTestHost.CreateHttpsClient(factory);

        using (var failResp = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = wrongPin }, Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, failResp.StatusCode);
        }

        var csrf = await PanelAuthTestHost.LoginAndGetCsrfAsync(client, op.Id, secretPin);

        using (var logoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout"))
        {
            logoutReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var logoutResp = await client.SendAsync(logoutReq, Ct);
            Assert.Equal(HttpStatusCode.NoContent, logoutResp.StatusCode);
        }

        using (var afterLogout = await client.GetAsync("/api/auth/me", Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);
        }

        var audit = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.Contains(audit, a => a.Action == AuditActions.OperatorLoginFailed && a.ActorType == ActorType.Operator && a.ActorId == op.Id);
        Assert.Contains(audit, a => a.Action == AuditActions.OperatorLoginSucceeded && a.ActorType == ActorType.Operator && a.ActorId == op.Id);
        Assert.Contains(audit, a => a.Action == AuditActions.OperatorLogout && a.ActorType == ActorType.Operator && a.ActorId == op.Id);

        // Nessuna occorrenza del PIN in chiaro o dell'hash nei log ne' in AuditEntries.
        var logDump = string.Join('\n', factory.Logs.GetSnapshot().Select(r => $"{r.Message} {r.StructuredState}"));
        var auditDump = string.Join('\n', audit.Select(a => a.DetailsJson ?? string.Empty));
        foreach (var dump in new[] { logDump, auditDump })
        {
            Assert.DoesNotContain(secretPin, dump, StringComparison.Ordinal);
            Assert.DoesNotContain(wrongPin, dump, StringComparison.Ordinal);
            Assert.DoesNotContain(pinHash, dump, StringComparison.Ordinal);
        }
    }
}
