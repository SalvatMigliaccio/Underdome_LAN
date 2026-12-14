using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Underdome.Domain.Stations;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: SC-14, NF-04, PN-14, NF-06, NF-09 - blocco dei tentativi di login per coppia operatore + IP con blocco
// globale di riserva a 20 errori (piano 031, Q57 = B).
public sealed class LoginSourceLockoutTests
{
    private const string RemoteIpHeader = "X-Test-Remote-Ip";
    private const string Pin = "123456";
    private const string WrongPin = "000000";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---------------------------------------------------------------- Criterio 1

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-04")]
    public async Task FiveErrorsFromOneIp_LockOnlyThatIp_OtherIpLogsIn_ThenStepsGrow()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = CreateFactory(time);
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", Pin, OperatorRole.Admin);
        using var client = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);

        for (var i = 0; i < 5; i++)
        {
            using var fail = await LoginAsync(client, op.Id, WrongPin, "192.168.1.50");
            Assert.Equal(HttpStatusCode.Unauthorized, fail.StatusCode);
        }

        using (var locked = await LoginAsync(client, op.Id, WrongPin, "192.168.1.50"))
        {
            Assert.Equal(HttpStatusCode.Locked, locked.StatusCode);
            Assert.Equal("60", locked.Headers.GetValues("Retry-After").Single());
        }

        using (var other = await LoginAsync(client, op.Id, Pin, "192.168.1.10"))
        {
            Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        }

        // Scaduto il primo blocco, un altro errore dalla stessa sorgente la blocca per 5 minuti.
        time.SetUtcNow(TestData.T0.AddSeconds(61));
        using (var again = await LoginAsync(client, op.Id, WrongPin, "192.168.1.50"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
        }

        using (var locked5 = await LoginAsync(client, op.Id, Pin, "192.168.1.50"))
        {
            Assert.Equal(HttpStatusCode.Locked, locked5.StatusCode);
            Assert.Equal("300", locked5.Headers.GetValues("Retry-After").Single());
        }

        // IPv4 mappato in IPv6 = stessa sorgente.
        using (var mapped = await LoginAsync(client, op.Id, Pin, "::ffff:192.168.1.50"))
        {
            Assert.Equal(HttpStatusCode.Locked, mapped.StatusCode);
        }

        var persisted = await PanelAuthTestHost.WithDbAsync(factory, db => db.Operators.AsNoTracking().SingleAsync(o => o.Id == op.Id, Ct));
        Assert.Null(persisted.LockedUntil);
    }

    // ---------------------------------------------------------------- Criterio 2

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task DuringSourceLock_CorrectPinIsNotVerified()
    {
        var time = new ManualTimeProvider(TestData.T0);
        var counter = new VerifyCounter();
        await using var factory = CreateFactory(time, counter);
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Luca", Pin, OperatorRole.Operator);
        using var client = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);

        for (var i = 0; i < 5; i++)
        {
            using var fail = await LoginAsync(client, op.Id, WrongPin, "192.168.1.50");
            Assert.Equal(HttpStatusCode.Unauthorized, fail.StatusCode);
        }

        var before = counter.VerifyCalls;
        using (var locked = await LoginAsync(client, op.Id, Pin, "192.168.1.50"))
        {
            Assert.Equal(HttpStatusCode.Locked, locked.StatusCode);
        }

        Assert.Equal(before, counter.VerifyCalls);

        var audit = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.Contains(audit, a => a.Action == AuditActions.OperatorLoginFailed && (a.DetailsJson ?? string.Empty).Contains("source-locked", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- Criterio 3

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task TwentyErrorsFromDifferentIps_LockOperatorGlobally_WithSteps5_15_60()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = CreateFactory(time);
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Sara", Pin, OperatorRole.Operator);
        using var client = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);

        for (var ip = 1; ip <= 5; ip++)
        {
            for (var i = 0; i < 4; i++)
            {
                using var fail = await LoginAsync(client, op.Id, WrongPin, $"10.0.0.{ip}");
                Assert.Equal(HttpStatusCode.Unauthorized, fail.StatusCode);
            }
        }

        var persisted = await PanelAuthTestHost.WithDbAsync(factory, db => db.Operators.AsNoTracking().SingleAsync(o => o.Id == op.Id, Ct));
        Assert.Equal(20, persisted.FailedAttempts);
        Assert.Equal(TestData.T0.AddMinutes(5), persisted.LockedUntil);

        using (var fresh = await LoginAsync(client, op.Id, Pin, "10.0.0.99"))
        {
            Assert.Equal(HttpStatusCode.Locked, fresh.StatusCode);
            Assert.Equal("300", fresh.Headers.GetValues("Retry-After").Single());
        }

        // Passi successivi: 15 e poi 60 minuti (e restano 60).
        var expected = new[] { 15, 60, 60 };
        var now = TestData.T0.AddMinutes(5);
        foreach (var minutes in expected)
        {
            now = now.AddSeconds(1);
            time.SetUtcNow(now);
            using (var fail = await LoginAsync(client, op.Id, WrongPin, "10.0.0.200"))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, fail.StatusCode);
            }

            var lockedUntil = await PanelAuthTestHost.WithDbAsync(factory, db => db.Operators.Where(o => o.Id == op.Id).Select(o => o.LockedUntil).SingleAsync(Ct));
            Assert.Equal(now.AddMinutes(minutes), lockedUntil);
            now = now.AddMinutes(minutes);
        }

        var audit = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.Equal(4, audit.Count(a => a.Action == AuditActions.OperatorLockedOut));
    }

    // ---------------------------------------------------------------- Criterio 4

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "PN-14")]
    public async Task Success_AdminUnlock_AndResetPin_ResetCounters()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = CreateFactory(time);
        _ = await PanelAuthTestHost.SeedOperatorAsync(factory, "KeepAdmin", "999999", OperatorRole.Admin);
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Gino", Pin, OperatorRole.Operator);
        using var client = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);
        var tracker = factory.Services.GetRequiredService<LoginSourceTracker>();
        var keyA = LoginSourceKey.Create(op.Id, "192.168.1.50");
        var keyB = LoginSourceKey.Create(op.Id, "192.168.1.51");

        // Login corretto dopo 3 errori: coppia e contatore globale azzerati.
        await FailAsync(client, op.Id, "192.168.1.50", 3);
        Assert.Equal(3, tracker.GetFailures(keyA));
        using (var ok = await LoginAsync(client, op.Id, Pin, "192.168.1.50"))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        Assert.Equal(0, tracker.GetFailures(keyA));
        Assert.Equal(0, await FailedAttemptsAsync(factory, op.Id));

        // Sblocco Admin: tutte le coppie dell'operatore azzerate.
        await FailAsync(client, op.Id, "192.168.1.50", 5);
        await FailAsync(client, op.Id, "192.168.1.51", 2);
        Assert.NotNull(tracker.TryGetLock(keyA, time.GetUtcNow()));
        using (var scope = factory.Services.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<OperatorService>();
            var unlocked = await service.UpdateAsync(op.Id, new UpdateOperatorCommand(Unlock: true), Actor.System, Ct);
            Assert.Equal(OperatorMutationStatus.Ok, unlocked.Status);
        }

        Assert.Null(tracker.TryGetLock(keyA, time.GetUtcNow()));
        Assert.Equal(0, tracker.GetFailures(keyA));
        Assert.Equal(0, tracker.GetFailures(keyB));
        Assert.Equal(0, await FailedAttemptsAsync(factory, op.Id));

        // reset-pin (servizio nello stesso processo del server).
        await FailAsync(client, op.Id, "192.168.1.50", 5);
        using (var scope = factory.Services.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<OperatorService>();
            var reset = await service.ResetPinByNameAsync("Gino", "654321", Actor.System, "test", Ct);
            Assert.Equal(OperatorMutationStatus.Ok, reset.Status);
        }

        Assert.Equal(0, tracker.GetFailures(keyA));
        using (var okAfterReset = await LoginAsync(client, op.Id, "654321", "192.168.1.50"))
        {
            Assert.Equal(HttpStatusCode.OK, okAfterReset.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "PN-14")]
    public async Task SecurityStampChangedOutOfProcess_UnlocksSourceImmediately()
    {
        // Q57 criterio 4, opzione A: admin reset-pin gira in un altro processo e cambia solo il database.
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = CreateFactory(time);
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Nina", Pin, OperatorRole.Operator);
        using var client = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);

        await FailAsync(client, op.Id, "192.168.1.50", 5);
        using (var locked = await LoginAsync(client, op.Id, Pin, "192.168.1.50"))
        {
            Assert.Equal(HttpStatusCode.Locked, locked.StatusCode);
        }

        // Cambio del timbro scritto direttamente nel database, senza passare dal LoginSourceTracker del server.
        await PanelAuthTestHost.WithDbAsync(factory, db => db.Operators
            .Where(o => o.Id == op.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(o => o.SecurityStamp, OperatorService.GenerateSecurityStamp()), Ct));

        using (var ok = await LoginAsync(client, op.Id, Pin, "192.168.1.50"))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "SC-14")]
    public void Tracker_ObserveSecurityStamp_ResetsOnlyOnChange()
    {
        var options = new PanelAuthOptions { MaxFailedAttempts = 1, LockoutMinutesSteps = [60], SourceTrackerMaxEntries = 100 };
        var tracker = new LoginSourceTracker();
        var operatorId = Guid.NewGuid();
        var otherOperator = Guid.NewGuid();
        var key = LoginSourceKey.Create(operatorId, "10.0.0.1");
        var otherKey = LoginSourceKey.Create(otherOperator, "10.0.0.1");

        Assert.False(tracker.ObserveSecurityStamp(operatorId, "stamp-1"));
        Assert.False(tracker.ObserveSecurityStamp(otherOperator, "other-1"));
        tracker.RegisterFailure(key, TestData.T0, options);
        tracker.RegisterFailure(otherKey, TestData.T0, options);

        Assert.False(tracker.ObserveSecurityStamp(operatorId, "stamp-1"));
        Assert.NotNull(tracker.TryGetLock(key, TestData.T0));

        Assert.True(tracker.ObserveSecurityStamp(operatorId, "stamp-2"));
        Assert.Null(tracker.TryGetLock(key, TestData.T0));
        Assert.NotNull(tracker.TryGetLock(otherKey, TestData.T0));
    }

    // ---------------------------------------------------------------- Criterio 5

    [Fact]
    [Trait("Req", "NF-06")]
    [Trait("Req", "SC-13")]
    public async Task SourceLock_WritesAuditWithIpAndDuration_NeverPin()
    {
        const string secretWrongPin = "731902";
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = CreateFactory(time);
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Rita", Pin, OperatorRole.Operator);
        using var client = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);

        for (var i = 0; i < 5; i++)
        {
            using var fail = await LoginAsync(client, op.Id, secretWrongPin, "192.168.1.77");
            Assert.Equal(HttpStatusCode.Unauthorized, fail.StatusCode);
        }

        var audit = await PanelAuthTestHost.GetAllAuditAsync(factory);
        var entry = Assert.Single(audit, a => a.Action == AuditActions.OperatorSourceLockedOut);
        Assert.Equal(op.Id, entry.ActorId);
        Assert.Contains("\"remoteIp\":\"192.168.1.77\"", entry.DetailsJson, StringComparison.Ordinal);
        Assert.Contains("\"lockoutMinutes\":1", entry.DetailsJson, StringComparison.Ordinal);
        Assert.Contains("\"failures\":5", entry.DetailsJson, StringComparison.Ordinal);

        Assert.Contains(factory.Logs.GetSnapshot(), r => r.Id.Name == "PanelOperatorSourceLockedOut");

        var logDump = string.Join('\n', factory.Logs.GetSnapshot().Select(r => $"{r.Message} {r.StructuredState}"));
        var auditDump = string.Join('\n', audit.Select(a => a.DetailsJson ?? string.Empty));
        Assert.DoesNotContain(secretWrongPin, logDump, StringComparison.Ordinal);
        Assert.DoesNotContain(secretWrongPin, auditDump, StringComparison.Ordinal);
        Assert.DoesNotContain(Pin, auditDump, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- Criterio 6

    [Fact]
    [Trait("Req", "NF-04")]
    public void Tracker_NeverExceedsMaxEntries_AndNeverEvictsLockedEntries()
    {
        var options = new PanelAuthOptions
        {
            MaxFailedAttempts = 1,
            LockoutMinutesSteps = [60],
            SourceTrackerMaxEntries = 100,
        };
        var tracker = new LoginSourceTracker();
        var operatorId = Guid.NewGuid();

        // 10 coppie bloccate (MaxFailedAttempts = 1), poi 140 coppie non bloccate con limite alto.
        var locked = Enumerable.Range(0, 10).Select(i => LoginSourceKey.Create(operatorId, $"10.1.0.{i}")).ToList();
        foreach (var key in locked)
        {
            Assert.Equal(60, tracker.RegisterFailure(key, TestData.T0, options));
        }

        var unlockedOptions = new PanelAuthOptions { MaxFailedAttempts = 5, LockoutMinutesSteps = [1], SourceTrackerMaxEntries = 100 };
        for (var i = 0; i < 140; i++)
        {
            tracker.RegisterFailure(LoginSourceKey.Create(operatorId, $"10.2.{i / 250}.{i % 250}"), TestData.T0.AddSeconds(i), unlockedOptions);
            Assert.True(tracker.Count <= 100, $"voci: {tracker.Count}");
        }

        Assert.Equal(100, tracker.Count);
        foreach (var key in locked)
        {
            Assert.NotNull(tracker.TryGetLock(key, TestData.T0.AddMinutes(1)));
        }

        // Le voci scartate sono le non bloccate piu' vecchie.
        Assert.Equal(0, tracker.GetFailures(LoginSourceKey.Create(operatorId, "10.2.0.0")));
        Assert.Equal(1, tracker.GetFailures(LoginSourceKey.Create(operatorId, "10.2.0.139")));
    }

    [Fact]
    [Trait("Req", "SC-14")]
    public void Tracker_ForgetsFailuresAfter24HoursWithoutErrors()
    {
        var options = new PanelAuthOptions { MaxFailedAttempts = 5, LockoutMinutesSteps = [1], SourceTrackerMaxEntries = 100 };
        var tracker = new LoginSourceTracker();
        var key = LoginSourceKey.Create(Guid.NewGuid(), null);
        Assert.Equal(LoginSourceKey.UnknownIp, key.RemoteIp);

        for (var i = 0; i < 4; i++)
        {
            Assert.Null(tracker.RegisterFailure(key, TestData.T0, options));
        }

        Assert.Null(tracker.RegisterFailure(key, TestData.T0.AddHours(24), options));
        Assert.Equal(1, tracker.GetFailures(key));
    }

    // ---------------------------------------------------------------- Rilavorazione 2026-12-14

    [Theory]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-04")]
    [InlineData("2001:db8:1:2:aaaa:bbbb:cccc:dddd", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2::/64")]
    [InlineData("fe80::1234:5678%3", "fe80::/64")]
    [InlineData("192.168.1.50", "192.168.1.50")]
    [InlineData("::ffff:192.168.1.50", "192.168.1.50")]
    [InlineData(null, LoginSourceKey.UnknownIp)]
    [InlineData("", LoginSourceKey.UnknownIp)]
    public void SourceKey_Ipv6UsesSlash64Prefix_Ipv4AndMappedStayIpv4(string? remoteIp, string expected)
    {
        Assert.Equal(expected, LoginSourceKey.NormalizeSource(remoteIp));
        Assert.Equal(expected, LoginSourceKey.Create(Guid.NewGuid(), remoteIp).RemoteIp);
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-04")]
    public async Task Ipv6RotatingAddressesInSameSlash64_ShareOneSourceLock_OtherPrefixLogsIn()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = CreateFactory(time);
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Ivo", Pin, OperatorRole.Operator);
        using var client = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);

        for (var i = 1; i <= 5; i++)
        {
            await FailAsync(client, op.Id, $"2001:db8:1:2::{i:x}", 1);
        }

        using (var rotated = await LoginAsync(client, op.Id, Pin, "2001:db8:1:2:ffff::99"))
        {
            Assert.Equal(HttpStatusCode.Locked, rotated.StatusCode);
        }

        using (var otherPrefix = await LoginAsync(client, op.Id, Pin, "2001:db8:1:3::1"))
        {
            Assert.Equal(HttpStatusCode.OK, otherPrefix.StatusCode);
        }

        var audit = await PanelAuthTestHost.GetAllAuditAsync(factory);
        var entry = Assert.Single(audit, a => a.Action == AuditActions.OperatorSourceLockedOut);
        Assert.Contains("2001:db8:1:2::", entry.DetailsJson, StringComparison.Ordinal);
        Assert.Contains("64", entry.DetailsJson, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NF-06")]
    [Trait("Req", "SC-13")]
    public async Task UnknownOperatorAndGenericFailure_AuditAndLogUseNormalizedSource_NeverPin()
    {
        const string secretWrongPin = "582014";
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = CreateFactory(time);
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Ugo", Pin, OperatorRole.Operator);
        using var client = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);

        using (var unknown = await LoginAsync(client, Guid.NewGuid(), secretWrongPin, "2001:db8:9:9:1:2:3:4"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        }

        using (var wrong = await LoginAsync(client, op.Id, secretWrongPin, "2001:db8:9:9:5:6:7:8"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        var audit = await PanelAuthTestHost.GetAllAuditAsync(factory);
        var failures = audit.Where(a => a.Action == AuditActions.OperatorLoginFailed).ToList();
        Assert.Equal(2, failures.Count);
        Assert.All(failures, a =>
        {
            Assert.Contains("2001:db8:9:9::", a.DetailsJson, StringComparison.Ordinal);
            Assert.DoesNotContain("1:2:3:4", a.DetailsJson, StringComparison.Ordinal);
            Assert.DoesNotContain("5:6:7:8", a.DetailsJson, StringComparison.Ordinal);
        });

        var failedLogs = factory.Logs.GetSnapshot().Where(r => r.Id.Name == "PanelLoginFailed").ToList();
        Assert.Equal(2, failedLogs.Count);
        Assert.All(failedLogs, r => Assert.Contains("2001:db8:9:9::/64", r.Message, StringComparison.Ordinal));

        var logDump = string.Join('\n', factory.Logs.GetSnapshot().Select(r => $"{r.Message} {r.StructuredState}"));
        var auditDump = string.Join('\n', audit.Select(a => a.DetailsJson ?? string.Empty));
        Assert.DoesNotContain(secretWrongPin, logDump, StringComparison.Ordinal);
        Assert.DoesNotContain(secretWrongPin, auditDump, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NF-04")]
    public void Tracker_Eviction_SkipsEntriesLockedAfterExpiry_AndKeepsLimit()
    {
        // Voce bloccata scaduta: torna candidabile e viene scartata; una nuova voce bloccata non lo e' mai.
        var lockNow = new PanelAuthOptions { MaxFailedAttempts = 1, LockoutMinutesSteps = [1], SourceTrackerMaxEntries = 2 };
        var tracker = new LoginSourceTracker();
        var operatorId = Guid.NewGuid();
        var expired = LoginSourceKey.Create(operatorId, "10.3.0.1");
        var active = LoginSourceKey.Create(operatorId, "10.3.0.2");

        Assert.Equal(1, tracker.RegisterFailure(expired, TestData.T0, lockNow));
        Assert.Equal(1, tracker.RegisterFailure(active, TestData.T0.AddMinutes(5), lockNow));

        var fresh = LoginSourceKey.Create(operatorId, "10.3.0.3");
        tracker.RegisterFailure(fresh, TestData.T0.AddMinutes(5), lockNow);

        Assert.Equal(2, tracker.Count);
        Assert.Equal(0, tracker.GetFailures(expired));
        Assert.NotNull(tracker.TryGetLock(active, TestData.T0.AddMinutes(5)));
        Assert.Equal(1, tracker.GetFailures(fresh));

        // Tutte bloccate: la nuova sorgente non si traccia e il limite resta rispettato.
        Assert.Null(tracker.RegisterFailure(LoginSourceKey.Create(operatorId, "10.3.0.4"), TestData.T0.AddMinutes(5), lockNow));
        Assert.Equal(2, tracker.Count);
    }

    // ---------------------------------------------------------------- Rilavorazione 2026-12-14 (qa-engineer)

    [Theory]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-04")]
    [InlineData("fe80::1%3", "fe80::/64")]
    [InlineData("fe80::abcd:1234:5678:9abc%17", "fe80::/64")]
    [InlineData("FE80::1%3", "fe80::/64")]
    [InlineData("2001:DB8:0001:0002:0000:0000:0000:0001", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:aaaa:bbbb:cccc:dddd:eeee:ffff", "2001:db8:aaaa:bbbb::/64")]
    [InlineData("::1", "::/64")]
    [InlineData("::ffff:10.0.0.7", "10.0.0.7")]
    [InlineData("   ", LoginSourceKey.UnknownIp)]
    public void SourceKey_LinkLocalScopeIdAndTextVariants_NormalizeToSamePrefix(string remoteIp, string expected)
    {
        Assert.Equal(expected, LoginSourceKey.NormalizeSource(remoteIp));
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-04")]
    public void SourceKey_LinkLocalWithDifferentScopeIdsAndHosts_IsOneSource_OtherOperatorIsNot()
    {
        var operatorId = Guid.NewGuid();
        var a = LoginSourceKey.Create(operatorId, "fe80::1%3");
        var b = LoginSourceKey.Create(operatorId, "fe80::2:3:4:5%12");
        var c = LoginSourceKey.Create(Guid.NewGuid(), "fe80::1%3");

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.DoesNotContain('%', a.RemoteIp);
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-04")]
    public void Tracker_SourceSteps_1_5_15_60_ThenStay60_AndRestartAfter24HoursWithoutErrors()
    {
        // Regressione dopo la rimozione di SourceEntry.LockStep: il passo si ricava solo da Failures.
        var options = new PanelAuthOptions { MaxFailedAttempts = 5, LockoutMinutesSteps = [1, 5, 15, 60], SourceTrackerMaxEntries = 100 };
        var tracker = new LoginSourceTracker();
        var key = LoginSourceKey.Create(Guid.NewGuid(), "2001:db8:5:5::1");
        var now = TestData.T0;

        for (var i = 1; i <= 4; i++)
        {
            Assert.Null(tracker.RegisterFailure(key, now, options));
        }

        var expected = new[] { 1, 5, 15, 60, 60 };
        foreach (var minutes in expected)
        {
            Assert.Equal(minutes, tracker.RegisterFailure(key, now, options));
            Assert.Equal(minutes * 60, tracker.TryGetLock(key, now));
            now = now.AddMinutes(minutes).AddSeconds(1);
            Assert.Null(tracker.TryGetLock(key, now));
        }

        // 24 ore senza errori a blocco scaduto: il contatore riparte e il primo blocco torna a 1 minuto.
        now = now.AddHours(24);
        for (var i = 1; i <= 4; i++)
        {
            Assert.Null(tracker.RegisterFailure(key, now, options));
        }

        Assert.Equal(1, tracker.RegisterFailure(key, now, options));
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-04")]
    public async Task SourceLockSteps_OverHttp_RetryAfter_60_300_900_3600_ForIpv6Source()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = CreateFactory(time);
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Lia", Pin, OperatorRole.Operator);
        using var client = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);

        await FailAsync(client, op.Id, "2001:db8:7:7::1", 5);
        var now = TestData.T0;
        foreach (var seconds in new[] { 60, 300, 900, 3600 })
        {
            // Ogni tentativo arriva da un indirizzo diverso dello stesso /64.
            using (var locked = await LoginAsync(client, op.Id, Pin, $"2001:db8:7:7::{seconds:x}"))
            {
                Assert.Equal(HttpStatusCode.Locked, locked.StatusCode);
                Assert.Equal(seconds.ToString(CultureInfo.InvariantCulture), locked.Headers.GetValues("Retry-After").Single());
            }

            now = now.AddSeconds(seconds + 1);
            time.SetUtcNow(now);
            if (seconds != 3600)
            {
                await FailAsync(client, op.Id, "2001:db8:7:7::abcd", 1);
            }
        }

        // Scaduto l'ultimo blocco, il PIN giusto entra; il blocco globale (20 errori) non e' mai scattato.
        using (var ok = await LoginAsync(client, op.Id, Pin, "2001:db8:7:7::1"))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }
    }

    // ---------------------------------------------------------------- Criterio 7

    [Theory]
    [Trait("Req", "NF-09")]
    [InlineData("Panel:Auth:OperatorMaxFailedAttempts", "5", "OperatorMaxFailedAttempts")]
    [InlineData("Panel:Auth:OperatorLockoutMinutesSteps:0", "0", "OperatorLockoutMinutesSteps")]
    [InlineData("Panel:Auth:SourceTrackerMaxEntries", "99", "SourceTrackerMaxEntries")]
    public async Task InvalidSourceLockoutConfiguration_FailsStartupWithEventId1002(string key, string value, string fragment)
    {
        await using var factory = new UnderdomeServerFactory().WithSettings(new Dictionary<string, string?> { [key] = value });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.CreateClient());

        var record = Assert.Single(ex.Records, r => r.Id.Id == 1002);
        Assert.Contains(fragment, record.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void Validator_EmptyOperatorSteps_Fails()
    {
        var options = new PanelAuthOptions
        {
            KeysDirectory = "keys",
            MinPinLength = 6,
            MaxPinLength = 8,
            Pbkdf2Iterations = PanelAuthOptions.MinimumPbkdf2Iterations,
            MaxFailedAttempts = 5,
            LockoutMinutesSteps = [1, 5, 15, 60],
            OperatorMaxFailedAttempts = 20,
            OperatorLockoutMinutesSteps = [],
            SourceTrackerMaxEntries = 10000,
            LoginRateLimit = new LoginRateLimitOptions { PermitLimit = 10, GlobalPermitLimit = 30, WindowSeconds = 60 },
        };

        var result = new PanelAuthOptionsValidator().Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("OperatorLockoutMinutesSteps", result.FailureMessage, StringComparison.Ordinal);

        options.OperatorLockoutMinutesSteps = [5, 15, 60];
        Assert.True(new PanelAuthOptionsValidator().Validate(null, options).Succeeded);
    }

    // ---------------------------------------------------------------- Helper

    private static UnderdomeServerFactory CreateFactory(TimeProvider time, VerifyCounter? counter = null)
    {
        var factory = PanelAuthTestHost.Create(time, extraSettings: new Dictionary<string, string?>
        {
            ["Panel:Auth:LoginRateLimit:PermitLimit"] = "100",
            ["Panel:Auth:LoginRateLimit:GlobalPermitLimit"] = "200",
        });

        return factory.WithServices(services =>
        {
            services.AddSingleton<IStartupFilter, RemoteIpStartupFilter>();
            if (counter is not null)
            {
                services.AddSingleton(counter);
                services.RemoveAll<IPinHasher>();
                services.AddSingleton<PinHasher>();
                services.AddSingleton<IPinHasher>(sp => new CountingPinHasher(sp.GetRequiredService<PinHasher>(), counter));
            }
        });
    }

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, Guid operatorId, string pin, string remoteIp)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { operatorId, pin }),
        };
        request.Headers.Add(RemoteIpHeader, remoteIp);
        return await client.SendAsync(request, Ct);
    }

    private static async Task FailAsync(HttpClient client, Guid operatorId, string remoteIp, int count)
    {
        for (var i = 0; i < count; i++)
        {
            using var response = await LoginAsync(client, operatorId, WrongPin, remoteIp);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    private static Task<int> FailedAttemptsAsync(UnderdomeServerFactory factory, Guid operatorId)
        => PanelAuthTestHost.WithDbAsync(factory, db => db.Operators.Where(o => o.Id == operatorId).Select(o => o.FailedAttempts).SingleAsync(Ct));

    /// <summary>Middleware di test: imposta <c>Connection.RemoteIpAddress</c> dall'header <c>X-Test-Remote-Ip</c>.</summary>
    private sealed class RemoteIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
            => app =>
            {
                app.Use(async (context, nextMiddleware) =>
                {
                    if (context.Request.Headers.TryGetValue(RemoteIpHeader, out var raw)
                        && IPAddress.TryParse(raw.ToString(), out var ip))
                    {
                        context.Connection.RemoteIpAddress = ip;
                    }

                    await nextMiddleware(context);
                });
                next(app);
            };
    }

    internal sealed class VerifyCounter
    {
        private int _verifyCalls;

        public int VerifyCalls => Volatile.Read(ref _verifyCalls);

        public void Increment() => Interlocked.Increment(ref _verifyCalls);
    }

    private sealed class CountingPinHasher(IPinHasher inner, VerifyCounter counter) : IPinHasher
    {
        public bool IsValidPinFormat(string? pin) => inner.IsValidPinFormat(pin);

        public string HashPin(string pin) => inner.HashPin(pin);

        public bool VerifyPin(string pin, string storedHash)
        {
            counter.Increment();
            return inner.VerifyPin(pin, storedHash);
        }

        public void DummyVerify(string pin) => inner.DummyVerify(pin);
    }
}
