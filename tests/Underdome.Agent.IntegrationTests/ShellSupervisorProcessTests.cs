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
                CrashLoopThreshold = 5,
                CrashLoopWindowSeconds = 60,
                CrashLoopDelayMilliseconds = 2000,
                StartRetryDelayMilliseconds = 2000,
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
            tracker, new CurrentUserProcessLauncher(time), snapshot, new ProcessExitWaiter(), alerts, time, options, new FakeLogger<ShellSupervisor>(logs));
        var ct = TestContext.Current.CancellationToken;

        await tracker.StartAsync(ct);
        await supervisor.StartAsync(ct);
        try
        {
            // Riscaldamento, fuori dalla misura: primo avvio e un primo riavvio. Sul PC di sviluppo Windows nega a volte
            // (Win32 5, ~1 esecuzione su 3, anche senza carico) i primi CreateProcess del TestApp lanciati dal processo
            // dei test; il supervisore reagisce come da piano (Error, shell-start-failed, nuovo tentativo dopo 2 s), ma
            // quella e' una condizione dell'ambiente, non il tempo di riavvio di AG-08 (vedi piano 040, Stato).
            var pid = await WaitForShellAsync(null, TimeSpan.FromSeconds(10), logs);
            pid = await KillAndWaitForNextAsync(pid, TimeSpan.FromSeconds(10), logs, ct);
            // Il nuovo processo compare prima che il supervisore registri il riavvio: si aspetta la voce di registro.
            await WaitUntilAsync(() => RestartTimes(logs).Count >= 1);
            var alertsBefore = alerts.Count;
            var restartsBefore = RestartTimes(logs).Count;
            Assert.Equal(1, restartsBefore);

            for (var i = 0; i < 3; i++)
            {
                var stopwatch = Stopwatch.StartNew();
                var next = await KillAndWaitForNextAsync(pid, TimeSpan.FromSeconds(3), logs, ct, stopwatch);
                stopwatch.Stop();

                // AG-08 (Q67): nuovo processo entro 3 s dall'uscita; se fallisce su una macchina lenta va segnalato, non allargato.
                Assert.NotEqual(pid, next);
                Assert.True(stopwatch.Elapsed <= TimeSpan.FromSeconds(3), $"riavvio {i + 1} in {stopwatch.ElapsedMilliseconds} ms: " + Describe(logs));

                // Percorso letto solo con PROCESS_QUERY_LIMITED_INFORMATION e sessione dell'utente corrente.
                Assert.Equal(TestAppPath, snapshot.TryGetImagePath(next), ignoreCase: true);
                pid = next;
            }

            // Nella parte misurata: nessun avviso (ne' shell-start-failed ne' shell-crash-loop) e tre riavvii registrati
            // dal supervisore, ciascuno entro 3000 ms dall'uscita (la misura che sul PC pilota finisce nel registro eventi).
            Assert.True(alerts.Count == alertsBefore, $"avviso inatteso {alerts.Peek()?.Code}: " + Describe(logs));
            await WaitUntilAsync(() => RestartTimes(logs).Count >= restartsBefore + 3);
            var measured = RestartTimes(logs).Skip(restartsBefore).ToList();
            Assert.Equal(3, measured.Count);
            Assert.All(measured, ms => Assert.InRange(ms, 0, 3000));
        }
        finally
        {
            await supervisor.StopAsync(CancellationToken.None);
            await tracker.StopAsync(CancellationToken.None);
        }

        // Arresto dell'agente: nessuna chiusura forzata della shell.
        Assert.Single(TestApps());
    }

    private static async Task<int> KillAndWaitForNextAsync(
        int pid, TimeSpan timeout, FakeLogCollector logs, CancellationToken ct, Stopwatch? afterExit = null)
    {
        using (var process = Process.GetProcessById(pid))
        {
            process.Kill();
            await process.WaitForExitAsync(ct);
        }

        // Il cronometro di AG-08 parte all'uscita del processo.
        afterExit?.Restart();
        return await WaitForShellAsync(pid, timeout, logs);
    }

    // Millisecondi tra uscita e nuovo avvio registrati dal supervisore (EventId 1754 ShellRestarted).
    private static List<long> RestartTimes(FakeLogCollector logs) =>
        [.. logs.GetSnapshot()
            .Where(r => r.Id.Name == "ShellRestarted")
            .Select(r => Convert.ToInt64(r.StructuredState!.Single(kv => kv.Key == "ElapsedMs").Value, CultureInfo.InvariantCulture))];

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = Stopwatch.StartNew();
        while (!condition() && deadline.Elapsed < TimeSpan.FromSeconds(5))
        {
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
