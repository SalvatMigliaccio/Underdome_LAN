using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Underdome.Agent.Closing;
using Underdome.Agent.Configuration;
using Underdome.Agent.Launching;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Power;
using Underdome.Agent.Shell;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Support;

/// <summary>Shell finta per la chiusura (piano 045): registra i messaggi e, se impostato, risponde a <c>closeWindows</c>.</summary>
internal sealed class ScriptedShellNotifier : IShellNotifier
{
    public bool IsShellConnected { get; set; } = true;

    public ConcurrentQueue<ShellMessage> Sent { get; } = new();

    /// <summary>Chiamato quando arriva <c>closeWindows</c> (es. il processo esce e la shell conferma).</summary>
    public Action<CloseWindows>? OnCloseWindows { get; set; }

    public IEnumerable<CloseWindows> CloseRequests => Sent.OfType<CloseWindows>();

    public void StateChanged(StationState state, Guid? sessionId)
    {
    }

    public void AccessRequestChanged(AccessRequestStatus status)
    {
    }

    public bool ShowMessage(ShowMessage message) => Send(message);

    public void SessionTickRequested()
    {
    }

    public bool Send(ShellMessage message)
    {
        if (!IsShellConnected)
        {
            return false;
        }

        Sent.Enqueue(message);
        if (message is CloseWindows close)
        {
            OnCloseWindows?.Invoke(close);
        }

        return true;
    }
}

/// <summary>Terminazione finta: esito scelto dal test (predefinito: il processo sparisce dall'elenco), ora registrata.</summary>
internal sealed class FakeTerminator(FakeProcessList processes, TimeProvider time) : IProcessTerminator
{
    public ConcurrentQueue<(int ProcessId, DateTimeOffset At)> Calls { get; } = new();

    public Func<int, ProcessTerminateOutcome> Behavior { get; set; } = _ => ProcessTerminateOutcome.Terminated;

    public ProcessTerminateOutcome TryTerminate(int processId, out int win32Error)
    {
        Calls.Enqueue((processId, time.GetUtcNow()));
        var outcome = Behavior(processId);
        if (outcome == ProcessTerminateOutcome.Terminated)
        {
            processes.Remove(processId);
        }

        win32Error = outcome is ProcessTerminateOutcome.AccessDenied ? 5 : 0;
        return outcome;
    }
}

/// <summary>API di spegnimento finta: registra le chiamate, codici scelti dal test.</summary>
internal sealed class FakePowerApi : IPowerApi
{
    public int PrivilegeError { get; set; }

    public int ShutdownError { get; set; }

    public int PrivilegeCalls { get; private set; }

    public ConcurrentQueue<(uint Delay, uint Flags, uint Reason)> Shutdowns { get; } = new();

    public int EnableShutdownPrivilege()
    {
        PrivilegeCalls++;
        return PrivilegeError;
    }

    public int InitiateShutdown(uint delaySeconds, uint flags, uint reason)
    {
        Shutdowns.Enqueue((delaySeconds, flags, reason));
        return ShutdownError;
    }
}

/// <summary>
/// Chiusura delle applicazioni con stato, journal e catalogo reali (piano 045): elenco dei processi, shell e terminazione finti,
/// orologio finto guidato da <see cref="DriveAsync{T}(Task{T})"/>.
/// </summary>
internal sealed class CloseKit : IAsyncDisposable
{
    public CloseKit()
    {
        Process = new ProcessKit();
        Options = Process.Unit.OptionsValue;
        Background = new BackgroundWork(NullLogger<BackgroundWork>.Instance);
        Terminator = new FakeTerminator(Process.Processes, Process.Unit.Time);
        Closer = new AppCloser(
            Process.Unit.State,
            Process.Catalog.Store,
            Process.Sessions,
            Process.Processes,
            new ClosableProcessSelector(Options),
            Launched,
            Process.Shell,
            Shell,
            Terminator,
            Background,
            Process.Unit.Time,
            Options,
            Logger);
    }

    public ProcessKit Process { get; }

    public AgentUnit.Kit Unit => Process.Unit;

    public FakeProcessList Processes => Process.Processes;

    public IOptions<AgentOptions> Options { get; }

    public ScriptedShellNotifier Shell { get; } = new();

    public LaunchedProcessRegistry Launched { get; } = new();

    public FakeTerminator Terminator { get; }

    public BackgroundWork Background { get; }

    public FakeLogger<AppCloser> Logger { get; } = new();

    public AppCloser Closer { get; }

    /// <summary>La shell conferma <c>closeWindows</c> e, se <paramref name="exits"/>, i processi escono subito.</summary>
    public void ShellClosesWindows(bool exits)
    {
        Shell.IsShellConnected = true;
        Shell.OnCloseWindows = close =>
        {
            if (exits)
            {
                foreach (var pid in close.ProcessIds)
                {
                    Processes.Remove(pid);
                }
            }

            Closer.OnCloseWindowsDone(close.OperationId, close.ProcessIds.Count);
        };
    }

    /// <summary>Fa avanzare l'orologio finto a passi di 250 ms finché il lavoro finisce (al massimo 100 s simulati).</summary>
    public async Task<T> DriveAsync<T>(Task<T> task)
    {
        for (var i = 0; i < 400 && !task.IsCompleted; i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);

            // QA (stabilita' di AppCloserTests.ShellDoesNotAnswer_WaitsAckTimeoutThenGrace): l'orologio avanza solo quando il
            // codice sotto test e' fermo su un timer dell'orologio finto. Dopo lo scatto dell'attesa di closeWindowsDone
            // AppCloser riprende su un thread del pool (await di CancellationTokenSource.CancelAsync): con la CPU satura, avanzare
            // nel frattempo spostava l'inizio dell'attesa GraceSeconds di 250 ms per passo, e la terminazione cadeva oltre
            // T0 + 13 s. Senza timer in attesa entro 2 s si avanza comunque (lavoro che non dipende da timer).
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (!task.IsCompleted && Unit.Time.PendingTimers == 0 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(1, TestContext.Current.CancellationToken);
            }

            if (task.IsCompleted)
            {
                break;
            }

            Unit.Time.Advance(TimeSpan.FromMilliseconds(250));
        }

        return await task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    public async Task DriveAsync(Task task)
    {
        await DriveAsync(task.ContinueWith(_ => true, TaskScheduler.Default));
        await task;
    }

    public async ValueTask DisposeAsync()
    {
        await Background.DisposeAsync();
        Closer.Dispose();
        await Process.DisposeAsync();
    }
}
