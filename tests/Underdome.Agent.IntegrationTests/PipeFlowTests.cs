using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Underdome.Agent.Hosting;
using Underdome.Agent.IntegrationTests.Support;
using Underdome.Agent.Pipes;
using Underdome.Agent.Shell;
using Underdome.Agent.Storage;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Tests.Support;
using ServerAccessRequestStatus = Underdome.Server.Persistence.Entities.AccessRequestStatus;

namespace Underdome.Agent.IntegrationTests;

/// <summary>
/// I test che avviano o uccidono <c>Underdome.Agent.TestApp</c> non girano in parallelo tra loro, e nemmeno con le altre
/// collezioni dell'assembly (<c>DisableParallelization</c>): usano processi veri e, per AG-08, un cronometro reale che non
/// deve dipendere dal carico degli altri test d'integrazione nello stesso processo.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TestAppProcessesGroup
{
    public const string Name = "TestApp processes";
}

// Req: SC-01, AG-07, FE-10, CV-03 - piano 041, criteri 2 e 5: agente vero (CurrentUser) con la pipe vera e
// Underdome.Agent.TestApp come client (par. 5.9); server in memoria.
[Collection(TestAppProcessesGroup.Name)]
public sealed class PipeFlowTests : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 15, 15, 0, 0, TimeSpan.Zero);
    private static readonly string TestAppPath = Path.Combine(AppContext.BaseDirectory, "Underdome.Agent.TestApp.exe");

    private readonly TimerTimeProvider _time = new(T0);
    private readonly string _work = Path.Combine(Path.GetTempPath(), "underdome-tests", "pipe-" + Guid.NewGuid().ToString("N"));
    private readonly List<Process> _clients = [];
    private UnderdomeServerFactory _server = null!;

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_work);
        _server = AgentTestHost.Create(_time);
        _ = _server.Server;
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients)
        {
            try
            {
                if (!client.HasExited)
                {
                    client.Kill();
                }
            }
            catch (InvalidOperationException)
            {
                // Gia' uscito.
            }

            client.Dispose();
        }

        await _server.DisposeAsync();
        Directory.Delete(_work, recursive: true);
    }

    [Fact]
    [Trait("Req", "AG-07")]
    [Trait("Req", "FE-10")]
    [Trait("Req", "CV-03")]
    public async Task RealShellPath_HelloSnapshotRequestAccess_SnapshotWithoutCommands_AccessRequestOnServer()
    {
        Assert.True(File.Exists(TestAppPath), "TestApp non copiato nell'output dei test.");
        await using var agent = Agent(TestAppPath);
        var stationId = await StartReadyAsync(agent, 5);
        var snapshotId = Guid.NewGuid();
        var requestId = Guid.NewGuid();

        var responses = await RunClientAsync(
            agent,
            [
                new ShellHello(Guid.NewGuid(), ShellProtocol.Version, "test"),
                new GetSnapshot(snapshotId),
                new RequestAccess(requestId),
            ],
            lines => lines.Any(l => l.Contains(requestId.ToString(), StringComparison.Ordinal)));

        var snapshot = Assert.Single(responses, r => r.GetProperty("type").GetString() == "snapshot");
        Assert.Equal(snapshotId, snapshot.GetProperty("requestId").GetGuid());
        Assert.Equal("Ready", snapshot.GetProperty("snapshot").GetProperty("state").GetString());
        var raw = snapshot.GetRawText();
        Assert.DoesNotContain("launchCommand", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("launchArguments", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("executableMatchers", raw, StringComparison.OrdinalIgnoreCase);

        var result = Assert.Single(responses, r => r.GetProperty("type").GetString() == "result");
        Assert.Equal(requestId, result.GetProperty("requestId").GetGuid());
        Assert.Equal("Accepted", result.GetProperty("outcome").GetString());

        await WaitAsync(
            async () => await _server.WithDbAsync(db => db.AccessRequests.AnyAsync(
                r => r.StationId == stationId && r.Status == ServerAccessRequestStatus.Pending, TestContext.Current.CancellationToken)),
            "richiesta di accesso sul server");
        Assert.DoesNotContain(agent.LogRecords, r => r.Id.Id == 1853);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task OtherConfiguredShellPath_ClientDisconnectedImmediately_AlertOnceInTwoAttempts()
    {
        Assert.True(File.Exists(TestAppPath), "TestApp non copiato nell'output dei test.");
        await using var agent = Agent(Path.Combine(_work, "Underdome.Shell.exe"));
        var stationId = await StartReadyAsync(agent, 6);
        var server = agent.Services.GetRequiredService<ShellPipeServer>();

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var lines = await RunClientRawAsync(agent, [new ShellHello(Guid.NewGuid(), ShellProtocol.Version, "test"), new GetSnapshot(Guid.NewGuid())], _ => false);
            Assert.DoesNotContain(lines, l => l.StartsWith('{'));
        }

        await WaitAsync(() => Task.FromResult(server.RejectedCount == 2), "due connessioni rifiutate");
        Assert.Equal(2, agent.LogRecords.Count(r => r.Id.Id == 1853));
        await WaitAsync(
            async () => await _server.WithDbAsync(db => db.Alerts.CountAsync(
                a => a.StationId == stationId && a.DetailsJson != null && a.DetailsJson.Contains("pipe-client-rejected"), TestContext.Current.CancellationToken)) == 1,
            "un solo avviso sul server");
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.Equal(1, await _server.WithDbAsync(db => db.Alerts.CountAsync(
            a => a.StationId == stationId && a.DetailsJson != null && a.DetailsJson.Contains("pipe-client-rejected"), TestContext.Current.CancellationToken)));
    }

    /// <summary>Agente con la pipe e la verifica vere; senza supervisione della shell (il client lo avvia il test).</summary>
    private AgentHarness Agent(string shellPath)
    {
        var agent = AgentHarness.ForTestServer(_server, _time, new Dictionary<string, string?>
        {
            ["Agent:Cleanup:PartialCleanupAcknowledged"] = "true",
            ["Agent:Shell:ExecutablePath"] = shellPath,
        }, services =>
        {
            var supervisor = services.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(ShellSupervisor));
            services.Remove(supervisor);
        });
        return agent;
    }

    private async Task<List<JsonElement>> RunClientAsync(AgentHarness agent, ShellMessage[] requests, Func<IReadOnlyList<string>, bool> done)
    {
        var lines = await RunClientRawAsync(agent, requests, done);
        Assert.DoesNotContain(lines, l => l.StartsWith("#ERROR", StringComparison.Ordinal));
        return [.. lines.Where(l => l.StartsWith('{')).Select(l => JsonDocument.Parse(l).RootElement.Clone())];
    }

    /// <summary>Avvia TestApp in modalità <c>pipe-client</c> e attende la condizione o la fine della connessione.</summary>
    private async Task<List<string>> RunClientRawAsync(AgentHarness agent, ShellMessage[] requests, Func<IReadOnlyList<string>, bool> done)
    {
        var id = Guid.NewGuid().ToString("N");
        var requestsFile = Path.Combine(_work, id + ".requests");
        var responsesFile = Path.Combine(_work, id + ".responses");
        await File.WriteAllLinesAsync(
            requestsFile,
            requests.Select(r => JsonSerializer.Serialize(r, JsonSerializerOptions.Web)),
            TestContext.Current.CancellationToken);
        var pipeName = agent.Services.GetRequiredService<IOptions<Underdome.Agent.Configuration.AgentOptions>>().Value.Pipe.Name;
        var start = new ProcessStartInfo(TestAppPath) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "pipe-client", pipeName, requestsFile, responsesFile })
        {
            start.ArgumentList.Add(argument);
        }

        var process = Process.Start(start)!;
        _clients.Add(process);

        // Piano 054: senza supervisore il test fa la sua parte e pubblica il PID del client come shell sorvegliata (la verifica
        // del percorso, della sessione e dell'utente resta quella vera).
        agent.Services.GetRequiredService<SupervisedShellProcess>().Set(process.Id);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            var lines = ReadLines(responsesFile);
            if (done(lines) || lines.Any(l => l.StartsWith('#')))
            {
                return lines;
            }

            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        throw new TimeoutException("Risposte del client della pipe non arrivate.");
    }

    private static List<string> ReadLines(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
            {
                lines.Add(line);
            }

            return lines;
        }
        catch (IOException)
        {
            return [];
        }
    }

    private async Task<Guid> StartReadyAsync(AgentHarness agent, int stationNumber)
    {
        string code;
        using (var scope = _server.Services.CreateScope())
        {
            var admin = scope.ServiceProvider.GetRequiredService<AgentAdminService>();
            code = (await admin.CreateEnrollmentCodeAsync(stationNumber, Actor.System, "test", TestContext.Current.CancellationToken))!.Code;
        }

        Assert.Equal(AgentExitCodes.Success, await agent.EnrollAsync(code));
        var stationId = Guid.Parse((await agent.Journal.GetMetaAsync(JournalMetaKeys.StationId, TestContext.Current.CancellationToken))!);
        await agent.StartAsync();
        await TimerTimeProvider.WaitUntilAsync(() => agent.Link.IsOnline && agent.Boot.IsCompleted, "avvio");
        await WaitAsync(async () => (await agent.State.GetAsync(TestContext.Current.CancellationToken)).State == StationState.Ready, "Pronta");
        await WaitAsync(() => Task.FromResult(agent.Services.GetRequiredService<ShellPipeServer>().IsListening), "pipe in ascolto");
        return stationId;
    }

    private static async Task WaitAsync(Func<Task<bool>> condition, string description)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condizione non raggiunta: " + description);
            }

            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }
}
