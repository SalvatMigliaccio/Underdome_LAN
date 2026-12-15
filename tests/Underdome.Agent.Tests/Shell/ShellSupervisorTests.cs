using Microsoft.Extensions.Logging.Abstractions;
using Underdome.Agent.Session;
using Underdome.Agent.Shell;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;
using Underdome.Server.Tests.Support;

namespace Underdome.Agent.Tests.Shell;

// Req: AG-08, AG-04, AG-06 - piano 040, criteri 3, 4, 5, 6 (processi e sessioni finti, orologio finto).
public sealed class ShellSupervisorTests
{
    private const string ShellPath = @"C:\Program Files\Underdome\Shell\Underdome.Shell.exe";
    private static readonly ClientSession Client = new(3, "S-1-5-21-1-2-3-1001", "Cliente");

    private sealed class Rig : IAsyncDisposable
    {
        public Rig(ClientSession? session = null)
        {
            Kit = new AgentUnit.Kit(AgentUnit.T0, o => o.Shell.ExecutablePath = ShellPath);
            Sessions = new FakeSessionTracker(session ?? Client);
            Processes = new FakeProcesses(Kit.Time);
            Supervisor = new ShellSupervisor(Sessions, Processes, Processes, Processes, Kit.Alerts, Kit.Time, Kit.OptionsValue, NullLogger<ShellSupervisor>.Instance);
        }

        public AgentUnit.Kit Kit { get; }

        public FakeSessionTracker Sessions { get; }

        public FakeProcesses Processes { get; }

        public ShellSupervisor Supervisor { get; }

        public TimerTimeProvider Time => Kit.Time;

        public async ValueTask DisposeAsync()
        {
            await Supervisor.StopAsync(CancellationToken.None);
            Supervisor.Dispose();
            await Kit.DisposeAsync();
        }

        public static Task WaitAsync(Func<bool> condition, string description) => TimerTimeProvider.WaitUntilAsync(condition, description);

        /// <summary>Fa uscire la shell seguita e aspetta che il supervisore metta il timer del riavvio.</summary>
        public async Task ExitShellAsync()
        {
            await WaitAsync(() => Supervisor.CurrentProcessId is not null, "shell seguita");
            Processes.Exit(Supervisor.CurrentProcessId!.Value);
            await WaitAsync(() => Supervisor.CurrentProcessId is null && Time.PendingTimers > 0, "timer del riavvio");
        }
    }

    [Fact]
    [Trait("Req", "AG-08")]
    public async Task Start_NoShellRunning_StartsOne()
    {
        await using var rig = new Rig();

        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Rig.WaitAsync(() => rig.Supervisor.CurrentProcessId is not null, "shell avviata");

        Assert.Equal(1, rig.Processes.StartCount);
    }

    [Fact]
    [Trait("Req", "AG-08")]
    [Trait("Req", "AG-06")]
    public async Task Start_ShellAlreadyRunningInSession_AdoptedNoDuplicate()
    {
        await using var rig = new Rig();
        var existing = rig.Processes.AddRunning(ShellPath, Client.SessionId);
        rig.Processes.AddRunning(ShellPath, Client.SessionId + 1); // stessa shell in un'altra sessione: non conta

        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Rig.WaitAsync(() => rig.Supervisor.CurrentProcessId is not null, "shell adottata");

        Assert.Equal(existing, rig.Supervisor.CurrentProcessId);
        Assert.Equal(0, rig.Processes.StartCount);
    }

    [Fact]
    [Trait("Req", "AG-08")]
    public async Task Exit_RestartsAfter500Milliseconds()
    {
        await using var rig = new Rig();
        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await rig.ExitShellAsync();
        var exitedAt = rig.Time.GetUtcNow();

        rig.Time.Advance(TimeSpan.FromMilliseconds(499));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(1, rig.Processes.StartCount);

        rig.Time.Advance(TimeSpan.FromMilliseconds(1));
        await Rig.WaitAsync(() => rig.Processes.StartCount == 2, "riavvio");
        Assert.Equal(exitedAt.AddMilliseconds(500), rig.Processes.Starts.Last().At);
    }

    [Fact]
    [Trait("Req", "AG-04")]
    [Trait("Req", "AG-08")]
    public async Task SevenExitsInFortySeconds_OneCrashLoopAlertSevenRestarts()
    {
        await using var rig = new Rig();
        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);

        for (var i = 0; i < 7; i++)
        {
            await rig.ExitShellAsync();
            rig.Time.Advance(TimeSpan.FromSeconds(5));
            var expected = i + 2;
            await Rig.WaitAsync(() => rig.Processes.StartCount == expected, $"riavvio {i + 1}");
        }

        Assert.Equal(8, rig.Processes.StartCount); // primo avvio + 7 riavvii
        Assert.Equal(1, rig.Kit.Alerts.Count);
        var alert = rig.Kit.Alerts.Peek()!;
        Assert.Equal(AgentAlertType.AgentError, alert.Type);
        Assert.Equal("shell-crash-loop", alert.Code);
        Assert.True(rig.Time.GetUtcNow() - AgentUnit.T0 <= TimeSpan.FromSeconds(40));
    }

    [Fact]
    [Trait("Req", "AG-08")]
    public async Task CrashLoop_RestartDelayStaysUnderThreeSeconds()
    {
        await using var rig = new Rig();
        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        var gaps = new List<TimeSpan>();
        for (var i = 0; i < 7; i++)
        {
            await rig.ExitShellAsync();
            var exitedAt = rig.Time.GetUtcNow();
            var expected = i + 2;
            while (rig.Processes.StartCount < expected)
            {
                rig.Time.Advance(TimeSpan.FromMilliseconds(100));
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }

            gaps.Add(rig.Processes.Starts.Last().At - exitedAt);
        }

        // 500 ms finche' non c'e' il ciclo di crash, poi 2000 ms: sempre sotto i 3 s (AG-08).
        Assert.Equal(TimeSpan.FromMilliseconds(500), gaps[0]);
        Assert.Equal(TimeSpan.FromMilliseconds(2000), gaps[^1]);
        Assert.All(gaps, gap => Assert.True(gap < TimeSpan.FromSeconds(3)));
    }

    [Fact]
    [Trait("Req", "AG-08")]
    public async Task SessionEnds_NoRestart_NewSessionStartsShell()
    {
        await using var rig = new Rig();
        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Rig.WaitAsync(() => rig.Supervisor.CurrentProcessId is not null, "shell avviata");
        var first = rig.Supervisor.CurrentProcessId!.Value;

        // Logout: la sessione sparisce, poi la shell esce.
        rig.Sessions.Set(null);
        await Rig.WaitAsync(() => rig.Supervisor.CurrentProcessId is null, "sessione chiusa");
        rig.Processes.Exit(first);
        rig.Time.Advance(TimeSpan.FromSeconds(10));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(1, rig.Processes.StartCount);

        rig.Sessions.Set(Client with { SessionId = 4 });
        await Rig.WaitAsync(() => rig.Processes.StartCount == 2, "shell nella nuova sessione");
    }

    [Fact]
    [Trait("Req", "AG-08")]
    public async Task Stop_NoRestartAndShellNotKilled()
    {
        await using var rig = new Rig();
        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Rig.WaitAsync(() => rig.Supervisor.CurrentProcessId is not null, "shell avviata");
        var pid = rig.Supervisor.CurrentProcessId!.Value;

        await rig.Supervisor.StopAsync(TestContext.Current.CancellationToken);
        rig.Processes.Exit(pid);
        rig.Time.Advance(TimeSpan.FromSeconds(10));
        await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.Equal(1, rig.Processes.StartCount);
    }

    [Fact]
    [Trait("Req", "AG-04")]
    public async Task StartFails_OneAlertAndRetryAfterTwoSeconds()
    {
        await using var rig = new Rig();
        var failures = 2;
        rig.Processes.FailStart = () => Interlocked.Decrement(ref failures) >= 0;

        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Rig.WaitAsync(() => rig.Time.PendingTimers > 0, "attesa dopo il primo fallimento");
        rig.Time.Advance(TimeSpan.FromSeconds(2));
        await Rig.WaitAsync(() => Volatile.Read(ref failures) == 0 && rig.Time.PendingTimers > 0, "attesa dopo il secondo fallimento");
        rig.Time.Advance(TimeSpan.FromSeconds(2));
        await Rig.WaitAsync(() => rig.Processes.StartCount == 1, "avvio riuscito");

        Assert.Equal(1, rig.Kit.Alerts.Count);
        Assert.Equal("shell-start-failed", rig.Kit.Alerts.Peek()!.Code);
    }

    [Fact]
    [Trait("Req", "AG-08")]
    public async Task EmptyExecutablePath_SupervisionDisabled()
    {
        await using var kit = new AgentUnit.Kit(AgentUnit.T0);
        var processes = new FakeProcesses(kit.Time);
        using var supervisor = new ShellSupervisor(new FakeSessionTracker(Client), processes, processes, processes, kit.Alerts, kit.Time, kit.OptionsValue, NullLogger<ShellSupervisor>.Instance);

        await supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        await supervisor.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, processes.StartCount);
    }
}
