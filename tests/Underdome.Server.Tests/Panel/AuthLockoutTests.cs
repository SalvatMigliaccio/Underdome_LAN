using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: SC-14, NF-06 - lockout progressivo (5 errori -> 1/5/15/60 min), sblocco Admin e rate limit login (criterio 5).
// Piano 031 (Q57 = B): tutti i tentativi qui arrivano dalla stessa sorgente, quindi il blocco 1/5/15/60 e' quello
// della coppia operatore + IP; il blocco globale dell'operatore scatta solo a OperatorMaxFailedAttempts (20).
public sealed class AuthLockoutTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-06")]
    public async Task FiveFailedPins_LockOutProgressively_AndSuccessResetsCounter()
    {
        var time = new ManualTimeProvider(TestData.T0);
        // Alziamo il rate limit per isolare la logica di lockout progressivo su molti tentativi.
        await using var factory = PanelAuthTestHost.Create(time, extraSettings: new Dictionary<string, string?>
        {
            ["Panel:Auth:LoginRateLimit:PermitLimit"] = "100",
            ["Panel:Auth:LoginRateLimit:GlobalPermitLimit"] = "200",
        });
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Marco", "123456", OperatorRole.Operator);
        using var client = PanelAuthTestHost.CreateHttpsClient(factory);

        // 5 errori consecutivi -> 401 x5.
        for (var i = 0; i < 5; i++)
        {
            using var resp = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "000000" }, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        }

        // 6° tentativo (anche con PIN corretto!) durante il blocco di 1 min -> 423 Locked + Retry-After.
        using (var locked = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "123456" }, Ct))
        {
            Assert.Equal(HttpStatusCode.Locked, locked.StatusCode);
            Assert.True(locked.Headers.TryGetValues("Retry-After", out var retryValues));
            var retryHeader = int.Parse(retryValues.Single(), System.Globalization.CultureInfo.InvariantCulture);
            Assert.InRange(retryHeader, 55, 60);

            using var doc = await JsonDocument.ParseAsync(await locked.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
            Assert.Equal(retryHeader, doc.RootElement.GetProperty("retryAfterSeconds").GetInt32());
        }

        // Dopo 1 min + 1 s: altro errore -> blocco sale a 5 min (300 s).
        time.SetUtcNow(TestData.T0.AddMinutes(1).AddSeconds(1));
        using (var sixthFail = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "000000" }, Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, sixthFail.StatusCode);
        }

        using (var locked5 = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "123456" }, Ct))
        {
            Assert.Equal(HttpStatusCode.Locked, locked5.StatusCode);
            var retry5 = int.Parse(locked5.Headers.GetValues("Retry-After").Single(), System.Globalization.CultureInfo.InvariantCulture);
            Assert.InRange(retry5, 295, 300);
        }

        // Dopo 5 min + 1 s: altro errore -> blocco sale a 15 min (900 s).
        time.SetUtcNow(TestData.T0.AddMinutes(6).AddSeconds(2));
        using (var seventhFail = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "000000" }, Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, seventhFail.StatusCode);
        }

        using (var locked15 = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "123456" }, Ct))
        {
            Assert.Equal(HttpStatusCode.Locked, locked15.StatusCode);
            var retry15 = int.Parse(locked15.Headers.GetValues("Retry-After").Single(), System.Globalization.CultureInfo.InvariantCulture);
            Assert.InRange(retry15, 895, 900);
        }

        // Dopo 15 min + 1 s: login valido azzera il contatore; un singolo errore successivo non blocca.
        time.SetUtcNow(TestData.T0.AddMinutes(21).AddSeconds(3));
        await PanelAuthTestHost.LoginAndGetCsrfAsync(client, op.Id, "123456");

        using (var afterReset = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "000000" }, Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, afterReset.StatusCode);
        }

        using (var okAgain = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "123456" }, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, okAgain.StatusCode);
        }

        var audit = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.Equal(3, audit.Count(a => a.Action == AuditActions.OperatorSourceLockedOut));
        Assert.Equal(0, audit.Count(a => a.Action == AuditActions.OperatorLockedOut));
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "PN-14")]
    public async Task AdminUnlock_ClearsLockoutImmediately()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time, extraSettings: new Dictionary<string, string?>
        {
            ["Panel:Auth:LoginRateLimit:PermitLimit"] = "50",
            ["Panel:Auth:LoginRateLimit:GlobalPermitLimit"] = "100",
        });
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "111111", OperatorRole.Admin);
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Luca", "222222", OperatorRole.Operator);

        using var opClient = PanelAuthTestHost.CreateHttpsClient(factory);
        for (var i = 0; i < 5; i++)
        {
            using var r = await opClient.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "999999" }, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        }

        using (var locked = await opClient.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "222222" }, Ct))
        {
            Assert.Equal(HttpStatusCode.Locked, locked.StatusCode);
        }

        // L'admin sblocca l'operatore.
        using var adminClient = PanelAuthTestHost.CreateHttpsClient(factory);
        var csrf = await PanelAuthTestHost.LoginAndGetCsrfAsync(adminClient, admin.Id, "111111");
        using (var unlockReq = new HttpRequestMessage(HttpMethod.Put, $"/api/operators/{op.Id:D}")
        {
            Content = JsonContent.Create(new { unlock = true }),
        })
        {
            unlockReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var unlockResp = await adminClient.SendAsync(unlockReq, Ct);
            Assert.Equal(HttpStatusCode.OK, unlockResp.StatusCode);
        }

        // Ora l'operatore accede subito senza attendere.
        using (var ok = await opClient.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "222222" }, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task LoginRateLimit_Returns429On11thRequestInWindow()
    {
        await using var factory = PanelAuthTestHost.Create();
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "RateTest", "123456", OperatorRole.Operator);
        using var client = PanelAuthTestHost.CreateHttpsClient(factory);

        // Default LoginRateLimit.PermitLimit = 10 / 60 s.
        for (var i = 0; i < 10; i++)
        {
            using var resp = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "000000" }, Ct);
            Assert.NotEqual(HttpStatusCode.TooManyRequests, resp.StatusCode);
        }

        using var rateLimited = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "000000" }, Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, rateLimited.StatusCode);
        Assert.Equal("no-store", rateLimited.Headers.CacheControl?.ToString());
    }

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task ParallelFailedLogins_AreSerializedPerOperator_FiveReturn401AndSixthReturns423()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time, extraSettings: new Dictionary<string, string?>
        {
            ["Panel:Auth:LoginRateLimit:PermitLimit"] = "50",
            ["Panel:Auth:LoginRateLimit:GlobalPermitLimit"] = "100",
        });
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "ParallelLock", "123456", OperatorRole.Operator);
        using var client = PanelAuthTestHost.CreateHttpsClient(factory);

        var tasks = Enumerable.Range(0, 6)
            .Select(_ => client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "000000" }, Ct))
            .ToArray();
        var responses = await Task.WhenAll(tasks);
        try
        {
            var statuses = responses.Select(r => r.StatusCode).ToList();
            Assert.Equal(5, statuses.Count(s => s == HttpStatusCode.Unauthorized));
            Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.Locked));
        }
        finally
        {
            foreach (var r in responses)
            {
                r.Dispose();
            }
        }

        var persisted = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Operators.AsNoTracking().SingleAsync(o => o.Id == op.Id, Ct));
        Assert.Equal(5, persisted.FailedAttempts);

        // Piano 031: il blocco a 5 errori e' della sola sorgente (in memoria); quello globale non e' ancora scattato.
        Assert.Null(persisted.LockedUntil);
        var tracker = factory.Services.GetRequiredService<LoginSourceTracker>();
        Assert.Equal(60, tracker.TryGetLock(LoginSourceKey.Create(op.Id, null), TestData.T0));
    }
}
