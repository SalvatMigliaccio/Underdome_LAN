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

    private static AdminCli CreateCli(
        string dataDirectory,
        TimeProvider time,
        FakeLogCollector logs,
        bool elevated,
        TextWriter output,
        TextWriter error)
        => new(
            () => AdminHost.Build(builder =>
            {
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:DataDirectory"] = dataDirectory,
                    ["Storage:RestrictAcl"] = "false",
                });
                builder.Logging.ClearProviders();
                builder.Logging.AddProvider(new FakeLoggerProvider(logs));
                builder.Logging.SetMinimumLevel(LogLevel.Trace);
                builder.Services.AddSingleton(time);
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
