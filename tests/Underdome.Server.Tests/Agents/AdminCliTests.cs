using System.Net;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Domain.Stations;
using Underdome.Server.Admin;
using Underdome.Server.Agents;
using Underdome.Server.Persistence;
using Underdome.Server.Tests.Support;
using Underdome.Server.Tests.Wake;
using Underdome.Server.Wake;

namespace Underdome.Server.Tests.Agents;

// Req: SC-13, NF-06 - riga di comando admin: controllo elevazione, codice solo su console e mai nei log,
// revoke-token, stations, help, codici di uscita (piano 010, par. 5.8; criterio 11).
public sealed partial class AdminCliTests
{
    [Fact]
    [Trait("Req", "SC-13")]
    public async Task RunAsync_NotElevated_ReturnsExitCode5AndDoesNotBuildHost()
    {
        var hostBuilt = false;
        using var output = new StringWriter();
        using var error = new StringWriter();
        var cli = new AdminCli(
            () =>
            {
                hostBuilt = true;
                throw new InvalidOperationException("Non deve costruire l'host senza elevazione.");
            },
            new FakeElevationCheck(false),
            output,
            error);

        var exit = await cli.RunAsync(["enrollment-code", "--station", "1"], TestContext.Current.CancellationToken);

        Assert.Equal(AdminCli.ExitNotElevated, exit);
        Assert.False(hostBuilt);
        Assert.Empty(output.ToString());
        Assert.Contains("amministratore", error.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-06")]
    public async Task EnrollmentCode_WhenElevated_PrintsCodeOnlyToConsoleAndNeverLogsIt()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        _ = factory.Server; // Inizializza e migra il database come fa il servizio.

        var cliLogs = new FakeLogCollector();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var cli = CreateCli(factory.DataDirectory, time, cliLogs, elevated: true, output, error);

        var exit = await cli.RunAsync(["enrollment-code", "--station", "1"], TestContext.Current.CancellationToken);

        Assert.Equal(AdminCli.ExitSuccess, exit);
        Assert.Empty(error.ToString());

        var text = output.ToString();
        var match = CodeRegex().Match(text);
        Assert.True(match.Success, $"Codice XXXX-XXXX atteso su console, trovato: {text}");
        var code = match.Value;
        var normalized = AgentCredentials.NormalizeEnrollmentCode(code)!;

        // T0 e' 18:00 UTC (10 dic 2026 = CET +01:00 -> 19:00 Roma, +10 min -> 19:10:00).
        Assert.Contains("10/12/2026 19:10:00", text, StringComparison.Ordinal);

        // Il codice non deve comparire mai nei log (ne' con trattino ne' normalizzato).
        var logDump = string.Join('\n', cliLogs.GetSnapshot().Select(r => $"{r.Message} {r.StructuredState}"));
        Assert.DoesNotContain(code, logDump, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(normalized, logDump, StringComparison.OrdinalIgnoreCase);

        // Nel database c'e' solo l'hash e il registro cita "cli" senza il codice.
        var station = await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Number == 1));
        Assert.Equal(AgentCredentials.HashEnrollmentCode(normalized), station.EnrollmentCodeHash);
        Assert.Equal(TestData.T0.AddMinutes(10), station.EnrollmentCodeExpiresAt);

        var audit = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.EnrollmentCodeCreated)
            .ToListAsync());
        var entry = Assert.Single(audit);
        Assert.Equal(ActorType.System, entry.ActorType);
        Assert.Contains("\"cli\"", entry.DetailsJson, StringComparison.Ordinal);
        Assert.DoesNotContain(code, entry.DetailsJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(normalized, entry.DetailsJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-06")]
    public async Task RevokeToken_WhenElevated_ClearsTokenAndWritesSystemCliAudit()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 3);

        var cliLogs = new FakeLogCollector();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var cli = CreateCli(factory.DataDirectory, time, cliLogs, elevated: true, output, error);

        var exit = await cli.RunAsync(["revoke-token", "--station", "3"], TestContext.Current.CancellationToken);

        Assert.Equal(AdminCli.ExitSuccess, exit);
        Assert.Empty(error.ToString());
        Assert.Contains("revocato", output.ToString(), StringComparison.OrdinalIgnoreCase);

        var station = await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == enrolled.StationId));
        Assert.Null(station.AgentTokenHash);
        Assert.Null(station.TokenIssuedAt);

        var audit = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.AgentTokenRevoked)
            .ToListAsync());
        var entry = Assert.Single(audit);
        Assert.Equal(ActorType.System, entry.ActorType);
        Assert.Contains("\"cli\"", entry.DetailsJson, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Stations_WhenElevated_ListsSeededStations()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        _ = factory.Server;

        var cliLogs = new FakeLogCollector();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var cli = CreateCli(factory.DataDirectory, time, cliLogs, elevated: true, output, error);

        var exit = await cli.RunAsync(["stations"], TestContext.Current.CancellationToken);

        Assert.Equal(AdminCli.ExitSuccess, exit);
        Assert.Empty(error.ToString());
        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(lines, l => l.Contains("Connessione", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("1 ", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("11 ", StringComparison.Ordinal));
    }

    [Theory]
    [Trait("Req", "SC-13")]
    [InlineData("help")]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("/?")]
    public async Task Help_WorksWithoutElevationAndReturnsZero(string arg)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var cli = new AdminCli(
            () => throw new InvalidOperationException("help non deve costruire l'host."),
            new FakeElevationCheck(false),
            output,
            error);

        var exit = await cli.RunAsync([arg], TestContext.Current.CancellationToken);

        Assert.Equal(AdminCli.ExitSuccess, exit);
        Assert.Empty(error.ToString());
        Assert.Contains("enrollment-code", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("wake --mac", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("wake --station", output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "SC-13")]
    [InlineData("enrollment-code")]
    [InlineData("revoke-token")]
    public async Task UnknownStation_ReturnsExitCode4(string subcommand)
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        _ = factory.Server;

        var cliLogs = new FakeLogCollector();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var cli = CreateCli(factory.DataDirectory, time, cliLogs, elevated: true, output, error);

        var exit = await cli.RunAsync([subcommand, "--station", "99"], TestContext.Current.CancellationToken);

        Assert.Equal(AdminCli.ExitStationNotFound, exit);
        Assert.Contains("99", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "SC-13")]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("enrollment-code")]
    [InlineData("enrollment-code --station 0")]
    [InlineData("enrollment-code --station abc")]
    [InlineData("revoke-token --station -1")]
    [InlineData("stations extra")]
    [InlineData("wake")]
    [InlineData("wake --station 0")]
    [InlineData("wake --mac invalid")]
    [InlineData("wake --mac 01-00-5E-00-00-01")]
    [InlineData("wake --mac AA-BB-CC-DD-EE-FF --broadcast not-an-ip")]
    [InlineData("wake --broadcast 192.168.1.255")]
    public async Task InvalidArguments_ReturnsExitCode64(string argsLine)
    {
        var args = argsLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var cli = new AdminCli(
            () => throw new InvalidOperationException("Argomenti non validi: non deve costruire l'host."),
            new FakeElevationCheck(true),
            output,
            error);

        var exit = await cli.RunAsync(args, TestContext.Current.CancellationToken);

        Assert.Equal(AdminCli.ExitUsage, exit);
        Assert.NotEmpty(error.ToString());
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task MissingDatabase_ReturnsExitCode3()
    {
        var time = new TimerTimeProvider(TestData.T0);
        using var emptyDir = new TempDirectory("admin-cli");
        var cliLogs = new FakeLogCollector();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var cli = CreateCli(emptyDir.Path, time, cliLogs, elevated: true, output, error);

        var exit = await cli.RunAsync(["stations"], TestContext.Current.CancellationToken);

        Assert.Equal(AdminCli.ExitDatabaseUnavailable, exit);
        Assert.Contains("Database non trovato", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void IsAdminCommand_RecognizesAdminFirstArgumentOnly()
    {
        Assert.True(AdminCli.IsAdminCommand(["admin", "help"]));
        Assert.True(AdminCli.IsAdminCommand(["ADMIN"]));
        Assert.False(AdminCli.IsAdminCommand([]));
        Assert.False(AdminCli.IsAdminCommand(["--environment", "Development"]));
    }

    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "SC-13")]
    public async Task WakeMac_NotElevated_ReturnsExitCode5AndSendsNothing()
    {
        var hostBuilt = false;
        using var output = new StringWriter();
        using var error = new StringWriter();
        var cli = new AdminCli(
            () =>
            {
                hostBuilt = true;
                throw new InvalidOperationException("Non deve costruire l'host senza elevazione.");
            },
            new FakeElevationCheck(false),
            output,
            error);

        var exit = await cli.RunAsync(["wake", "--mac", "AA-BB-CC-DD-EE-FF"], TestContext.Current.CancellationToken);

        Assert.Equal(AdminCli.ExitNotElevated, exit);
        Assert.False(hostBuilt);
        Assert.Empty(output.ToString());
        Assert.Contains("amministratore", error.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-06")]
    public async Task WakeMac_WhenElevated_SendsPacketsWritesCliAuditAndLeavesStationsUnchanged()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        _ = factory.Server;

        var sender = new FakeWakePacketSender(time);
        var cliLogs = new FakeLogCollector();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var cli = CreateCli(factory.DataDirectory, time, cliLogs, elevated: true, output, error, sender);

        var exit = await cli.RunAsync(["wake", "--mac", "aa:bb:cc:dd:ee:ff", "--broadcast", "192.168.1.255"], ct);

        Assert.Equal(AdminCli.ExitSuccess, exit);
        Assert.Empty(error.ToString());
        Assert.Contains("pacchetto inviato a 192.168.1.255", output.ToString(), StringComparison.OrdinalIgnoreCase);

        Assert.Equal(3, sender.Sent.Count);
        var expectedPacket = MagicPacket.Build(PhysicalAddress.Parse("AA-BB-CC-DD-EE-FF"));
        Assert.All(sender.Sent, p =>
        {
            Assert.Equal(new IPEndPoint(IPAddress.Parse("192.168.1.255"), 9), p.Target);
            Assert.Equal(expectedPacket, p.Packet);
        });

        // Nessun MAC scritto nella tabella Stations.
        var stationsWithMac = await factory.WithDbAsync(db => db.Stations.AsNoTracking().CountAsync(s => s.MacAddress != null, ct));
        Assert.Equal(0, stationsWithMac);

        // AuditEntry WakeSent con via = "cli".
        var audits = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.WakeSent)
            .ToListAsync(ct));
        var entry = Assert.Single(audits);
        Assert.Equal(ActorType.System, entry.ActorType);
        Assert.Equal("AA-BB-CC-DD-EE-FF", entry.TargetId);
        Assert.Contains("\"cli\"", entry.DetailsJson, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-06")]
    public async Task WakeStation_WhenRegisteredAndMissingMacAndUnknown_ReturnsExpectedExitCodes()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01", "192.168.1.21");
        await factory.WithDbAsync(async db =>
        {
            var s = await db.Stations.SingleAsync(x => x.Id == enrolled.StationId, ct);
            s.LastIp = "192.168.1.21";
            await db.SaveChangesAsync(ct);
            return 0;
        });

        var sender = new FakeWakePacketSender(time);
        var interfaces = new FakeNetworkInterfaceProvider(
            new NetworkInterfaceSubnet(IPAddress.Parse("192.168.1.5"), IPAddress.Parse("255.255.255.0")));
        var cliLogs = new FakeLogCollector();

        // Postazione 1 con MAC registrato -> 0 + 3 pacchetti a 192.168.1.255:9 + AuditEntry WakeSent con via = cli
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        {
            var cli = CreateCli(factory.DataDirectory, time, cliLogs, elevated: true, output, error, sender, interfaces);
            var exit = await cli.RunAsync(["wake", "--station", "1"], ct);
            Assert.Equal(AdminCli.ExitSuccess, exit);
            Assert.Empty(error.ToString());
            Assert.Contains("192.168.1.255", output.ToString(), StringComparison.Ordinal);
        }

        Assert.Equal(3, sender.Sent.Count);
        Assert.All(sender.Sent, p => Assert.Equal(new IPEndPoint(IPAddress.Parse("192.168.1.255"), 9), p.Target));

        var audits = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.WakeSent)
            .ToListAsync(ct));
        Assert.Contains(audits, a => a.DetailsJson is not null && a.DetailsJson.Contains("\"cli\"", StringComparison.Ordinal));

        // Postazione 2 senza MAC -> ExitOperationFailed (1)
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        {
            var cli = CreateCli(factory.DataDirectory, time, cliLogs, elevated: true, output, error, sender, interfaces);
            var exit = await cli.RunAsync(["wake", "--station", "2"], ct);
            Assert.Equal(AdminCli.ExitOperationFailed, exit);
            Assert.Contains("MAC", error.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        // Postazione 99 inesistente -> ExitStationNotFound (4)
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        {
            var cli = CreateCli(factory.DataDirectory, time, cliLogs, elevated: true, output, error, sender, interfaces);
            var exit = await cli.RunAsync(["wake", "--station", "99"], ct);
            Assert.Equal(AdminCli.ExitStationNotFound, exit);
        }
    }

    private static AdminCli CreateCli(
        string dataDirectory,
        TimeProvider time,
        FakeLogCollector logs,
        bool elevated,
        TextWriter output,
        TextWriter error,
        IWakePacketSender? wakeSender = null,
        INetworkInterfaceProvider? networkInterfaces = null)
        => new(
            () => AdminHost.Build(builder =>
            {
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:DataDirectory"] = dataDirectory,
                    ["Storage:RestrictAcl"] = "false",
                    ["Wake:RepeatDelayMilliseconds"] = "0",
                });
                builder.Logging.ClearProviders();
                builder.Logging.AddProvider(new FakeLoggerProvider(logs));
                builder.Logging.SetMinimumLevel(LogLevel.Trace);
                builder.Services.AddSingleton(time);
                if (wakeSender is not null)
                {
                    builder.Services.AddSingleton(wakeSender);
                }

                if (networkInterfaces is not null)
                {
                    builder.Services.AddSingleton(networkInterfaces);
                }
            }),
            new FakeElevationCheck(elevated),
            output,
            error);

    private sealed class FakeElevationCheck(bool elevated) : IElevationCheck
    {
        public bool IsElevated() => elevated;
    }

    [GeneratedRegex("[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}")]
    private static partial Regex CodeRegex();
}
