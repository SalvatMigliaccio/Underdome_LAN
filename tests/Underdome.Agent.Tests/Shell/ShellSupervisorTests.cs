using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Agent.Closing;
using Underdome.Agent.Configuration;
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
        public Rig(ClientSession? session = null, AgentSessionMode mode = AgentSessionMode.CurrentUser)
        {
            Kit = new AgentUnit.Kit(AgentUnit.T0, o =>
            {
                o.Shell.ExecutablePath = ShellPath;
                o.SessionMode = mode;
            });
            Sessions = new FakeSessionTracker(session ?? Client);
            Processes = new FakeProcesses(Kit.Time) { DefaultUserSid = (session ?? Client).UserSid };
            Logger = new FakeLogger<ShellSupervisor>();
            Supervisor = new ShellSupervisor(Sessions, Processes, Processes, Processes, Processes, Processes, Supervised, Kit.Alerts, Kit.Time, Kit.OptionsValue, Logger);
        }

        public SupervisedShellProcess Supervised { get; } = new();

        public FakeLogger<ShellSupervisor> Logger { get; }

        public int LogCount(string eventName) => Logger.Collector.GetSnapshot().Count(r => r.Id.Name == eventName);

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

    // Req: AG-04, SC-01 - piano 070, par. 5.2, criterio 5: senza profilo valido la shell non parte; avviso profile-unavailable
    // una volta per sessione del cliente, al posto di shell-start-failed; nuovo tentativo dopo StartRetryDelayMilliseconds.
    [Fact]
    [Trait("Req", "AG-04")]
    [Trait("Req", "SC-01")]
    public async Task ProfileUnavailable_NoStart_OneAlertPerClientSession()
    {
        await using var rig = new Rig(mode: AgentSessionMode.Wts);
        var attempts = 0;
        var unavailable = 1;
        rig.Processes.FailProfile = () =>
        {
            Interlocked.Increment(ref attempts);
            return Volatile.Read(ref unavailable) == 1;
        };

        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Rig.WaitAsync(() => Volatile.Read(ref attempts) == 1 && rig.Time.PendingTimers > 0, "primo tentativo");
        rig.Time.Advance(TimeSpan.FromSeconds(2));
        await Rig.WaitAsync(() => Volatile.Read(ref attempts) == 2 && rig.Time.PendingTimers > 0, "secondo tentativo");

        Assert.Equal(0, rig.Processes.StartCount);
        Assert.Null(rig.Supervisor.CurrentProcessId);
        Assert.Equal(1, rig.Kit.Alerts.Count);
        Assert.Equal("profile-unavailable", rig.Kit.Alerts.Peek()!.Code);
        Assert.Equal(2, rig.LogCount("ShellProfileUnavailable"));
        Assert.Equal(0, rig.LogCount("ShellStartFailed"));

        // Nuova sessione del cliente, profilo ancora assente: un secondo avviso.
        rig.Sessions.Set(Client with { SessionId = 4 });
        rig.Time.Advance(TimeSpan.FromSeconds(2));
        await Rig.WaitAsync(() => Volatile.Read(ref attempts) == 3 && rig.Time.PendingTimers > 0, "tentativo nella nuova sessione");
        Assert.Equal(2, rig.Kit.Alerts.Count);

        // Profilo ripristinato: la shell parte al tentativo successivo, nessun altro avviso.
        Volatile.Write(ref unavailable, 0);
        rig.Time.Advance(TimeSpan.FromSeconds(2));
        await Rig.WaitAsync(() => rig.Supervisor.CurrentProcessId is not null, "shell avviata");
        Assert.Equal(1, rig.Processes.StartCount);
        Assert.Equal(2, rig.Kit.Alerts.Count);
        Assert.DoesNotContain(rig.Logger.Collector.GetSnapshot(), r => r.Id.Name == "ShellStartFailed");
    }

    [Fact]
    [Trait("Req", "AG-08")]
    public async Task EmptyExecutablePath_SupervisionDisabled()
    {
        await using var kit = new AgentUnit.Kit(AgentUnit.T0);
        var processes = new FakeProcesses(kit.Time);
        using var supervisor = new ShellSupervisor(
            new FakeSessionTracker(Client), processes, processes, processes, processes, processes, new SupervisedShellProcess(), kit.Alerts, kit.Time, kit.OptionsValue, NullLogger<ShellSupervisor>.Instance);

        await supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        await supervisor.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, processes.StartCount);
    }

    // Req: SC-01, AG-08, Q67, Q70 - piano 054, par. 5.2, criteri 6 e 8 (Q93).
    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "AG-08")]
    public async Task Wts_FirstCheck_ExistingShellAdopted_NoTermination()
    {
        await using var rig = new Rig(mode: AgentSessionMode.Wts);
        var existing = rig.Processes.AddRunning(ShellPath, Client.SessionId);

        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Rig.WaitAsync(() => rig.Supervised.ProcessId is not null, "shell adottata");

        Assert.Equal(existing, rig.Supervised.ProcessId);
        Assert.Equal(0, rig.Processes.StartCount);
        Assert.Empty(rig.Processes.Terminations);
        Assert.Equal(1, rig.LogCount("ShellAdopted"));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "AG-08")]
    public async Task Wts_AfterExit_ForeignShellsTerminatedAndReplaced_AlertOncePerSession()
    {
        await using var rig = new Rig(mode: AgentSessionMode.Wts);
        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Rig.WaitAsync(() => rig.Supervised.ProcessId is not null, "shell avviata");

        for (var round = 0; round < 2; round++)
        {
            var foreign = rig.Processes.AddRunning(ShellPath, Client.SessionId);
            await rig.ExitShellAsync();
            rig.Time.Advance(TimeSpan.FromMilliseconds(500));
            var expectedStarts = round + 2;
            await Rig.WaitAsync(() => rig.Processes.StartCount == expectedStarts && rig.Supervised.ProcessId is not null, "shell dell'agente");

            Assert.Contains(rig.Processes.Terminations, t => t.Pid == foreign);
            Assert.NotEqual(foreign, rig.Supervised.ProcessId);
            Assert.Equal(rig.Processes.Starts.Last().Pid, rig.Supervised.ProcessId);
        }

        Assert.Equal(2, rig.LogCount("ForeignShellTerminated"));
        Assert.Single(Drain(rig.Kit.Alerts), a => a.Code == "foreign-shell");
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task Wts_NewSession_ForeignShellTerminated_AlertAgain()
    {
        await using var rig = new Rig(mode: AgentSessionMode.Wts);
        rig.Processes.AddRunning(ShellPath, Client.SessionId);
        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Rig.WaitAsync(() => rig.Supervised.ProcessId is not null, "shell adottata");

        var next = Client with { SessionId = 7 };
        var foreign = rig.Processes.AddRunning(ShellPath, next.SessionId);
        rig.Sessions.Set(next);
        await Rig.WaitAsync(() => rig.Processes.StartCount == 1 && rig.Supervised.ProcessId is not null, "shell nella nuova sessione");

        Assert.Contains(rig.Processes.Terminations, t => t.Pid == foreign);
        Assert.Single(Drain(rig.Kit.Alerts), a => a.Code == "foreign-shell");
    }

    [Fact]
    [Trait("Req", "AG-08")]
    public async Task Wts_ForeignShellDoesNotExit_OwnStartedAfterTimeout_RestartMeasured()
    {
        await using var rig = new Rig(mode: AgentSessionMode.Wts);
        rig.Processes.ExitOnTerminate = _ => false;
        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Rig.WaitAsync(() => rig.Supervised.ProcessId is not null, "shell avviata");
        rig.Processes.AddRunning(ShellPath, Client.SessionId);

        await rig.ExitShellAsync();
        rig.Time.Advance(TimeSpan.FromMilliseconds(500));
        await Rig.WaitAsync(() => !rig.Processes.Terminations.IsEmpty && rig.Time.PendingTimers > 0, "attesa dell'uscita dell'estranea");
        rig.Time.Advance(TimeSpan.FromMilliseconds(1999));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(1, rig.Processes.StartCount);

        rig.Time.Advance(TimeSpan.FromMilliseconds(1));
        // Il supervisore pubblica il PID e solo dopo scrive ShellRestarted: si aspetta anche il log (corsa del test, QA M5).
        await Rig.WaitAsync(
            () => rig.Processes.StartCount == 2 && rig.Supervised.ProcessId is not null
                && rig.Logger.Collector.GetSnapshot().Any(r => r.Id.Name == "ShellRestarted"),
            "avvio dopo l'attesa");
        var restarted = Assert.Single(rig.Logger.Collector.GetSnapshot(), r => r.Id.Name == "ShellRestarted");
        Assert.Contains("2500", restarted.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "Q70")]
    public async Task CurrentUser_AfterExit_ShellPresent_AdoptedWithoutTermination()
    {
        await using var rig = new Rig(mode: AgentSessionMode.CurrentUser);
        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Rig.WaitAsync(() => rig.Supervised.ProcessId is not null, "shell avviata");
        var debuggerShell = rig.Processes.AddRunning(ShellPath, Client.SessionId);

        await rig.ExitShellAsync();
        rig.Time.Advance(TimeSpan.FromMilliseconds(500));
        await Rig.WaitAsync(() => rig.Supervised.ProcessId == debuggerShell, "shell adottata");

        Assert.Empty(rig.Processes.Terminations);
        Assert.Equal(1, rig.Processes.StartCount);
        Assert.Empty(Drain(rig.Kit.Alerts));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task PidPublishedOnlyWithOpenHandle_ClearedRightAfterExit()
    {
        await using var rig = new Rig(mode: AgentSessionMode.Wts);
        var changes = new System.Collections.Concurrent.ConcurrentQueue<(int? Pid, int Watches)>();
        rig.Supervised.Changed += (_, pid) => changes.Enqueue((pid, rig.Processes.OpenWatches));

        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await rig.ExitShellAsync();

        // Pubblicato con l'handle aperto; azzerato prima del ritardo di riavvio (il timer e' ancora in attesa).
        Assert.Equal(2, changes.Count);
        Assert.True(changes.First().Pid is not null && changes.First().Watches == 1);
        Assert.Null(changes.Last().Pid);
        Assert.Null(rig.Supervised.ProcessId);
        Assert.Equal(0, rig.Processes.OpenWatches);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task Wts_StartWithoutCreationHandle_NoPublication_TreatedAsExit()
    {
        // Piano 069 (N-3): in Wts la sorveglianza nasce solo dall'handle di creazione; senza handle nessuna riapertura per PID.
        await using var rig = new Rig(mode: AgentSessionMode.Wts);
        var published = 0;
        rig.Supervised.Changed += (_, pid) => Interlocked.Increment(ref published);
        rig.Processes.ReturnShellHandle = false;

        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Rig.WaitAsync(() => rig.Processes.StartCount == 1 && rig.Time.PendingTimers > 0, "uscita considerata");

        Assert.Equal(0, Volatile.Read(ref published));
        Assert.Null(rig.Supervised.ProcessId);
        Assert.Equal(1, rig.LogCount("ShellExited"));
        Assert.DoesNotContain(rig.Processes.Calls, c => c.StartsWith("watch-pid:", StringComparison.Ordinal));
    }

    // Req: SC-01, Q93 - piano 069, par. 5.3, criterio 3: sorveglianza sull'handle di creazione prima della pubblicazione.
    [Theory]
    [Trait("Req", "SC-01")]
    [InlineData(AgentSessionMode.Wts)]
    [InlineData(AgentSessionMode.CurrentUser)]
    public async Task StartedShell_WatchOnCreationHandleBeforePublication_NoPidReopen(AgentSessionMode mode)
    {
        await using var rig = new Rig(mode: mode);
        rig.Supervised.Changed += (_, pid) => rig.Processes.Calls.Enqueue(pid is { } p ? $"set:{p}" : "clear");

        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        // Changed scatta subito dopo la scrittura del PID: si aspetta anche la sua voce (corsa del test).
        await Rig.WaitAsync(() => rig.Processes.Calls.Any(c => c.StartsWith("set:", StringComparison.Ordinal)), "shell avviata e pubblicata");

        var pid = rig.Supervised.ProcessId!.Value;
        Assert.Equal([$"start:{pid}", $"watch-handle:{pid}", $"set:{pid}"], rig.Processes.Calls);
        Assert.DoesNotContain(rig.Processes.Calls, c => c.StartsWith("watch-pid:", StringComparison.Ordinal));
    }

    // Req: SC-01, Q93 - piano 069, par. 5.3, criterio 4: adozione con un solo OpenProcess, verifiche sullo stesso handle.
    [Theory]
    [Trait("Req", "SC-01")]
    [InlineData("path")]
    [InlineData("session")]
    [InlineData("user")]
    [InlineData("not-openable")]
    public async Task Wts_FirstCheck_AdoptionCheckFails_TreatedAsForeign(string failure)
    {
        await using var rig = new Rig(mode: AgentSessionMode.Wts);
        var candidate = rig.Processes.AddRunning(ShellPath, Client.SessionId);
        switch (failure)
        {
            case "path":
                rig.Processes.InspectOverride = _ => (@"C:\Users\Cliente\Underdome.Shell.exe", Client.SessionId, Client.UserSid);
                break;
            case "session":
                rig.Processes.InspectOverride = _ => (ShellPath, Client.SessionId + 1, Client.UserSid);
                break;
            case "user":
                rig.Processes.InspectOverride = _ => (ShellPath, Client.SessionId, "S-1-5-21-9-9-9-500");
                break;
            default:
                rig.Processes.FailOpen = _ => true;
                break;
        }

        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Rig.WaitAsync(() => rig.Processes.StartCount == 1 && rig.Supervised.ProcessId is not null, "shell dell'agente");

        Assert.Equal(1, rig.Processes.OpenCount);
        Assert.Contains(rig.Processes.Terminations, t => t.Pid == candidate);
        Assert.NotEqual(candidate, rig.Supervised.ProcessId);
        Assert.Equal(0, rig.LogCount("ShellAdopted"));
        var rejected = Assert.Single(rig.Logger.Collector.GetSnapshot(), r => r.Id.Name == "ShellAdoptionRejected");
        Assert.Contains(failure, rejected.Message, StringComparison.Ordinal);
        var alerts = Drain(rig.Kit.Alerts);
        Assert.Single(alerts, a => a.Code == "foreign-shell");
        Assert.DoesNotContain(alerts, a => a.Code == "shell-adopted");
    }

    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "AG-04")]
    public async Task Wts_FirstCheck_AllChecksPass_AdoptedWithOneOpen_WatchOnSameHandle_OneAlert()
    {
        await using var rig = new Rig(mode: AgentSessionMode.Wts);
        var candidate = rig.Processes.AddRunning(ShellPath, Client.SessionId);
        rig.Supervised.Changed += (_, pid) => rig.Processes.Calls.Enqueue(pid is { } p ? $"set:{p}" : "clear");

        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Rig.WaitAsync(() => rig.Processes.Calls.Any(c => c.StartsWith("set:", StringComparison.Ordinal)), "shell adottata e pubblicata");

        Assert.Equal(candidate, rig.Supervised.ProcessId);
        Assert.Equal([$"open:{candidate}", $"watch-handle:{candidate}", $"set:{candidate}"], rig.Processes.Calls);
        Assert.Empty(rig.Processes.Terminations);
        Assert.Equal(1, rig.LogCount("ShellAdopted"));
        var alert = Assert.Single(Drain(rig.Kit.Alerts));
        Assert.Equal(AgentAlertType.AgentError, alert.Type);
        Assert.Equal("shell-adopted", alert.Code);
        Assert.False(string.IsNullOrWhiteSpace(alert.Message));
    }

    // Req: AG-04 - piano 069, par. 5.5, criterio 6 (Q113 = A): al piu' un avviso shell-adopted per avvio dell'agente.
    [Fact]
    [Trait("Req", "AG-04")]
    public async Task TwoAdoptionsInSameAgentRun_OneShellAdoptedAlert()
    {
        // CurrentUser: l'adozione vale sempre, quindi la seconda sessione adotta di nuovo la shell presente.
        await using var rig = new Rig(mode: AgentSessionMode.CurrentUser);
        var first = rig.Processes.AddRunning(ShellPath, Client.SessionId);
        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Rig.WaitAsync(() => rig.Supervised.ProcessId == first, "prima adozione");

        var next = Client with { SessionId = 8 };
        var second = rig.Processes.AddRunning(ShellPath, next.SessionId);
        rig.Sessions.Set(next);
        await Rig.WaitAsync(() => rig.Supervised.ProcessId == second, "seconda adozione");

        Assert.Equal(2, rig.LogCount("ShellAdopted"));
        Assert.Equal(0, rig.Processes.StartCount);
        Assert.Single(Drain(rig.Kit.Alerts), a => a.Code == "shell-adopted");
    }

    // Req: AG-08, SC-01 - piano 069, par. 5.4, criterio 5 (N-4): estranea non sorvegliabile comunque terminata.
    [Fact]
    [Trait("Req", "AG-08")]
    [Trait("Req", "SC-01")]
    public async Task Wts_ForeignShellNotWatchable_TerminatedAnyway_ExitSeenInSnapshot()
    {
        await using var rig = new Rig(mode: AgentSessionMode.Wts);
        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Rig.WaitAsync(() => rig.Supervised.ProcessId is not null, "shell avviata");
        var foreign = rig.Processes.AddRunning(ShellPath, Client.SessionId);
        rig.Processes.FailWatch = pid => pid == foreign;

        await rig.ExitShellAsync();
        rig.Time.Advance(TimeSpan.FromMilliseconds(500));

        // Nessuna attesa del tempo massimo: l'uscita si vede subito nell'elenco dei processi.
        await Rig.WaitAsync(() => rig.Processes.StartCount == 2 && rig.Supervised.ProcessId is not null, "shell dell'agente");
        Assert.Contains(rig.Processes.Terminations, t => t.Pid == foreign);
        Assert.False(rig.Processes.IsWaited(foreign));
        var terminated = Assert.Single(rig.Logger.Collector.GetSnapshot(), r => r.Id.Name == "ForeignShellTerminated");
        Assert.Contains("False", terminated.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "AG-08")]
    [Trait("Req", "SC-01")]
    public async Task Wts_ForeignShellNotWatchable_TerminateFails_OwnStartedAfterTimeout()
    {
        await using var rig = new Rig(mode: AgentSessionMode.Wts);
        await rig.Supervisor.StartAsync(TestContext.Current.CancellationToken);
        await Rig.WaitAsync(() => rig.Supervised.ProcessId is not null, "shell avviata");
        var foreign = rig.Processes.AddRunning(ShellPath, Client.SessionId);
        rig.Processes.FailWatch = pid => pid == foreign;
        rig.Processes.TerminateBehavior = pid => pid == foreign ? ProcessTerminateOutcome.AccessDenied : ProcessTerminateOutcome.Terminated;

        await rig.ExitShellAsync();
        rig.Time.Advance(TimeSpan.FromMilliseconds(500));
        await Rig.WaitAsync(() => !rig.Processes.Terminations.IsEmpty && rig.Time.PendingTimers > 0, "attesa dell'uscita dell'estranea");

        // Controllo dell'elenco ogni 100 ms fino a ForeignShellExitTimeoutMilliseconds (2000).
        for (var elapsed = 0; elapsed < 1900; elapsed += 100)
        {
            rig.Time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        rig.Time.Advance(TimeSpan.FromMilliseconds(99));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(1, rig.Processes.StartCount);

        rig.Time.Advance(TimeSpan.FromMilliseconds(1));
        await Rig.WaitAsync(() => rig.Processes.StartCount == 2 && rig.Supervised.ProcessId is not null, "avvio dopo l'attesa");
        Assert.Contains(rig.Processes.Terminations, t => t.Pid == foreign);
        Assert.Equal(1, rig.LogCount("ProcessTerminateFailed"));
        Assert.Equal(0, rig.LogCount("ForeignShellTerminated"));
    }

    private static List<Underdome.Contracts.Agents.AgentAlert> Drain(Underdome.Agent.Connection.AlertQueue queue)
    {
        var alerts = new List<Underdome.Contracts.Agents.AgentAlert>();
        while (queue.Peek() is { } alert)
        {
            alerts.Add(alert);
            queue.Remove(alert);
        }

        return alerts;
    }
}
