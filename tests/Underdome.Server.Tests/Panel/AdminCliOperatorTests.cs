using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Server.Admin;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: PN-14, SC-13, SC-14, NF-06 - CLI admin create-operator, reset-pin, operators, divieto --pin su argv,
// elevazione UAC in Production vs permesso senza UAC in Development (criterio 9, Q44).
public sealed class AdminCliOperatorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "PN-14")]
    public async Task CreateOperator_WithPinOnCommandLineArgs_IsRejectedWithExit64()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var cli = new AdminCli(
            () => throw new InvalidOperationException("Non deve costruire l'host."),
            new FakeElevation(true),
            output,
            error);

        var exit = await cli.RunAsync(["create-operator", "--name", "Max", "--role", "Admin", "--pin", "123456"], Ct);

        Assert.Equal(AdminCli.ExitUsage, exit);
        Assert.Contains("SC-13", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("123456", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "D-29")]
    public async Task ResolveCliEnvironment_RequiresAppsettingsDevelopmentFileToAllowDevBypass()
    {
        using var dir = new TempDirectory("cli-env");

        // Senza appsettings.Development.json nella cartella base (es. build pubblicata sul tablet),
        // anche con ASPNETCORE_ENVIRONMENT=Development la CLI resta in Production (UAC obbligatorio).
        Assert.Equal(Environments.Production, AdminCli.ResolveCliEnvironment(Environments.Development, dir.Path));
        Assert.Equal(Environments.Production, AdminCli.ResolveCliEnvironment(Environments.Production, dir.Path));

        // Con appsettings.Development.json presente (solo PC di sviluppo), Development e' consentito ma Production resta Production.
        await File.WriteAllTextAsync(dir.Combine("appsettings.Development.json"), "{}", Ct);
        Assert.Equal(Environments.Development, AdminCli.ResolveCliEnvironment(Environments.Development, dir.Path));
        Assert.Equal(Environments.Production, AdminCli.ResolveCliEnvironment(Environments.Production, dir.Path));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "PN-14")]
    public async Task ElevationCheck_RequiredInProduction_SkippedInDevelopmentOnlyForOperatorCommands()
    {
        // In Production senza elevazione: rifiutato (codice 5).
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        {
            var prodCli = new AdminCli(
                () => throw new InvalidOperationException("Non deve costruire l'host."),
                new FakeElevation(false),
                output,
                error,
                environmentName: Environments.Production);

            var exit = await prodCli.RunAsync(["create-operator", "--name", "Max", "--role", "Admin", "--pin-stdin"], Ct);
            Assert.Equal(AdminCli.ExitNotElevated, exit);
        }

        // In Development senza elevazione: consentito per create-operator/operators, ma NON per enrollment-code.
        await using var factory = PanelAuthTestHost.Create(environment: Environments.Production);
        _ = factory.Server; // Migra il database e crea il pepper.

        var logs = new FakeLogCollector();
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        using (var input = new StringReader("123456\n"))
        {
            var devCli = CreateCli(factory.DataDirectory, logs, elevated: false, output, error, input, Environments.Development);

            var createExit = await devCli.RunAsync(["create-operator", "--name", "DevAdmin", "--role", "Admin", "--pin-stdin"], Ct);
            Assert.Equal(AdminCli.ExitSuccess, createExit);

            var listExit = await devCli.RunAsync(["operators"], Ct);
            Assert.Equal(AdminCli.ExitSuccess, listExit);
            Assert.Contains("DevAdmin", output.ToString(), StringComparison.Ordinal);

            var enrollExit = await devCli.RunAsync(["enrollment-code", "--station", "1"], Ct);
            Assert.Equal(AdminCli.ExitNotElevated, enrollExit);
        }
    }

    [Fact]
    [Trait("Req", "PN-14")]
    [Trait("Req", "SC-13")]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-06")]
    public async Task CreateOperator_ResetPin_Operators_EndToEndWithHttpLogin()
    {
        const string firstPin = "135791";
        const string resetPin = "246802";

        await using var factory = PanelAuthTestHost.Create(environment: Environments.Production);
        _ = factory.Server;

        var cliLogs = new FakeLogCollector();

        // 1. admin create-operator --name Max --role Admin --pin-stdin
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        using (var input = new StringReader(firstPin + "\n"))
        {
            var cli = CreateCli(factory.DataDirectory, cliLogs, elevated: true, output, error, input, Environments.Production);
            var exit = await cli.RunAsync(["create-operator", "--name", "Max", "--role", "Admin", "--pin-stdin"], Ct);

            Assert.Equal(AdminCli.ExitSuccess, exit);
            Assert.Empty(error.ToString());
            Assert.Contains("Max", output.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(firstPin, output.ToString(), StringComparison.Ordinal);
        }

        // 2. Il PIN creato dalla CLI funziona su POST /api/auth/login.
        var max = await PanelAuthTestHost.WithDbAsync(factory, db => db.Operators.AsNoTracking().SingleAsync(o => o.Name == "Max", Ct));
        using var client = PanelAuthTestHost.CreateHttpsClient(factory);
        await PanelAuthTestHost.LoginAndGetCsrfAsync(client, max.Id, firstPin);

        // Blocchiamo l'operatore con 5 errori per verificare che reset-pin azzeri il blocco.
        for (var i = 0; i < 5; i++)
        {
            using var r = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = max.Id, pin = "000000" }, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        }

        // 3. admin reset-pin --name Max --pin-stdin
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        using (var input = new StringReader(resetPin + "\n"))
        {
            var cli = CreateCli(factory.DataDirectory, cliLogs, elevated: true, output, error, input, Environments.Production);
            var exit = await cli.RunAsync(["reset-pin", "--name", "Max", "--pin-stdin"], Ct);

            Assert.Equal(AdminCli.ExitSuccess, exit);
            Assert.Empty(error.ToString());
            Assert.DoesNotContain(resetPin, output.ToString(), StringComparison.Ordinal);
        }

        // 4. Il cookie precedente (vecchio SecurityStamp) e' invalidato; il nuovo PIN accede subito (lockout azzerato).
        using (var meInvalid = await client.GetAsync("/api/auth/me", Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, meInvalid.StatusCode);
        }

        using (var oldPinFail = await client.PostAsJsonAsync("/api/auth/login", new { operatorId = max.Id, pin = firstPin }, Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, oldPinFail.StatusCode);
        }

        await PanelAuthTestHost.LoginAndGetCsrfAsync(client, max.Id, resetPin);

        // 5. admin operators elenca senza stampare PIN o hash.
        var updatedMax = await PanelAuthTestHost.WithDbAsync(factory, db => db.Operators.AsNoTracking().SingleAsync(o => o.Id == max.Id, Ct));
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        {
            var cli = CreateCli(factory.DataDirectory, cliLogs, elevated: true, output, error, TextReader.Null, Environments.Production);
            var exit = await cli.RunAsync(["operators"], Ct);

            Assert.Equal(AdminCli.ExitSuccess, exit);
            var table = output.ToString();
            Assert.Contains("Max", table, StringComparison.Ordinal);
            Assert.Contains("Admin", table, StringComparison.Ordinal);
            Assert.DoesNotContain(resetPin, table, StringComparison.Ordinal);
            Assert.DoesNotContain(updatedMax.PinHash, table, StringComparison.Ordinal);
        }

        // 6. Audit CLI presente e nessun PIN nei log/audit.
        var audit = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.Contains(audit, a => a.Action == AuditActions.OperatorCreated && a.DetailsJson!.Contains("\"cli\"", StringComparison.Ordinal));
        Assert.Contains(audit, a => a.Action == AuditActions.OperatorPinChanged && a.DetailsJson!.Contains("\"cli\"", StringComparison.Ordinal));

        var logDump = string.Join('\n', cliLogs.GetSnapshot().Select(r => $"{r.Message} {r.StructuredState}"));
        var auditDump = string.Join('\n', audit.Select(a => a.DetailsJson ?? string.Empty));
        foreach (var dump in new[] { logDump, auditDump })
        {
            Assert.DoesNotContain(firstPin, dump, StringComparison.Ordinal);
            Assert.DoesNotContain(resetPin, dump, StringComparison.Ordinal);
            Assert.DoesNotContain(updatedMax.PinHash, dump, StringComparison.Ordinal);
        }
    }

    private static AdminCli CreateCli(
        string dataDirectory,
        FakeLogCollector logs,
        bool elevated,
        TextWriter output,
        TextWriter error,
        TextReader input,
        string environmentName)
        => new(
            () => AdminHost.Build(builder =>
            {
                builder.Environment.EnvironmentName = environmentName;
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:DataDirectory"] = dataDirectory,
                    ["Storage:RestrictAcl"] = string.Equals(environmentName, Environments.Development, StringComparison.OrdinalIgnoreCase) ? "false" : "true",
                    ["Panel:Auth:Pbkdf2Iterations"] = PanelAuthTestHost.FastTestIterations.ToString(System.Globalization.CultureInfo.InvariantCulture),
                });
                builder.Logging.ClearProviders();
                builder.Logging.AddProvider(new FakeLoggerProvider(logs));
            }),
            new FakeElevation(elevated),
            output,
            error,
            input,
            environmentName: environmentName);

    private sealed class FakeElevation(bool elevated) : IElevationCheck
    {
        public bool IsElevated() => elevated;
    }
}
