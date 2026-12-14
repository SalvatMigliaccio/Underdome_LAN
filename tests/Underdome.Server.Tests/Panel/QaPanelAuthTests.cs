using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Agents;
using Underdome.Server.Admin;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Security;
using Underdome.Server.Tests.Agents;
using Underdome.Server.Tests.Persistence;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: SV-02, PN-14, SC-14, SC-13, NF-06, NF-09, D-30, D-31 - verifica QA indipendente del piano 016.
public sealed class QaPanelAuthTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---------------------------------------------------------------- Criterio 1

    [Fact]
    [Trait("Req", "SV-02")]
    [Trait("Req", "PN-14")]
    public async Task OperatorTable_StoresRoleAsText_AndTrimmedDuplicateNamesReturn409()
    {
        await using var factory = PanelAuthTestHost.Create();
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);

        // Verifica che Role in SQLite sia salvato come testo ("Admin"), non come intero.
        var dbPath = Path.Combine(factory.DataDirectory, "db", "underdome.db");
        var storedRoles = await SqliteTestHelpers.ScalarListAsync(dbPath, "SELECT Role FROM Operators");
        Assert.Equal(["Admin"], storedRoles);

        using var client = PanelAuthTestHost.CreateHttpsClient(factory);
        var csrf = await PanelAuthTestHost.LoginAndGetCsrfAsync(client, admin.Id, "123456");

        // Creazione con spazi e maiuscole/minuscole in conflitto con "Max" -> 409.
        using (var dupReq = new HttpRequestMessage(HttpMethod.Post, "/api/operators")
        {
            Content = JsonContent.Create(new { name = "  mAx  ", pin = "654321", role = "Operator" }),
        })
        {
            dupReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var dupResp = await client.SendAsync(dupReq, Ct);
            Assert.Equal(HttpStatusCode.Conflict, dupResp.StatusCode);
        }

        // Creazione di un secondo operatore con spazi -> nome salvato trimmato.
        Guid lucaId;
        using (var createReq = new HttpRequestMessage(HttpMethod.Post, "/api/operators")
        {
            Content = JsonContent.Create(new { name = "  Luca  ", pin = "654321", role = "Operator" }),
        })
        {
            createReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var createResp = await client.SendAsync(createReq, Ct);
            Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await createResp.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
            Assert.Equal("Luca", doc.RootElement.GetProperty("name").GetString());
            lucaId = doc.RootElement.GetProperty("id").GetGuid();
        }

        // Rinomina in conflitto case-insensitive -> 409.
        using (var renameReq = new HttpRequestMessage(HttpMethod.Put, $"/api/operators/{lucaId:D}")
        {
            Content = JsonContent.Create(new { name = "MAX" }),
        })
        {
            renameReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var renameResp = await client.SendAsync(renameReq, Ct);
            Assert.Equal(HttpStatusCode.Conflict, renameResp.StatusCode);
        }
    }

    // ---------------------------------------------------------------- Criterio 2

    [Theory]
    [InlineData("12345!")]
    [InlineData("-12345")]
    [InlineData("+12345")]
    [InlineData("123456\n")]
    [InlineData("123456\t")]
    [InlineData(" 123456")]
    [InlineData("123456 ")]
    [Trait("Req", "SC-14")]
    public void PinHasher_RejectsSymbolsAndWhitespace(string invalidPin)
    {
        using var dir = new TempDirectory("qa-pin-sym");
        using var pepper = new PinPepperProvider(
            dir.Combine("keys"),
            new DpapiSecretProtector(),
            new FakeLogger<PinPepperProvider>(),
            new PanelKeysAclPolicy(RestrictAcl: false, EnforceAcl: false));
        var hasher = new PinHasher(pepper, Options.Create(new PanelAuthOptions
        {
            KeysDirectory = "keys",
            MinPinLength = 6,
            MaxPinLength = 8,
            Pbkdf2Iterations = PanelAuthOptions.MinimumPbkdf2Iterations,
        }));

        Assert.False(hasher.IsValidPinFormat(invalidPin));
        Assert.Throws<ArgumentException>(() => hasher.HashPin(invalidPin));
    }

    [Theory]
    [InlineData("")]
    [InlineData("v2$100000$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("v1$0$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("v1$-5$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("v1$100000$AAAA$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")] // sale != 16 byte
    [InlineData("v1$100000$AAAAAAAAAAAAAAAAAAAAAA==$AAAA")] // hash != 32 byte
    [InlineData("v1$100000$***notbase64***$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [Trait("Req", "SC-14")]
    public void PinHasher_VerifyPin_ReturnsFalseOnMalformedStoredHash(string malformedHash)
    {
        using var dir = new TempDirectory("qa-pin-malformed");
        using var pepper = new PinPepperProvider(
            dir.Combine("keys"),
            new DpapiSecretProtector(),
            new FakeLogger<PinPepperProvider>(),
            new PanelKeysAclPolicy(RestrictAcl: false, EnforceAcl: false));
        var hasher = new PinHasher(pepper, Options.Create(new PanelAuthOptions
        {
            KeysDirectory = "keys",
            MinPinLength = 6,
            MaxPinLength = 8,
            Pbkdf2Iterations = PanelAuthOptions.MinimumPbkdf2Iterations,
        }));

        Assert.False(hasher.VerifyPin("123456", malformedHash));
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "D-30")]
    public async Task PinPepperProvider_WrongLengthProtectedPepper_ThrowsPepperUnusableWithoutOverwriting()
    {
        using var dir = new TempDirectory("qa-pepper-short");
        var keysDir = dir.Combine("keys");
        Directory.CreateDirectory(keysDir);
        var pepperFile = Path.Combine(keysDir, PinPepperProvider.PepperFileName);
        var protector = new DpapiSecretProtector();

        // Scrive un segreto DPAPI valido ma di 16 byte anziche' 32.
        SecretFile.WriteProtected(pepperFile, RandomNumberGenerator.GetBytes(16), PinPepperProvider.PepperPurpose, protector);
        var originalBytes = await File.ReadAllBytesAsync(pepperFile, Ct);

        using var provider = new PinPepperProvider(
            keysDir,
            protector,
            new FakeLogger<PinPepperProvider>(),
            new PanelKeysAclPolicy(RestrictAcl: false, EnforceAcl: false));

        var ex = Assert.Throws<PanelKeysException>(() => provider.EnsureLoaded());
        Assert.Equal(PanelKeysProblem.PepperUnusable, ex.Problem);
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(pepperFile, Ct));
    }

    // ---------------------------------------------------------------- Criterio 3

    [Theory]
    [InlineData("Development", PanelAuthentication.DevelopmentCsrfCookieName)]
    [InlineData("Production", PanelAuthentication.ProductionCsrfCookieName)]
    [Trait("Req", "SC-14")]
    [Trait("Req", "SC-13")]
    public async Task CsrfEndpoint_SetsHardenedCsrfCookieNameByEnvironment(string environment, string expectedCookieName)
    {
        await using var factory = PanelAuthTestHost.Create(environment: environment);
        using var client = PanelAuthTestHost.CreateHttpsClient(factory);

        using var response = await client.GetAsync("/api/auth/csrf", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);

        var setCookies = response.Headers.GetValues("Set-Cookie").ToList();
        var csrfCookie = Assert.Single(setCookies, c => c.StartsWith(expectedCookieName + "=", StringComparison.Ordinal));
        Assert.Contains("httponly", csrfCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", csrfCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", csrfCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", csrfCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "PN-14")]
    public async Task Login_UnknownOrDisabledOperator_ReturnsUniform401Message()
    {
        await using var factory = PanelAuthTestHost.Create();
        var disabled = await PanelAuthTestHost.SeedOperatorAsync(factory, "Disabilitato", "123456", OperatorRole.Operator);
        await PanelAuthTestHost.WithDbAsync(factory, async db =>
        {
            var entity = await db.Operators.SingleAsync(o => o.Id == disabled.Id, Ct);
            entity.IsEnabled = false;
            await db.SaveChangesAsync(Ct);
        });

        using var client = PanelAuthTestHost.CreateHttpsClient(factory);

        using var unknownResp = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { operatorId = Guid.CreateVersion7(), pin = "123456" },
            Ct);
        using var disabledResp = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { operatorId = disabled.Id, pin = "123456" },
            Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, unknownResp.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, disabledResp.StatusCode);

        var unknownBody = await unknownResp.Content.ReadAsStringAsync(Ct);
        var disabledBody = await disabledResp.Content.ReadAsStringAsync(Ct);
        Assert.Equal(unknownBody, disabledBody);
        Assert.Contains("Credenziali non valide.", unknownBody, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task Login_MalformedOrIncompleteBody_Returns400()
    {
        await using var factory = PanelAuthTestHost.Create();
        using var client = PanelAuthTestHost.CreateHttpsClient(factory);

        using (var badJson = new StringContent("{not-json", Encoding.UTF8, "application/json"))
        using (var resp = await client.PostAsync("/api/auth/login", badJson, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        }

        using (var emptyGuid = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = Guid.Empty, pin = "123456" }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, emptyGuid.StatusCode);
        }

        using (var emptyPin = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = Guid.CreateVersion7(), pin = "" }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, emptyPin.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "SC-13")]
    public async Task PanelEndpoints_RejectAgentBearerToken_Returns401()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 1);

        using var client = PanelAuthTestHost.CreateHttpsClient(factory);
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", enrolled.Token);

        using var resp = await client.SendAsync(req, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        Assert.Null(resp.Headers.Location);
    }

    // ---------------------------------------------------------------- Criterio 4

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-09")]
    public async Task InactivityTimeout_ExactBoundary_BackgroundZeroRenews_AndIncreaseAppliesImmediately()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Paolo", "123456", OperatorRole.Operator);

        // 1. A 14m59s con X-Underdome-Background: 0 (non "1") -> valido e rinnova.
        using (var client = PanelAuthTestHost.CreateHttpsClient(factory))
        {
            await PanelAuthTestHost.LoginAndGetCsrfAsync(client, op.Id, "123456");

            time.SetUtcNow(TestData.T0.AddMinutes(14).AddSeconds(59));
            using var req = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
            req.Headers.Add(PanelAuthentication.BackgroundHeaderName, "0");
            using var resp = await client.SendAsync(req, Ct);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

            // Esattamente 15m00s dopo il rinnovo -> scaduto (401, mai 302).
            time.SetUtcNow(TestData.T0.AddMinutes(29).AddSeconds(59));
            using var expired = await client.GetAsync("/api/auth/me", Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
            Assert.Null(expired.Headers.Location);
        }

        // 2. Aumento di Panel.InactivityMinutes da 15 a 30 ha effetto immediato senza riavvio.
        time.SetUtcNow(TestData.T0.AddHours(2));
        using (var client2 = PanelAuthTestHost.CreateHttpsClient(factory))
        {
            await PanelAuthTestHost.LoginAndGetCsrfAsync(client2, op.Id, "123456");

            await PanelAuthTestHost.WithDbAsync(factory, async db =>
            {
                var setting = await db.Settings.SingleAsync(s => s.Key == SettingKeys.PanelInactivityMinutes, Ct);
                setting.Value = "30";
                await db.SaveChangesAsync(Ct);
            });

            // Una richiesta interattiva entro la vecchia finestra (a +10 min) rinnova il cookie con la nuova durata di 30 min.
            time.SetUtcNow(TestData.T0.AddHours(2).AddMinutes(10));
            using (var renew = await client2.GetAsync("/api/auth/me", Ct))
            {
                Assert.Equal(HttpStatusCode.OK, renew.StatusCode);
                using var doc = await JsonDocument.ParseAsync(await renew.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
                Assert.Equal(30, doc.RootElement.GetProperty("inactivityMinutes").GetInt32());
            }

            // A +35 min dal login (+25 min dal rinnovo: oltre i vecchi 15 min, entro i nuovi 30 min) e' ancora valido.
            time.SetUtcNow(TestData.T0.AddHours(2).AddMinutes(35));
            using var stillValid = await client2.GetAsync("/api/auth/me", Ct);
            Assert.Equal(HttpStatusCode.OK, stillValid.StatusCode);
        }
    }

    // ---------------------------------------------------------------- Criterio 5

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task Lockout_ReachesFourthStep60Minutes_AndCapsAt60Minutes()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time, extraSettings: new Dictionary<string, string?>
        {
            ["Panel:Auth:LoginRateLimit:PermitLimit"] = "100",
            ["Panel:Auth:LoginRateLimit:GlobalPermitLimit"] = "200",
        });
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "LockStep", "123456", OperatorRole.Operator);
        using var client = PanelAuthTestHost.CreateHttpsClient(factory);

        // 5 errori -> blocco passo 0 (1 min)
        for (var i = 0; i < 5; i++)
        {
            using var r = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "000000" }, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        }

        // Passo 1 (5 min)
        time.SetUtcNow(TestData.T0.AddMinutes(1).AddSeconds(1));
        using (var r = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "000000" }, Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        }

        // Passo 2 (15 min)
        time.SetUtcNow(TestData.T0.AddMinutes(6).AddSeconds(2));
        using (var r = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "000000" }, Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        }

        // Passo 3 (60 min = 3600 s)
        time.SetUtcNow(TestData.T0.AddMinutes(21).AddSeconds(3));
        using (var r = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "000000" }, Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        }

        using (var locked60 = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "123456" }, Ct))
        {
            Assert.Equal(HttpStatusCode.Locked, locked60.StatusCode);
            var retry60 = int.Parse(locked60.Headers.GetValues("Retry-After").Single(), CultureInfo.InvariantCulture);
            Assert.InRange(retry60, 3595, 3600);
        }

        // Ulteriore errore dopo i 60 min -> resta bloccato a 60 min (cap all'ultimo passo).
        time.SetUtcNow(TestData.T0.AddMinutes(81).AddSeconds(4));
        using (var r = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "000000" }, Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        }

        using (var lockedCap = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = op.Id, pin = "123456" }, Ct))
        {
            Assert.Equal(HttpStatusCode.Locked, lockedCap.StatusCode);
            var retryCap = int.Parse(lockedCap.Headers.GetValues("Retry-After").Single(), CultureInfo.InvariantCulture);
            Assert.InRange(retryCap, 3595, 3600);
        }
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "SC-13")]
    public async Task LoginRateLimit_EnforcesGlobalMultiIpBudget_WithoutAffectingAgentEnroll()
    {
        await using var factory = PanelAuthTestHost.Create(extraSettings: new Dictionary<string, string?>
        {
            ["Panel:Auth:LoginRateLimit:PermitLimit"] = "2",
            ["Panel:Auth:LoginRateLimit:GlobalPermitLimit"] = "4",
            ["Panel:Auth:LoginRateLimit:WindowSeconds"] = "60",
        });
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "RateGlobal", "123456", OperatorRole.Operator);

        // IP 1 consuma il proprio limite (2) e poi viene rifiutato (429) senza bruciare il budget globale.
        Assert.Equal(StatusCodes.Status401Unauthorized, (await PostLoginFromIpAsync(factory, op.Id, "000000", "192.168.1.10")).Status);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await PostLoginFromIpAsync(factory, op.Id, "000000", "192.168.1.10")).Status);

        var ip1Blocked = await PostLoginFromIpAsync(factory, op.Id, "000000", "192.168.1.10");
        Assert.Equal(StatusCodes.Status429TooManyRequests, ip1Blocked.Status);
        Assert.Equal("no-store", ip1Blocked.CacheControl);
        Assert.False(string.IsNullOrWhiteSpace(ip1Blocked.RetryAfter));

        // IP 2 consuma i 2 permessi globali rimasti (totale 4).
        Assert.Equal(StatusCodes.Status401Unauthorized, (await PostLoginFromIpAsync(factory, op.Id, "000000", "192.168.1.11")).Status);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await PostLoginFromIpAsync(factory, op.Id, "000000", "192.168.1.11")).Status);

        // IP 3 (nuovo IP!) supera il limite globale -> 429.
        var globalBlocked = await PostLoginFromIpAsync(factory, op.Id, "000000", "192.168.1.12");
        Assert.Equal(StatusCodes.Status429TooManyRequests, globalBlocked.Status);

        // Anche con /api/auth/login saturo, POST /agent/enroll resta completamente indipendente (401, non 429).
        var enrollResp = await FakeAgent.PostEnrollAsync(
            factory,
            new EnrollRequest("ZZZZ-ZZZZ", "AA-BB-CC-DD-EE-01", "1.0"),
            "192.168.1.10");
        Assert.Equal(StatusCodes.Status401Unauthorized, enrollResp.Status);
    }

    // ---------------------------------------------------------------- Criterio 6

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task Csrf_PutOperatorsRequiresValidToken_AndLoginOriginRulesDifferDevVsProd()
    {
        // 1. PUT /api/operators/{id} senza token CSRF o con token errato -> 403.
        await using (var devFactory = PanelAuthTestHost.Create(environment: Environments.Development))
        {
            var admin = await PanelAuthTestHost.SeedOperatorAsync(devFactory, "Max", "123456", OperatorRole.Admin);
            using var client = PanelAuthTestHost.CreateHttpsClient(devFactory);

            // In Development il proxy Vite su http://localhost:5174 e' consentito sul login (Q39).
            using (var viteLogin = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
            {
                Content = JsonContent.Create(new { operatorId = admin.Id, pin = "123456" }),
            })
            {
                viteLogin.Headers.Add("Origin", "http://localhost:5174");
                using var loginResp = await client.SendAsync(viteLogin, Ct);
                Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
            }

            using (var putNoCsrf = new HttpRequestMessage(HttpMethod.Put, $"/api/operators/{admin.Id:D}")
            {
                Content = JsonContent.Create(new { name = "Max2" }),
            })
            {
                using var resp = await client.SendAsync(putNoCsrf, Ct);
                Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
            }

            using (var putBadCsrf = new HttpRequestMessage(HttpMethod.Put, $"/api/operators/{admin.Id:D}")
            {
                Content = JsonContent.Create(new { name = "Max2" }),
            })
            {
                putBadCsrf.Headers.Add(PanelAuthentication.CsrfHeaderName, "invalido");
                using var resp = await client.SendAsync(putBadCsrf, Ct);
                Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
            }
        }

        // 2. In Production Origin http://localhost:5174 e Referer cross-site sul login sono rifiutati (403).
        await using (var prodFactory = PanelAuthTestHost.Create(environment: Environments.Production))
        {
            var admin = await PanelAuthTestHost.SeedOperatorAsync(prodFactory, "Max", "123456", OperatorRole.Admin);
            using var client = PanelAuthTestHost.CreateHttpsClient(prodFactory);

            using (var viteOriginProd = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
            {
                Content = JsonContent.Create(new { operatorId = admin.Id, pin = "123456" }),
            })
            {
                viteOriginProd.Headers.Add("Origin", "http://localhost:5174");
                using var resp = await client.SendAsync(viteOriginProd, Ct);
                Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
            }

            using (var evilReferer = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
            {
                Content = JsonContent.Create(new { operatorId = admin.Id, pin = "123456" }),
            })
            {
                evilReferer.Headers.Add("Referer", "https://evil.example/phish");
                using var resp = await client.SendAsync(evilReferer, Ct);
                Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
            }
        }
    }

    // ---------------------------------------------------------------- Criterio 7

    [Fact]
    [Trait("Req", "PN-14")]
    [Trait("Req", "SC-14")]
    public async Task RoleChange_ImmediatelyInvalidatesExistingCookieViaSecurityStamp()
    {
        await using var factory = PanelAuthTestHost.Create();
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "111111", OperatorRole.Admin);
        var staff = await PanelAuthTestHost.SeedOperatorAsync(factory, "Sara", "222222", OperatorRole.Operator);

        using var adminClient = PanelAuthTestHost.CreateHttpsClient(factory);
        var adminCsrf = await PanelAuthTestHost.LoginAndGetCsrfAsync(adminClient, admin.Id, "111111");

        using var staffClient = PanelAuthTestHost.CreateHttpsClient(factory);
        await PanelAuthTestHost.LoginAndGetCsrfAsync(staffClient, staff.Id, "222222");
        using (var ok = await staffClient.GetAsync("/api/auth/me", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        // Promozione Operator -> Admin ruota SecurityStamp: il vecchio cookie deve essere subito invalidato (401).
        using (var promoteReq = new HttpRequestMessage(HttpMethod.Put, $"/api/operators/{staff.Id:D}")
        {
            Content = JsonContent.Create(new { role = "Admin" }),
        })
        {
            promoteReq.Headers.Add(PanelAuthentication.CsrfHeaderName, adminCsrf);
            using var promoteResp = await adminClient.SendAsync(promoteReq, Ct);
            Assert.Equal(HttpStatusCode.OK, promoteResp.StatusCode);
        }

        using (var invalidated = await staffClient.GetAsync("/api/auth/me", Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, invalidated.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "PN-14")]
    public async Task LastActiveAdmin_CannotBeDisabledOrDemoted_EvenWhenAnotherDisabledAdminExists()
    {
        await using var factory = PanelAuthTestHost.Create();
        var activeAdmin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "111111", OperatorRole.Admin);
        var disabledAdmin = await PanelAuthTestHost.SeedOperatorAsync(factory, "ExAdmin", "222222", OperatorRole.Admin);

        await PanelAuthTestHost.WithDbAsync(factory, async db =>
        {
            var entity = await db.Operators.SingleAsync(o => o.Id == disabledAdmin.Id, Ct);
            entity.IsEnabled = false;
            await db.SaveChangesAsync(Ct);
        });

        using var client = PanelAuthTestHost.CreateHttpsClient(factory);
        var csrf = await PanelAuthTestHost.LoginAndGetCsrfAsync(client, activeAdmin.Id, "111111");

        using (var disableReq = new HttpRequestMessage(HttpMethod.Put, $"/api/operators/{activeAdmin.Id:D}")
        {
            Content = JsonContent.Create(new { isEnabled = false }),
        })
        {
            disableReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var resp = await client.SendAsync(disableReq, Ct);
            Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
        }

        using (var demoteReq = new HttpRequestMessage(HttpMethod.Put, $"/api/operators/{activeAdmin.Id:D}")
        {
            Content = JsonContent.Create(new { role = "Operator" }),
        })
        {
            demoteReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var resp = await client.SendAsync(demoteReq, Ct);
            Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("SuperAdmin")]
    [Trait("Req", "PN-14")]
    public async Task CreateAndUpdateOperator_RejectsNumericOrUnknownRole_Returns400(string badRole)
    {
        await using var factory = PanelAuthTestHost.Create();
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "111111", OperatorRole.Admin);

        using var client = PanelAuthTestHost.CreateHttpsClient(factory);
        var csrf = await PanelAuthTestHost.LoginAndGetCsrfAsync(client, admin.Id, "111111");

        using (var createReq = new HttpRequestMessage(HttpMethod.Post, "/api/operators")
        {
            Content = JsonContent.Create(new { name = "Test", pin = "654321", role = badRole }),
        })
        {
            createReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var resp = await client.SendAsync(createReq, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        }

        using (var updateReq = new HttpRequestMessage(HttpMethod.Put, $"/api/operators/{admin.Id:D}")
        {
            Content = JsonContent.Create(new { role = badRole }),
        })
        {
            updateReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var resp = await client.SendAsync(updateReq, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        }
    }

    // ---------------------------------------------------------------- Criterio 8

    [Fact]
    [Trait("Req", "PN-14")]
    [Trait("Req", "SC-13")]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-06")]
    public async Task ClaimsLogsAndAudit_NeverContainPinSaltHashOrPepper()
    {
        const string pin = "829461";
        await using var factory = PanelAuthTestHost.Create();
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", pin, OperatorRole.Admin);

        var entity = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Operators.AsNoTracking().SingleAsync(o => o.Id == op.Id, Ct));
        var hashParts = entity.PinHash.Split('$');
        Assert.Equal(4, hashParts.Length);
        var saltB64 = hashParts[2];
        var hashB64 = hashParts[3];

        // Verifica che i claim non contengano mai PIN, hash, sale o pepper.
        var principal = PanelAuthentication.CreatePrincipal(entity, Guid.CreateVersion7(TestData.T0));
        var claimsDump = string.Join('\n', principal.Claims.Select(c => $"{c.Type}={c.Value}"));
        Assert.DoesNotContain(pin, claimsDump, StringComparison.Ordinal);
        Assert.DoesNotContain(entity.PinHash, claimsDump, StringComparison.Ordinal);
        Assert.DoesNotContain(saltB64, claimsDump, StringComparison.Ordinal);
        Assert.DoesNotContain(hashB64, claimsDump, StringComparison.Ordinal);

        // Login + chiamata /api/auth/me + lettura pepper per verifica assenza nei log e nell'audit.
        using var client = PanelAuthTestHost.CreateHttpsClient(factory);
        await PanelAuthTestHost.LoginAndGetCsrfAsync(client, op.Id, pin);
        using var me = await client.GetAsync("/api/auth/me", Ct);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);

        var pepperFile = Path.Combine(factory.DataDirectory, "keys", PinPepperProvider.PepperFileName);
        var rawPepper = SecretFile.ReadProtected(pepperFile, PinPepperProvider.PepperPurpose, new DpapiSecretProtector());
        var pepperB64 = Convert.ToBase64String(rawPepper);
        var pepperHex = Convert.ToHexString(rawPepper);
        CryptographicOperations.ZeroMemory(rawPepper);

        var audit = await PanelAuthTestHost.GetAllAuditAsync(factory);
        var logDump = string.Join('\n', factory.Logs.GetSnapshot().Select(r => $"{r.Message} {r.StructuredState}"));
        var auditDump = string.Join('\n', audit.Select(a => a.DetailsJson ?? string.Empty));

        foreach (var dump in new[] { logDump, auditDump })
        {
            Assert.DoesNotContain(pin, dump, StringComparison.Ordinal);
            Assert.DoesNotContain(entity.PinHash, dump, StringComparison.Ordinal);
            Assert.DoesNotContain(saltB64, dump, StringComparison.Ordinal);
            Assert.DoesNotContain(hashB64, dump, StringComparison.Ordinal);
            Assert.DoesNotContain(pepperB64, dump, StringComparison.Ordinal);
            Assert.DoesNotContain(pepperHex, dump, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---------------------------------------------------------------- Criterio 9

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "PN-14")]
    [Trait("Req", "SC-14")]
    public async Task AdminCli_EdgeCases_PinEquals_NotFound_InvalidPin_Duplicate_Interactive_AndElevation()
    {
        // 1. --pin=123456 (forma con '=') rifiutato con codice 64 senza leak del PIN.
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        {
            var cli = new AdminCli(
                () => throw new InvalidOperationException("Non deve costruire l'host."),
                new FakeElevation(true),
                output,
                error);
            var exit = await cli.RunAsync(["reset-pin", "--name", "Max", "--pin=123456"], Ct);
            Assert.Equal(AdminCli.ExitUsage, exit);
            Assert.DoesNotContain("123456", error.ToString(), StringComparison.Ordinal);
        }

        // 2. reset-pin e operators in Production senza elevazione -> codice 5.
        foreach (var args in new[] { new[] { "reset-pin", "--name", "Max", "--pin-stdin" }, new[] { "operators" } })
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var cli = new AdminCli(
                () => throw new InvalidOperationException("Non deve costruire l'host."),
                new FakeElevation(false),
                output,
                error,
                environmentName: Environments.Production);
            Assert.Equal(AdminCli.ExitNotElevated, await cli.RunAsync(args, Ct));
        }

        await using var factory = PanelAuthTestHost.Create(environment: Environments.Production);
        _ = factory.Server;
        var logs = new FakeLogCollector();

        // 3. create-operator con PIN invalido su stdin -> codice 1 e nessun leak del PIN.
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        using (var input = new StringReader("1234\n"))
        {
            var cli = CreateCli(factory.DataDirectory, logs, elevated: true, output, error, input, Environments.Production);
            var exit = await cli.RunAsync(["create-operator", "--name", "Max", "--role", "Admin", "--pin-stdin"], Ct);
            Assert.Equal(AdminCli.ExitOperationFailed, exit);
            Assert.DoesNotContain("1234", error.ToString(), StringComparison.Ordinal);
        }

        // 4. Modalita' interattiva con conferma PIN non coincidente -> codice 1.
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        {
            var prompts = new Queue<string>(["123456", "654321"]);
            var cli = CreateCli(
                factory.DataDirectory,
                logs,
                elevated: false,
                output,
                error,
                TextReader.Null,
                Environments.Development,
                _ => prompts.Dequeue());
            var exit = await cli.RunAsync(["create-operator", "--name", "Max", "--role", "Admin"], Ct);
            Assert.Equal(AdminCli.ExitOperationFailed, exit);
        }

        // 5. Modalita' interattiva con conferma PIN coincidente (Development senza UAC) -> codice 0.
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        {
            var prompts = new Queue<string>(["123456", "123456"]);
            var cli = CreateCli(
                factory.DataDirectory,
                logs,
                elevated: false,
                output,
                error,
                TextReader.Null,
                Environments.Development,
                _ => prompts.Dequeue());
            var exit = await cli.RunAsync(["create-operator", "--name", "Max", "--role", "Admin"], Ct);
            Assert.Equal(AdminCli.ExitSuccess, exit);
        }

        // 6. Duplicato case-insensitive -> codice 1.
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        using (var input = new StringReader("654321\n"))
        {
            var cli = CreateCli(factory.DataDirectory, logs, elevated: true, output, error, input, Environments.Production);
            var exit = await cli.RunAsync(["create-operator", "--name", "max", "--role", "Operator", "--pin-stdin"], Ct);
            Assert.Equal(AdminCli.ExitOperationFailed, exit);
        }

        // 7. reset-pin su operatore inesistente -> codice 4.
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        using (var input = new StringReader("654321\n"))
        {
            var cli = CreateCli(factory.DataDirectory, logs, elevated: true, output, error, input, Environments.Production);
            var exit = await cli.RunAsync(["reset-pin", "--name", "Inesistente", "--pin-stdin"], Ct);
            Assert.Equal(AdminCli.ExitNotFound, exit);
        }

        // 8. reset-pin in Development senza UAC su operatore esistente -> codice 0.
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        using (var input = new StringReader("654321\n"))
        {
            var cli = CreateCli(factory.DataDirectory, logs, elevated: false, output, error, input, Environments.Development);
            var exit = await cli.RunAsync(["reset-pin", "--name", "Max", "--pin-stdin"], Ct);
            Assert.Equal(AdminCli.ExitSuccess, exit);
        }
    }

    // ---------------------------------------------------------------- Helper

    private static async Task<(int Status, string? CacheControl, string? RetryAfter)> PostLoginFromIpAsync(
        UnderdomeServerFactory factory,
        Guid operatorId,
        string pin,
        string remoteIp)
    {
        var payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { operatorId, pin }, JsonDefaults.Options));
        var ctx = await factory.Server.SendAsync(c =>
        {
            c.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
            c.Request.Scheme = "https";
            c.Request.Host = new HostString("localhost");
            c.Request.Method = HttpMethods.Post;
            c.Request.Path = "/api/auth/login";
            c.Request.ContentType = "application/json";
            c.Request.Body = new MemoryStream(payload);
            c.Request.ContentLength = payload.Length;
        }, Ct);

        return (
            ctx.Response.StatusCode,
            ctx.Response.Headers.CacheControl.ToString(),
            ctx.Response.Headers.RetryAfter.ToString());
    }

    private static AdminCli CreateCli(
        string dataDirectory,
        FakeLogCollector logs,
        bool elevated,
        TextWriter output,
        TextWriter error,
        TextReader input,
        string environmentName,
        Func<string, string?>? readSecret = null)
        => new(
            () => AdminHost.Build(builder =>
            {
                builder.Environment.EnvironmentName = environmentName;
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:DataDirectory"] = dataDirectory,
                    ["Storage:RestrictAcl"] = string.Equals(environmentName, Environments.Development, StringComparison.OrdinalIgnoreCase) ? "false" : "true",
                    ["Panel:Auth:Pbkdf2Iterations"] = PanelAuthTestHost.FastTestIterations.ToString(CultureInfo.InvariantCulture),
                });
                builder.Logging.ClearProviders();
                builder.Logging.AddProvider(new FakeLoggerProvider(logs));
            }),
            new FakeElevation(elevated),
            output,
            error,
            input,
            readSecret,
            environmentName);

    private sealed class FakeElevation(bool elevated) : IElevationCheck
    {
        public bool IsElevated() => elevated;
    }
}
