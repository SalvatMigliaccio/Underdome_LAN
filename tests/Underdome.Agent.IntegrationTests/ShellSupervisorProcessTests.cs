using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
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
        var tracker = new ClientSessionTracker(new WindowsWtsApi(), time, options, NullLogger<ClientSessionTracker>.Instance);
        var snapshot = new ProcessSnapshot();
        var alerts = new AlertQueue(new AgentClock(time), options, NullLogger<AlertQueue>.Instance);
        using var supervisor = new ShellSupervisor(
            tracker, new CurrentUserProcessLauncher(time), snapshot, new ProcessExitWaiter(), alerts, time, options, NullLogger<ShellSupervisor>.Instance);
        var ct = TestContext.Current.CancellationToken;

        await tracker.StartAsync(ct);
        await supervisor.StartAsync(ct);
        try
        {
            var pid = await WaitForShellAsync(null, TimeSpan.FromSeconds(10));
            for (var i = 0; i < 3; i++)
            {
                using (var process = Process.GetProcessById(pid))
                {
                    process.Kill();
                    await process.WaitForExitAsync(ct);
                }

                var stopwatch = Stopwatch.StartNew();
                var next = await WaitForShellAsync(pid, TimeSpan.FromSeconds(3));
                stopwatch.Stop();

                // AG-08 (Q67): nuovo processo entro 3 s dall'uscita; se fallisce su una macchina lenta va segnalato, non allargato.
                Assert.NotEqual(pid, next);
                Assert.True(stopwatch.Elapsed <= TimeSpan.FromSeconds(3), $"riavvio {i + 1} in {stopwatch.ElapsedMilliseconds} ms");

                // Percorso letto solo con PROCESS_QUERY_LIMITED_INFORMATION e sessione dell'utente corrente.
                Assert.Equal(TestAppPath, snapshot.TryGetImagePath(next), ignoreCase: true);
                pid = next;
            }

            Assert.True(alerts.Count == 0, "DIAG " + alerts.Peek()?.Code + " " + alerts.Count);
        }
        finally
        {
            await supervisor.StopAsync(CancellationToken.None);
            await tracker.StopAsync(CancellationToken.None);
        }

        // Arresto dell'agente: nessuna chiusura forzata della shell.
        Assert.Single(TestApps());
    }

    private static async Task<int> WaitForShellAsync(int? previous, TimeSpan timeout)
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

        throw new TimeoutException($"Nessuna nuova shell entro {timeout.TotalMilliseconds} ms.");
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
