using System.Globalization;
using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Underdome.Domain.Stations;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Persistence;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: SC-14, PN-14, NF-06, SC-13, SV-02 - sessioni del pannello registrate sul server, revoca al logout,
// richieste non interattive (background e /hubs/panel) che non rinnovano la sessione (piano 029).
public sealed class PanelSessionTests
{
    private const string CatalogMigrationId = "20261212114845_AddCatalogAndMedia";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Dictionary<string, string?> QuietBackgroundSettings() => new()
    {
        ["AccessRequests:SweepIntervalSeconds"] = "3600",
        ["Agents:OfflineAfterSeconds"] = "3600",
        ["Agents:PresenceCheckSeconds"] = "3600",
    };

    // ---------------------------------------------------------------- Criterio 1

    [Fact]
    [Trait("Req", "SV-02")]
    [Trait("Req", "SC-14")]
    public async Task Migration_OnEmptyDatabase_CreatesPanelSessionsWithCascadeOnOperator()
    {
        await using var database = await TestDatabase.CreateAsync(Ct);
        var op = NewOperator("Max");

        await using (var ctx = database.CreateContext())
        {
            ctx.Operators.Add(op);
            ctx.PanelSessions.Add(new PanelSession { Id = Guid.CreateVersion7(TestData.T0), OperatorId = op.Id, CreatedAt = TestData.T0, LastSeenAt = TestData.T0 });
            await ctx.SaveChangesAsync(Ct);
        }

        await using (var ctx = database.CreateContext())
        {
            var saved = await ctx.PanelSessions.AsNoTracking().SingleAsync(Ct);
            Assert.Equal(op.Id, saved.OperatorId);
            Assert.Equal(TestData.T0, saved.LastSeenAt);

            await ctx.Operators.Where(o => o.Id == op.Id).ExecuteDeleteAsync(Ct);
            Assert.Equal(0, await ctx.PanelSessions.CountAsync(Ct));
        }
    }

    [Fact]
    [Trait("Req", "SV-02")]
    [Trait("Req", "SC-14")]
    public async Task Migration_FromM3Schema_AddsPanelSessionsWithoutDataLoss()
    {
        using var dir = new TempDirectory("panel-session-mig");
        var dbFile = dir.Combine("underdome.db");
        var options = new DbContextOptionsBuilder<UnderdomeDbContext>()
            .UseSqlite(DatabaseLocation.BuildConnectionString(dbFile))
            .Options;
        var op = NewOperator("AdminM3");

        try
        {
            await using (var ctx = new UnderdomeDbContext(options))
            {
                await ctx.Database.GetService<IMigrator>().MigrateAsync(CatalogMigrationId, Ct);
                ctx.Operators.Add(op);
                await ctx.SaveChangesAsync(Ct);
            }

            var before = await SqliteTestHelpers.ScalarListAsync(dbFile, "SELECT name FROM sqlite_master WHERE type = 'table'");
            Assert.DoesNotContain("PanelSessions", before);

            await using (var ctx = new UnderdomeDbContext(options))
            {
                await ctx.Database.MigrateAsync(Ct);
                var preserved = await ctx.Operators.AsNoTracking().SingleAsync(o => o.Id == op.Id, Ct);
                Assert.Equal("AdminM3", preserved.Name);
                Assert.Equal(op.PinHash, preserved.PinHash);
                Assert.Equal(0, await ctx.PanelSessions.CountAsync(Ct));
            }

            var applied = await SqliteTestHelpers.ScalarListAsync(dbFile, "SELECT MigrationId FROM __EFMigrationsHistory");
            Assert.Contains(applied, m => m.EndsWith("_AddPanelSessions", StringComparison.Ordinal));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    // ---------------------------------------------------------------- Criterio 2

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "PN-14")]
    public async Task Login_CreatesSessionRowAndClaim_CookieWithoutSessionClaimGets401()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "246810", OperatorRole.Admin);

        var (http, _, cookieHeader) = await FakePanelClient.LoginAsync(factory, op.Id, "246810");
        using var _ = http;

        var rows = await PanelAuthTestHost.WithDbAsync(factory, db => db.PanelSessions.AsNoTracking().ToListAsync(Ct));
        var row = Assert.Single(rows);
        Assert.Equal(op.Id, row.OperatorId);
        Assert.Equal(TestData.T0, row.CreatedAt);
        Assert.Equal(TestData.T0, row.LastSeenAt);

        var ticketFormat = GetTicketFormat(factory);
        var ticket = ticketFormat.Unprotect(ExtractPanelCookieValue(cookieHeader));
        Assert.NotNull(ticket);
        Assert.Equal(row.Id.ToString("D"), ticket.Principal.FindFirst(PanelAuthentication.SessionIdClaim)?.Value);

        // Cookie emesso "prima del piano 029": stesso operatore e timbro, nessun claim di sessione.
        var stamp = await PanelAuthTestHost.WithDbAsync(factory, db => db.Operators.Where(o => o.Id == op.Id).Select(o => o.SecurityStamp).SingleAsync(Ct));
        var idString = op.Id.ToString("D");
        var legacyIdentity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, idString),
                new Claim(PanelAuthentication.OperatorIdClaim, idString),
                new Claim(PanelAuthentication.OperatorNameClaim, "Max"),
                new Claim(PanelAuthentication.OperatorRoleClaim, "Admin"),
                new Claim(PanelAuthentication.SecurityStampClaim, stamp),
            ],
            PanelAuthentication.Scheme,
            PanelAuthentication.OperatorNameClaim,
            PanelAuthentication.OperatorRoleClaim);
        var legacyTicket = new AuthenticationTicket(
            new ClaimsPrincipal(legacyIdentity),
            PanelAuthentication.CreateProperties(TestData.T0, 15),
            PanelAuthentication.Scheme);
        var legacyCookie = $"{PanelAuthentication.DevelopmentCookieName}={ticketFormat.Protect(legacyTicket)}";

        using var raw = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        request.Headers.Add("Cookie", legacyCookie);
        using var response = await raw.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(factory.Logs.GetSnapshot(), r => r.Message.Contains("session-missing", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- Criterio 3

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-06")]
    public async Task Logout_RevokesCopiedCookie_ForApiAndHub_DeletesRowAndAuditsSessionId()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock, extraSettings: QuietBackgroundSettings());
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Luca", "135790", OperatorRole.Operator);

        var (http, csrf, copiedCookie) = await FakePanelClient.LoginAsync(factory, op.Id, "135790");
        using var _ = http;
        var sessionId = await PanelAuthTestHost.WithDbAsync(factory, db => db.PanelSessions.Select(s => s.Id).SingleAsync(Ct));

        await using var panel = await FakePanelClient.ConnectAsync(factory, copiedCookie);
        await PanelAuthTestHost.WaitForPanelConnectionsAsync(factory, c => c.Count == 1 && c[0].SessionId == sessionId);

        using (var logout = await http.SendAsync(FakePanelClient.PostWithCsrf("/api/auth/logout", csrf), Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        }

        Assert.Same(panel.Closed, await Task.WhenAny(panel.Closed, Task.Delay(TimeSpan.FromSeconds(5), Ct)));

        // La copia del cookie salvata prima del logout non vale piu'.
        using var raw = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);
        using (var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me"))
        {
            request.Headers.Add("Cookie", copiedCookie);
            using var response = await raw.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        await using (var replay = FakePanelClient.Create(factory, copiedCookie))
        {
            await Assert.ThrowsAnyAsync<Exception>(() => replay.Connection.StartAsync(Ct));
        }

        Assert.Equal(0, await PanelAuthTestHost.WithDbAsync(factory, db => db.PanelSessions.CountAsync(Ct)));
        var audit = await PanelAuthTestHost.GetAllAuditAsync(factory);
        var logoutEntry = Assert.Single(audit, a => a.Action == AuditActions.OperatorLogout);
        Assert.Equal(op.Id, logoutEntry.ActorId);
        Assert.Contains(sessionId.ToString("D"), logoutEntry.DetailsJson ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(factory.Logs.GetSnapshot(), r => r.Message.Contains("session-revoked", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- Criterio 4

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "PN-14")]
    public async Task Logout_OnOneDevice_KeepsOtherDeviceSessionAndHubConnection()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock, extraSettings: QuietBackgroundSettings());
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "246810", OperatorRole.Admin);

        var (httpA, csrfA, cookieA) = await FakePanelClient.LoginAsync(factory, op.Id, "246810");
        using var _a = httpA;
        var (httpB, _, cookieB) = await FakePanelClient.LoginAsync(factory, op.Id, "246810");
        using var _b = httpB;

        var sessions = await PanelAuthTestHost.WithDbAsync(factory, db => db.PanelSessions.AsNoTracking().ToListAsync(Ct));
        Assert.Equal(2, sessions.Count);

        await using var panelA = await FakePanelClient.ConnectAsync(factory, cookieA);
        await using var panelB = await FakePanelClient.ConnectAsync(factory, cookieB);
        await PanelAuthTestHost.WaitForPanelConnectionsAsync(factory, c => c.Count == 2 && c.Select(x => x.SessionId).Distinct().Count() == 2);

        using (var logout = await httpA.SendAsync(FakePanelClient.PostWithCsrf("/api/auth/logout", csrfA), Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        }

        Assert.Same(panelA.Closed, await Task.WhenAny(panelA.Closed, Task.Delay(TimeSpan.FromSeconds(5), Ct)));
        await PanelAuthTestHost.WaitForPanelConnectionsAsync(factory, c => c.Count == 1);

        using (var me = await httpB.GetAsync("/api/auth/me", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        }

        Assert.Equal(HubConnectionState.Connected, panelB.Connection.State);
        Assert.False(panelB.Closed.IsCompleted);
        Assert.Equal(1, await PanelAuthTestHost.WithDbAsync(factory, db => db.PanelSessions.CountAsync(Ct)));
    }

    // ---------------------------------------------------------------- Criterio 5

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task NonInteractiveRequests_DoNotRenew_AndSessionExpiresWithOpenHub()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock, extraSettings: QuietBackgroundSettings());
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Sara", "246810", OperatorRole.Operator);

        var (http, _, cookie) = await FakePanelClient.LoginAsync(factory, op.Id, "246810");
        using var _ = http;
        await using var panel = await FakePanelClient.ConnectAsync(factory, cookie);
        await PanelAuthTestHost.WaitForPanelConnectionsAsync(factory, c => c.Count == 1);

        // Finestra predefinita 15 minuti: una richiesta di background e una negoziazione dell'hub ogni minuto.
        for (var minute = 1; minute < 15; minute++)
        {
            clock.Advance(TimeSpan.FromMinutes(1));

            using (var bg = new HttpRequestMessage(HttpMethod.Get, "/api/stations"))
            {
                bg.Headers.Add(PanelAuthentication.BackgroundHeaderName, "1");
                using var response = await http.SendAsync(bg, Ct);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.False(response.Headers.Contains("Set-Cookie"), $"Set-Cookie inatteso su richiesta di background al minuto {minute}.");
            }

            using (var negotiate = await http.PostAsync($"{PanelHub.HubPath}/negotiate?negotiateVersion=1", content: null, Ct))
            {
                Assert.Equal(HttpStatusCode.OK, negotiate.StatusCode);
                Assert.False(negotiate.Headers.Contains("Set-Cookie"), $"Set-Cookie inatteso su negotiate al minuto {minute}.");
            }

            var lastSeen = await PanelAuthTestHost.WithDbAsync(factory, db => db.PanelSessions.Select(s => s.LastSeenAt).SingleAsync(Ct));
            Assert.Equal(TestData.T0, lastSeen);
        }

        Assert.Equal(HubConnectionState.Connected, panel.Connection.State);

        clock.Advance(TimeSpan.FromMinutes(1));
        using (var expired = new HttpRequestMessage(HttpMethod.Get, "/api/stations"))
        {
            expired.Headers.Add(PanelAuthentication.BackgroundHeaderName, "1");
            using var response = await http.SendAsync(expired, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using (var scope = factory.Services.CreateScope())
        {
            // Il revalidator periodico puo' aver gia' chiuso la connessione all'avanzamento dell'orologio:
            // si verifica il motivo registrato, non il conteggio di questo giro.
            await scope.ServiceProvider.GetRequiredService<PanelConnectionRevalidator>().RevalidateAsync(Ct);
        }

        Assert.Same(panel.Closed, await Task.WhenAny(panel.Closed, Task.Delay(TimeSpan.FromSeconds(5), Ct)));
        Assert.Contains(
            factory.Logs.GetSnapshot(),
            r => r.Id.Name == "PanelConnectionRevoked" && r.Message.Contains("inactivity-expired", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- Criterio 6

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task InteractiveRequest_UpdatesLastSeenAndRenewsCookie()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Gino", "135790", OperatorRole.Operator);

        using var client = PanelAuthTestHost.CreateHttpsClient(factory);
        await PanelAuthTestHost.LoginAndGetCsrfAsync(client, op.Id, "135790");

        time.SetUtcNow(TestData.T0.AddMinutes(10));
        using (var me = await client.GetAsync("/api/auth/me", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
            Assert.Contains(
                me.Headers.GetValues("Set-Cookie"),
                c => c.StartsWith(PanelAuthentication.DevelopmentCookieName + "=", StringComparison.Ordinal));
        }

        var lastSeen = await PanelAuthTestHost.WithDbAsync(factory, db => db.PanelSessions.Select(s => s.LastSeenAt).SingleAsync(Ct));
        Assert.Equal(TestData.T0.AddMinutes(10), lastSeen);

        // Oltre la finestra originale (T0+15) ma entro la nuova (T0+25).
        time.SetUtcNow(TestData.T0.AddMinutes(20));
        using (var stillValid = await client.GetAsync("/api/auth/me", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, stillValid.StatusCode);
        }
    }

    // ---------------------------------------------------------------- Criterio 7

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task Revalidator_DeletesExpiredRowsWithoutConnections_AndClosesRevokedSession()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock, extraSettings: QuietBackgroundSettings());
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Rita", "135790", OperatorRole.Operator);

        var expiredId = Guid.CreateVersion7(TestData.T0);
        var freshId = Guid.CreateVersion7(TestData.T0.AddSeconds(1));
        await PanelAuthTestHost.WithDbAsync(factory, async db =>
        {
            db.PanelSessions.Add(new PanelSession { Id = expiredId, OperatorId = op.Id, CreatedAt = TestData.T0.AddHours(-2), LastSeenAt = TestData.T0.AddMinutes(-15) });
            db.PanelSessions.Add(new PanelSession { Id = freshId, OperatorId = op.Id, CreatedAt = TestData.T0.AddHours(-2), LastSeenAt = TestData.T0.AddMinutes(-14) });
            await db.SaveChangesAsync(Ct);
        });

        var revalidator = factory.Services.GetRequiredService<PanelConnectionRevalidator>();
        Assert.Empty(factory.Services.GetRequiredService<IPanelConnectionRegistry>().Snapshot());
        Assert.Equal(0, await revalidator.RevalidateAsync(Ct));

        var remaining = await PanelAuthTestHost.WithDbAsync(factory, db => db.PanelSessions.Select(s => s.Id).ToListAsync(Ct));
        Assert.Equal([freshId], remaining);

        // Connessione aperta la cui sessione viene cancellata fuori dal logout.
        var (http, _, cookie) = await FakePanelClient.LoginAsync(factory, op.Id, "135790");
        using var _ = http;
        await using var panel = await FakePanelClient.ConnectAsync(factory, cookie);
        var connections = await PanelAuthTestHost.WaitForPanelConnectionsAsync(factory, c => c.Count == 1);
        var sessionId = connections[0].SessionId;

        await PanelAuthTestHost.WithDbAsync(factory, db => db.PanelSessions.Where(s => s.Id == sessionId).ExecuteDeleteAsync(Ct));
        Assert.Equal(1, await revalidator.RevalidateAsync(Ct));

        Assert.Same(panel.Closed, await Task.WhenAny(panel.Closed, Task.Delay(TimeSpan.FromSeconds(5), Ct)));
        Assert.Contains(
            factory.Logs.GetSnapshot(),
            r => r.Id.Name == "PanelConnectionRevoked" && r.Message.Contains("session-revoked", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- Criterio 8

    [Fact]
    [Trait("Req", "SC-14")]
    public void Registry_RegisterAfterCloseSession_AbortsAndDoesNotRegister()
    {
        var time = new ManualTimeProvider(TestData.T0);
        var registry = new PanelConnectionRegistry(time);
        var operatorId = Guid.CreateVersion7(TestData.T0);
        var closedSession = Guid.CreateVersion7(TestData.T0);
        var otherSession = Guid.CreateVersion7(TestData.T0.AddSeconds(1));

        Assert.Equal(0, registry.CloseSession(closedSession));

        var late = new FakeHubCallerContext("late");
        Assert.False(registry.Register(NewConnection(late, operatorId, closedSession)));
        Assert.True(late.Aborted);
        Assert.Empty(registry.Snapshot());

        // Un'altra sessione dello stesso operatore resta ammessa.
        var other = new FakeHubCallerContext("other");
        Assert.True(registry.Register(NewConnection(other, operatorId, otherSession)));
        Assert.False(other.Aborted);
        Assert.Single(registry.Snapshot());

        // Dopo 5 minuti la sessione chiusa viene dimenticata (oltre vale la rivalidazione).
        time.SetUtcNow(TestData.T0.AddMinutes(5));
        var afterRetention = new FakeHubCallerContext("after");
        Assert.True(registry.Register(NewConnection(afterRetention, operatorId, closedSession)));
        Assert.False(afterRetention.Aborted);
    }

    [Fact]
    [Trait("Req", "SC-14")]
    public void Registry_CloseSession_ClosesOnlyThatSession()
    {
        var registry = new PanelConnectionRegistry(new ManualTimeProvider(TestData.T0));
        var operatorId = Guid.CreateVersion7(TestData.T0);
        var sessionA = Guid.CreateVersion7(TestData.T0);
        var sessionB = Guid.CreateVersion7(TestData.T0.AddSeconds(1));
        var a = new FakeHubCallerContext("a");
        var b = new FakeHubCallerContext("b");
        registry.Register(NewConnection(a, operatorId, sessionA));
        registry.Register(NewConnection(b, operatorId, sessionB));

        Assert.Equal(1, registry.CloseSession(sessionA));
        Assert.True(a.Aborted);
        Assert.False(b.Aborted);
    }

    // ---------------------------------------------------------------- Criterio 9

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "PN-14")]
    public async Task RoleChange_PinChange_Disable_AndResetPin_DeleteAllOperatorSessions()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        _ = await PanelAuthTestHost.SeedOperatorAsync(factory, "KeepAdmin", "999999", OperatorRole.Admin);
        var bystander = await PanelAuthTestHost.SeedOperatorAsync(factory, "Bystander", "888888", OperatorRole.Operator);

        var commands = new (string Name, Func<OperatorService, Guid, Task> Mutate)[]
        {
            ("RoleOp", (s, id) => s.UpdateAsync(id, new UpdateOperatorCommand(Role: OperatorRole.Admin), Actor.System, Ct)),
            ("PinOp", (s, id) => s.UpdateAsync(id, new UpdateOperatorCommand(NewPin: "654321"), Actor.System, Ct)),
            ("DisableOp", (s, id) => s.UpdateAsync(id, new UpdateOperatorCommand(IsEnabled: false), Actor.System, Ct)),
            ("ResetOp", (s, _) => s.ResetPinByNameAsync("ResetOp", "765432", Actor.System, "test", Ct)),
        };

        foreach (var (name, mutate) in commands)
        {
            var target = await PanelAuthTestHost.SeedOperatorAsync(factory, name, "123456", OperatorRole.Operator);
            await AddSessionsAsync(factory, target.Id, 2);
            await AddSessionsAsync(factory, bystander.Id, 1);

            using (var scope = factory.Services.CreateScope())
            {
                await mutate(scope.ServiceProvider.GetRequiredService<OperatorService>(), target.Id);
            }

            var left = await PanelAuthTestHost.WithDbAsync(factory, db => db.PanelSessions.CountAsync(s => s.OperatorId == target.Id, Ct));
            Assert.True(left == 0, $"{name}: restano {left} sessioni");
        }

        Assert.Equal(4, await PanelAuthTestHost.WithDbAsync(factory, db => db.PanelSessions.CountAsync(s => s.OperatorId == bystander.Id, Ct)));
    }

    // ---------------------------------------------------------------- Criterio 11

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-06")]
    public async Task LoginHubLogout_NeverLogsCookieValueOrPin()
    {
        const string pin = "739184";
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock, extraSettings: QuietBackgroundSettings());
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", pin, OperatorRole.Admin);

        var (http, csrf, cookie) = await FakePanelClient.LoginAsync(factory, op.Id, pin);
        using var _ = http;
        await using (var panel = await FakePanelClient.ConnectAsync(factory, cookie))
        {
            await PanelAuthTestHost.WaitForPanelConnectionsAsync(factory, c => c.Count == 1);
            using var logout = await http.SendAsync(FakePanelClient.PostWithCsrf("/api/auth/logout", csrf), Ct);
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
            await Task.WhenAny(panel.Closed, Task.Delay(TimeSpan.FromSeconds(5), Ct));
        }

        var cookieValue = ExtractPanelCookieValue(cookie);
        Assert.True(cookieValue.Length > 40);
        var probe = cookieValue[..40];

        var audit = await PanelAuthTestHost.GetAllAuditAsync(factory);
        var logDump = string.Join('\n', factory.Logs.GetSnapshot().Select(r => $"{r.Message} {r.StructuredState}"));
        var auditDump = string.Join('\n', audit.Select(a => a.DetailsJson ?? string.Empty));
        foreach (var dump in new[] { logDump, auditDump })
        {
            Assert.DoesNotContain(probe, dump, StringComparison.Ordinal);
            Assert.DoesNotContain(pin, dump, StringComparison.Ordinal);
            Assert.DoesNotContain(csrf, dump, StringComparison.Ordinal);
        }
    }

    // ---------------------------------------------------------------- Helper

    private static async Task AddSessionsAsync(UnderdomeServerFactory factory, Guid operatorId, int count)
        => await PanelAuthTestHost.WithDbAsync(factory, async db =>
        {
            for (var i = 0; i < count; i++)
            {
                db.PanelSessions.Add(new PanelSession { Id = Guid.NewGuid(), OperatorId = operatorId, CreatedAt = TestData.T0, LastSeenAt = TestData.T0 });
            }

            await db.SaveChangesAsync(Ct);
        });

    private static ISecureDataFormat<AuthenticationTicket> GetTicketFormat(UnderdomeServerFactory factory)
        => factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(PanelAuthentication.Scheme)
            .TicketDataFormat;

    private static string ExtractPanelCookieValue(string cookieHeader)
    {
        var prefix = PanelAuthentication.DevelopmentCookieName + "=";
        var part = cookieHeader.Split(';', StringSplitOptions.TrimEntries)
            .Single(p => p.StartsWith(prefix, StringComparison.Ordinal));
        return part[prefix.Length..];
    }

    private static PanelConnection NewConnection(FakeHubCallerContext context, Guid operatorId, Guid sessionId)
        => new(context.ConnectionId, operatorId, sessionId, "stamp", context, TestData.T0);

    private static Operator NewOperator(string name) => new()
    {
        Id = Guid.CreateVersion7(TestData.T0),
        Name = name,
        PinHash = "v1$600000$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=",
        Role = OperatorRole.Admin,
        IsEnabled = true,
        FailedAttempts = 0,
        SecurityStamp = "stamp-test-123456",
        CreatedAt = TestData.T0,
        UpdatedAt = TestData.T0,
    };

    private sealed class FakeHubCallerContext : HubCallerContext
    {
        public FakeHubCallerContext(string connectionId)
        {
            ConnectionId = connectionId;
        }

        public bool Aborted { get; private set; }

        public override string ConnectionId { get; }

        public override string? UserIdentifier => null;

        public override ClaimsPrincipal? User => null;

        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();

        public override IFeatureCollection Features { get; } = new FeatureCollection();

        public override CancellationToken ConnectionAborted => CancellationToken.None;

        public override void Abort() => Aborted = true;
    }
}
