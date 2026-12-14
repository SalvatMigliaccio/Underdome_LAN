using System.Diagnostics;
using System.Text;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Commands;
using Underdome.Server.Tests.Support;
using Underdome.Server.Tls;
using Underdome.Tools.FakeAgent;

namespace Underdome.Server.Tests.Agents;

// Req: SC-13, NF-09, AG-03
// Verifica indipendente qa-engineer del Piano 021, criteri 1 e 5: il vero eseguibile tools/Underdome.FakeAgent
// (Program.cs) contro un server Kestrel HTTPS reale con la CA generata (--ca), in modalita' --no-interactive.
// Prima esecuzione con --code + --token-file (salva il token cifrato DPAPI), seconda solo con --token-file;
// entrambe terminano con exit code 0 su Shutdown dal server, senza mai leggere da stdin (lasciato aperto).
public sealed class QaFakeAgentProcessTests : IAsyncLifetime
{
    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(60);
    private static readonly Actor Operator = Actor.Operator(Guid.Parse("22222222-2222-7222-8222-222222222222"));

    private readonly UnderdomeServerFactory _factory = new UnderdomeServerFactory(Environments.Production)
        .WithSettings(new Dictionary<string, string?> { ["Kestrel:Endpoints:Https:Url"] = "https://127.0.0.1:0" });

    private readonly TempDirectory _temp = new("qa-fake-agent-process");
    private Uri _address = null!;
    private string _rootCertificatePath = null!;

    public ValueTask InitializeAsync()
    {
        _factory.UseKestrel();
        _factory.StartServer();

        var addresses = _factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
        _address = new Uri(Assert.Single(addresses));
        _rootCertificatePath = Path.Combine(_factory.DataDirectory, "certs", ServerCertificateProvider.RootCertificateFileName);
        Assert.True(File.Exists(_rootCertificatePath));
        return ValueTask.CompletedTask;
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-09")]
    [Trait("Req", "AG-03")]
    public async Task FakeAgentExe_CodeThenTokenFileNoInteractive_RunsAndExitsZeroOnShutdownWithoutLeakingToken()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("DPAPI CurrentUser disponibile solo su Windows.");
        }

        var dll = LocateFakeAgentDll();
        var ct = TestContext.Current.CancellationToken;
        var tracker = _factory.Services.GetRequiredService<StationPresenceTracker>();
        var tokenPath = Path.Combine(_temp.Path, "dev", "station-9.dpapi");
        var code = await FakeAgent.CreateCodeAsync(_factory, 9);

        // 1. Prima esecuzione: --code + --token-file, --no-interactive.
        string token;
        Guid stationId;
        var run1Start = DateTimeOffset.UtcNow;
        await using (var run1 = AgentProcess.Start(dll, CommonArgs(tokenPath, "--code", code)))
        {
            stationId = await WaitForStationOnlineReadyAsync(run1, 9, tracker, run1Start, ct);

            Assert.True(File.Exists(tokenPath));
            token = DevTokenStore.Load(tokenPath);
            Assert.False(string.IsNullOrWhiteSpace(token));
            var raw = await File.ReadAllBytesAsync(tokenPath, ct);
            Assert.Equal(-1, raw.AsSpan().IndexOf(Encoding.UTF8.GetBytes(token)));
            Assert.Equal(-1, raw.AsSpan().IndexOf(Encoding.Unicode.GetBytes(token)));

            await IssueShutdownAsync(stationId, ct);
            var exit1 = await run1.WaitForExitAsync(ProcessTimeout, ct);

            Assert.True(exit1 == 0, $"Exit code {exit1}.\n{run1.Dump()}");
            Assert.Contains("Token salvato cifrato (DPAPI CurrentUser)", run1.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("[SPEGNIMENTO SIMULATO]", run1.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("Agente simulato chiuso.", run1.StandardOutput, StringComparison.Ordinal);
            Assert.DoesNotContain(code, run1.StandardOutput, StringComparison.Ordinal);
            Assert.DoesNotContain(token, run1.StandardOutput + run1.StandardError, StringComparison.Ordinal);
        }

        // 2. Seconda esecuzione: solo --token-file (nessun nuovo codice), --no-interactive.
        var run2Start = DateTimeOffset.UtcNow;
        await using (var run2 = AgentProcess.Start(dll, CommonArgs(tokenPath)))
        {
            Assert.Equal(stationId, await WaitForStationOnlineReadyAsync(run2, 9, tracker, run2Start, ct));

            await IssueShutdownAsync(stationId, ct);
            var exit2 = await run2.WaitForExitAsync(ProcessTimeout, ct);

            Assert.True(exit2 == 0, $"Exit code {exit2}.\n{run2.Dump()}");
            Assert.Contains("Token caricato da archivio cifrato DPAPI CurrentUser", run2.StandardOutput, StringComparison.Ordinal);
            Assert.DoesNotContain("Registrata come postazione", run2.StandardOutput, StringComparison.Ordinal);
            Assert.DoesNotContain(token, run2.StandardOutput + run2.StandardError, StringComparison.Ordinal);
        }

        // Il token non compare mai nei log del server (SC-13).
        Assert.All(_factory.Logs.GetSnapshot(), r =>
            Assert.DoesNotContain(token, $"{r.Message} {r.StructuredState}", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-09")]
    public async Task FakeAgentExe_MissingTokenFileOrInvalidArgs_ExitsWithErrorWithoutWaitingOnStdin()
    {
        var dll = LocateFakeAgentDll();
        var ct = TestContext.Current.CancellationToken;

        // --token-file inesistente senza --code: exit 1 con messaggio chiaro, stdin aperto ma mai letto.
        var missing = Path.Combine(_temp.Path, "missing", "station-4.dpapi");
        await using (var run = AgentProcess.Start(dll, CommonArgs(missing)))
        {
            var exit = await run.WaitForExitAsync(ProcessTimeout, ct);
            Assert.True(exit == 1, $"Exit code {exit}.\n{run.Dump()}");
            Assert.Contains("File token non trovato", run.StandardError, StringComparison.Ordinal);
            Assert.False(File.Exists(missing));
        }

        // Server non HTTPS: argomenti rifiutati con exit 64 (uso), nessuna connessione.
        await using (var run = AgentProcess.Start(dll, ["--server", "http://127.0.0.1:5080", "--token-file", missing, "--no-interactive"]))
        {
            var exit = await run.WaitForExitAsync(ProcessTimeout, ct);
            Assert.True(exit == 64, $"Exit code {exit}.\n{run.Dump()}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        _temp.Dispose();
    }

    private string[] CommonArgs(string tokenPath, params string[] extra) =>
    [
        "--server", _address.ToString().TrimEnd('/'),
        "--mac", "02-00-00-00-00-09",
        "--ca", _rootCertificatePath,
        "--token-file", tokenPath,
        "--no-interactive",
        .. extra,
    ];

    private async Task<Guid> WaitForStationOnlineReadyAsync(
        AgentProcess process,
        int stationNumber,
        StationPresenceTracker tracker,
        DateTimeOffset startedAfter,
        CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + ProcessTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            Assert.False(process.HasExited, $"FakeAgent terminato prima di collegarsi.\n{process.Dump()}");

            var station = await _factory.WithDbAsync(db => db.Stations.AsNoTracking()
                .Where(s => s.Number == stationNumber)
                .Select(s => new { s.Id, s.CurrentState })
                .SingleOrDefaultAsync(ct));
            if (station is not null && station.CurrentState == StationState.Ready)
            {
                var presence = tracker.Get(station.Id);
                if (presence.LastMessageAt > startedAfter
                    && presence.LastStatus?.State == StationState.Ready
                    && process.StandardOutput.Contains("Catalogo v", StringComparison.Ordinal))
                {
                    return station.Id;
                }
            }

            await Task.Delay(100, ct);
        }

        Assert.Fail($"La postazione {stationNumber} non e' arrivata online in Ready entro il timeout.\n{process.Dump()}");
        return Guid.Empty;
    }

    private async Task IssueShutdownAsync(Guid stationId, CancellationToken ct)
    {
        using var scope = _factory.Services.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
        var issued = await commands.IssueAsync(stationId, CommandType.Shutdown, null, Operator, ct);
        Assert.True(issued.IsIssued, $"Shutdown non emesso: {issued.Outcome} {issued.Reason}");
    }

    private static string LocateFakeAgentDll()
    {
        var baseDir = AppContext.BaseDirectory;
        var configuration = baseDir.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
            ? "Release"
            : "Debug";

        var dir = new DirectoryInfo(baseDir);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Underdome.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var dll = Path.Combine(dir.FullName, "tools", "Underdome.FakeAgent", "bin", configuration, "net10.0", "Underdome.FakeAgent.dll");
        if (!File.Exists(dll))
        {
            Assert.Skip($"Eseguibile FakeAgent non compilato ({dll}): compilare Underdome.sln.");
        }

        return dll;
    }

    /// <summary>Processo FakeAgent con stdin rediretto e lasciato aperto (mai scritto) e output catturato.</summary>
    private sealed class AgentProcess : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly StringBuilder _stdout = new();
        private readonly StringBuilder _stderr = new();

        private AgentProcess(Process process)
        {
            _process = process;
        }

        public bool HasExited => _process.HasExited;

        public string StandardOutput
        {
            get
            {
                lock (_stdout)
                {
                    return _stdout.ToString();
                }
            }
        }

        public string StandardError
        {
            get
            {
                lock (_stderr)
                {
                    return _stderr.ToString();
                }
            }
        }

        public static AgentProcess Start(string dll, IEnumerable<string> args)
        {
            var psi = new ProcessStartInfo("dotnet")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.ArgumentList.Add(dll);
            foreach (var arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            var process = new Process { StartInfo = psi };
            var wrapper = new AgentProcess(process);
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    lock (wrapper._stdout)
                    {
                        wrapper._stdout.AppendLine(e.Data);
                    }
                }
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    lock (wrapper._stderr)
                    {
                        wrapper._stderr.AppendLine(e.Data);
                    }
                }
            };

            Assert.True(process.Start());
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            return wrapper;
        }

        public async Task<int> WaitForExitAsync(TimeSpan timeout, CancellationToken ct)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            try
            {
                await _process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Assert.Fail($"FakeAgent non terminato entro {timeout.TotalSeconds} s.\n{Dump()}");
            }

            // Garantisce lo svuotamento degli handler asincroni di stdout/stderr.
            _process.WaitForExit();
            return _process.ExitCode;
        }

        public string Dump() => $"--- stdout ---\n{StandardOutput}\n--- stderr ---\n{StandardError}";

        public ValueTask DisposeAsync()
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                    _process.WaitForExit(5000);
                }
            }
            catch (InvalidOperationException)
            {
                // Processo gia' terminato.
            }

            _process.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
