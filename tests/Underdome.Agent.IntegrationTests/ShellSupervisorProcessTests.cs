using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Connection;
using Underdome.Agent.Launching;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Processes;
using Underdome.Agent.Session;
using Underdome.Agent.Shell;

namespace Underdome.Agent.IntegrationTests;

// Req: AG-08, SC-01, AG-11 - piano 040, criterio 4: processo reale (Underdome.Agent.TestApp) in modalita' CurrentUser,
// cronometro reale. Nessun CreateProcessAsUser e nessun SYSTEM sul PC di sviluppo (Q70).
[Collection(TestAppProcessesGroup.Name)]
public sealed class ShellSupervisorProcessTests : IAsyncLifetime
{
    private static readonly string TestAppPath = Path.Combine(AppContext.BaseDirectory, "Underdome.Agent.TestApp.exe");

    // Piano 040, criterio 4: tre riavvii misurati. Un ciclo in cui Windows nega CreateProcess non e' una misura valida e si
    // ripete; oltre MaxCycles il test fallisce (ambiente da indagare, non tolleranza sul tempo).
    private const int RequiredMeasurements = 3;
    private const int MaxCycles = 8;

    public ValueTask InitializeAsync()
    {
        KillTestApps();
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        KillTestApps();
        return ValueTask.CompletedTask;
    }

    [Fact]
    [Trait("Req", "AG-08")]
    public async Task RealShellKilledThreeTimes_NewProcessWithinThreeSecondsEachTime()
    {
        Assert.True(File.Exists(TestAppPath), "TestApp non copiato nell'output dei test.");
        var options = Options.Create(new AgentOptions
        {
            SessionMode = AgentSessionMode.CurrentUser,
            Shell =
            {
                ExecutablePath = TestAppPath,
                RestartDelayMilliseconds = 500,
                CrashLoopThreshold = 10, // > MaxCycles: il ciclo di crash e' coperto da ShellSupervisorTests
                CrashLoopWindowSeconds = 60,
                CrashLoopDelayMilliseconds = 2000,
                StartRetryDelayMilliseconds = 2000,
                ForeignShellExitTimeoutMilliseconds = 2000,
            },
            Session = { PollIntervalMilliseconds = 1000 },
            Alerts = { MaxQueuedOffline = 50 },
        });
        var time = TimeProvider.System;
        var logs = new FakeLogCollector();
        var tracker = new ClientSessionTracker(new WindowsWtsApi(), time, options, new FakeLogger<ClientSessionTracker>(logs));
        var snapshot = new ProcessSnapshot();
        var alerts = new AlertQueue(new AgentClock(time), options, NullLogger<AlertQueue>.Instance);
        using var supervisor = new ShellSupervisor(
            tracker,
            new CurrentUserProcessLauncher(time),
            snapshot,
            new ProcessExitWaiter(),
            new Underdome.Agent.Closing.NativeProcessTerminator(),
            new NativeProcessInspector(),
            new SupervisedShellProcess(),
            alerts,
            time,
            options,
            new FakeLogger<ShellSupervisor>(logs));
        var ct = TestContext.Current.CancellationToken;

        await tracker.StartAsync(ct);
        await supervisor.StartAsync(ct);
        try
        {
            var pid = await WaitForShellAsync(null, TimeSpan.FromSeconds(10), logs);
            var valid = 0;
            var cycle = 0;
            for (; valid < RequiredMeasurements; cycle++)
            {
                Assert.True(cycle < MaxCycles, $"meno di {RequiredMeasurements} misure valide in {MaxCycles} cicli: " + Describe(logs));
                var failuresBefore = Count(logs, "ShellStartFailed");
                var restartsBefore = Count(logs, "ShellRestarted");
                using (var process = Process.GetProcessById(pid))
                {
                    process.Kill();
                    await process.WaitForExitAsync(ct);
                }

                // Il cronometro di AG-08 parte all'uscita del processo.
                var stopwatch = Stopwatch.StartNew();
                var next = await WaitForShellAsync(pid, TimeSpan.FromSeconds(10), logs);
                stopwatch.Stop();
                Assert.NotEqual(pid, next);

                // Percorso letto solo con PROCESS_QUERY_LIMITED_INFORMATION e sessione dell'utente corrente.
                Assert.Equal(TestAppPath, snapshot.TryGetImagePath(next), ignoreCase: true);
                pid = next;

                // Il nuovo processo compare prima che il supervisore registri il riavvio: si aspetta la voce di registro.
                await WaitUntilAsync(() => Count(logs, "ShellRestarted") > restartsBefore, logs, "riavvio registrato");
                if (Count(logs, "ShellStartFailed") > failuresBefore)
                {
                    // CreateProcess negato da Windows durante il ciclo (Win32 5 sul PC di sviluppo): misura non valida,
                    // si ripete. Il comportamento del supervisore in questo caso (Error, un avviso, nuovo tentativo) e'
                    // coperto da ShellSupervisorTests; qui si misura solo il riavvio di AG-08.
                    continue;
                }

                // AG-08 (Q67): nuovo processo entro 3 s dall'uscita; se fallisce su una macchina lenta va segnalato, non allargato.
                Assert.True(stopwatch.Elapsed <= TimeSpan.FromSeconds(3), $"riavvio {valid + 1} in {stopwatch.ElapsedMilliseconds} ms: " + Describe(logs));
                Assert.InRange(LastRestartMilliseconds(logs), 0, 3000);
                valid++;
            }

            TestContext.Current.TestOutputHelper?.WriteLine(
                $"AG-08: {valid} riavvii misurati in {cycle} cicli; avvii negati da Windows: {Count(logs, "ShellStartFailed")}; " +
                $"ms registrati: {string.Join(", ", RestartMilliseconds(logs))}");

            // Nessun ciclo di crash; gli unici avvisi ammessi sono quelli degli avvii negati dal sistema, uno per episodio.
            var codes = DrainAlertCodes(alerts);
            Assert.All(codes, code => Assert.Equal("shell-start-failed", code));
            Assert.True(codes.Count <= Count(logs, "ShellStartFailed"), "avvisi senza un avvio fallito: " + Describe(logs));
        }
        finally
        {
            await supervisor.StopAsync(CancellationToken.None);
            await tracker.StopAsync(CancellationToken.None);
        }

        // Arresto dell'agente: nessuna chiusura forzata della shell.
        Assert.Single(TestApps());
    }

    private static int Count(FakeLogCollector logs, string eventName) =>
        logs.GetSnapshot().Count(r => r.Id.Name == eventName);

    // Millisecondi tra uscita e nuovo avvio registrati dal supervisore (EventId 1754 ShellRestarted, la misura che sul
    // PC pilota finisce nel registro eventi).
    private static long LastRestartMilliseconds(FakeLogCollector logs) => RestartMilliseconds(logs).Last();

    private static IEnumerable<long> RestartMilliseconds(FakeLogCollector logs) =>
        logs.GetSnapshot()
            .Where(r => r.Id.Name == "ShellRestarted")
            .Select(r => Convert.ToInt64(r.StructuredState!.Single(kv => kv.Key == "ElapsedMs").Value, CultureInfo.InvariantCulture));

    private static List<string?> DrainAlertCodes(AlertQueue alerts)
    {
        var codes = new List<string?>();
        while (alerts.Peek() is { } alert)
        {
            codes.Add(alert.Code);
            alerts.Remove(alert);
        }

        return codes;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, FakeLogCollector logs, string description)
    {
        var deadline = Stopwatch.StartNew();
        while (!condition())
        {
            if (deadline.Elapsed > TimeSpan.FromSeconds(5))
            {
                throw new TimeoutException($"Condizione non raggiunta: {description}: " + Describe(logs));
            }

            await Task.Delay(20);
        }
    }

    // Log del supervisore e del tracker nel messaggio di un'asserzione fallita (codice dell'avviso, tempi registrati).
    private static string Describe(FakeLogCollector logs) =>
        string.Join(" | ", logs.GetSnapshot().Select(r =>
            $"{r.Timestamp:HH:mm:ss.fff} {r.Id.Name}: {r.Message}{(r.Exception is null ? string.Empty : " [" + r.Exception.GetBaseException().Message + "]")}"));

    private static async Task<int> WaitForShellAsync(int? previous, TimeSpan timeout, FakeLogCollector logs)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < timeout)
        {
            var found = TestApps().Where(id => id != previous).ToList();
            if (found.Count == 1)
            {
                return found[0];
            }

            await Task.Delay(20);
        }

        throw new TimeoutException($"Nessuna nuova shell entro {timeout.TotalMilliseconds} ms: " + Describe(logs));
    }

    private static List<int> TestApps()
    {
        var ids = new List<int>();
        foreach (var process in Process.GetProcessesByName("Underdome.Agent.TestApp"))
        {
            using (process)
            {
                if (!process.HasExited)
                {
                    ids.Add(process.Id);
                }
            }
        }

        return ids;
    }

    private static void KillTestApps()
    {
        foreach (var process in Process.GetProcessesByName("Underdome.Agent.TestApp"))
        {
            using (process)
            {
                try
                {
                    process.Kill();
                    process.WaitForExit(5000);
                }
                catch (InvalidOperationException)
                {
                    // Gia' uscito.
                }
            }
        }
    }
}
