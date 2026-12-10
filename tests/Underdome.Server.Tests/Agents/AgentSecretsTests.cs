using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Admin;
using Underdome.Server.Agents;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Agents;

// Req: SC-13 - nessun token, codice di registrazione o intestazione Authorization nei log o in AuditEntries.DetailsJson
// durante l'intero ciclo enroll / connect / hello / heartbeat / replace / revoke / admin (piano 010, criterio 12).
public sealed partial class AgentSecretsTests
{
    [Fact]
    [Trait("Req", "SC-13")]
    public async Task FullAgentLifecycle_NeverLogsOrAuditsTokensCodesOrAuthorizationHeaders()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time, new Dictionary<string, string?>
        {
            // Cattura anche i log Debug/Trace (es. StateMismatch) per verificare che nessun livello esponga segreti.
            ["Logging:LogLevel:Underdome.Server"] = "Trace",
        });
        _ = factory.Server;

        var cliLogs = new FakeLogCollector();
        var secrets = new List<string>();

        // 1. Admin CLI: genera codice di registrazione per la postazione 1.
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        {
            var cli = CreateCli(factory.DataDirectory, time, cliLogs, output, error);
            Assert.Equal(AdminCli.ExitSuccess, await cli.RunAsync(["enrollment-code", "--station", "1"], TestContext.Current.CancellationToken));
            var cliCode = CodeRegex().Match(output.ToString()).Value;
            Assert.False(string.IsNullOrEmpty(cliCode));
            AddCodeSecrets(secrets, cliCode);

            // 2. Registrazione fallita con codice sentinella.
            const string wrongCode = "WXYZ-789A";
            AddCodeSecrets(secrets, wrongCode);
            var failed = await FakeAgent.PostEnrollAsync(factory, new EnrollRequest(wrongCode, "AA-BB-CC-DD-EE-01", "1.0"), "192.168.1.90");
            Assert.Equal(StatusCodes.Status401Unauthorized, failed.Status);

            // 3. Registrazione riuscita con il codice generato dalla CLI.
            var (status, body, _) = await FakeAgent.PostEnrollAsync(factory, new EnrollRequest(cliCode, "AA-BB-CC-DD-EE-01", "1.0"), "192.168.1.91");
            Assert.Equal(StatusCodes.Status200OK, status);
            var enrolled = System.Text.Json.JsonSerializer.Deserialize<EnrollResponse>(body, Server.Persistence.JsonDefaults.Options)!;
            secrets.Add(enrolled.Token);
            secrets.Add("Bearer " + enrolled.Token);

            // 4. Connessione con token sconosciuto (rifiutata).
            var bogusToken = AgentCredentials.CreateToken();
            secrets.Add(bogusToken);
            secrets.Add("Bearer " + bogusToken);
            await using (var bogus = FakeAgent.Create(factory, bogusToken))
            {
                await Assert.ThrowsAnyAsync<Exception>(() => bogus.Connection.StartAsync(TestContext.Current.CancellationToken));
            }

            // 5. Connessione valida, Hello, Heartbeat (con stato diverso per far scattare StateMismatch a Debug), sostituzione.
            await using var agent1 = await FakeAgent.ConnectAsync(factory, enrolled.Token, remoteIp: "192.168.1.91");
            await agent1.HelloAsync(mac: "AA-BB-CC-DD-EE-01");
            time.Advance(TimeSpan.FromSeconds(11));
            await agent1.HeartbeatAsync(StationState.InGame);

            await using var agent2 = await FakeAgent.ConnectAsync(factory, enrolled.Token, remoteIp: "192.168.1.92");
            Assert.True(await agent1.WaitClosedAsync());
            await agent2.HelloAsync(mac: "02-22-33-44-55-66");

            // 6. Revoca da Admin CLI e chiusura via rivalidazione.
            using var revokeOut = new StringWriter();
            using var revokeErr = new StringWriter();
            var cliRevoke = CreateCli(factory.DataDirectory, time, cliLogs, revokeOut, revokeErr);
            Assert.Equal(AdminCli.ExitSuccess, await cliRevoke.RunAsync(["revoke-token", "--station", "1"], TestContext.Current.CancellationToken));

            time.Advance(TimeSpan.FromSeconds(30));
            Assert.True(await agent2.WaitClosedAsync());

            // 7. Tentativo di riconnessione con token revocato.
            await using var afterRevoke = FakeAgent.Create(factory, enrolled.Token);
            await Assert.ThrowsAnyAsync<Exception>(() => afterRevoke.Connection.StartAsync(TestContext.Current.CancellationToken));
        }

        // Controllo di tutti i log del server e della CLI (messaggio, stato strutturato, eccezione).
        var allLogs = factory.Logs.GetSnapshot().Concat(cliLogs.GetSnapshot()).ToList();
        Assert.NotEmpty(allLogs);
        foreach (var record in allLogs)
        {
            var rendered = $"{record.Message} | {record.StructuredState} | {record.Exception}";
            Assert.DoesNotContain("Bearer ", rendered, StringComparison.OrdinalIgnoreCase);
            foreach (var secret in secrets)
            {
                Assert.DoesNotContain(secret, rendered, StringComparison.OrdinalIgnoreCase);
            }
        }

        // Controllo di tutte le voci di AuditEntries nel database.
        var auditEntries = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking().ToListAsync());
        Assert.NotEmpty(auditEntries);
        foreach (var entry in auditEntries)
        {
            var combined = $"{entry.ActorId} | {entry.TargetId} | {entry.DetailsJson}";
            Assert.DoesNotContain("Bearer ", combined, StringComparison.OrdinalIgnoreCase);
            foreach (var secret in secrets)
            {
                Assert.DoesNotContain(secret, combined, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    private static void AddCodeSecrets(List<string> secrets, string code)
    {
        secrets.Add(code);
        var normalized = AgentCredentials.NormalizeEnrollmentCode(code);
        if (normalized is not null)
        {
            secrets.Add(normalized);
        }
    }

    private static AdminCli CreateCli(string dataDirectory, TimeProvider time, FakeLogCollector logs, TextWriter output, TextWriter error)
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
            new ElevatedCheck(),
            output,
            error);

    private sealed class ElevatedCheck : IElevationCheck
    {
        public bool IsElevated() => true;
    }

    [GeneratedRegex("[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}")]
    private static partial Regex CodeRegex();
}
