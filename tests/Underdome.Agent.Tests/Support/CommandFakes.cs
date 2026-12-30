using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Agent.Cleanup;
using Underdome.Agent.Commands;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Session;
using Underdome.Agent.Shell;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Support;

/// <summary>Shell finta: registra le notifiche (piano 038).</summary>
internal sealed class RecordingShellNotifier : IShellNotifier
{
    public bool IsShellConnected { get; set; } = true;

    public ConcurrentQueue<ShowMessage> Messages { get; } = new();

    public ConcurrentQueue<(StationState State, Guid? SessionId)> States { get; } = new();

    public ConcurrentQueue<AccessRequestStatus> AccessStatuses { get; } = new();

    public int Ticks { get; private set; }

    public void StateChanged(StationState state, Guid? sessionId) => States.Enqueue((state, sessionId));

    public void AccessRequestChanged(AccessRequestStatus status) => AccessStatuses.Enqueue(status);

    public bool ShowMessage(ShowMessage message)
    {
        if (!IsShellConnected)
        {
            return false;
        }

        Messages.Enqueue(message);
        return true;
    }

    public void SessionTickRequested() => Ticks++;

    public ConcurrentQueue<ShellMessage> Sent { get; } = new();

    public bool Send(ShellMessage message)
    {
        if (!IsShellConnected)
        {
            return false;
        }

        Sent.Enqueue(message);
        return true;
    }
}

/// <summary>Chiusura delle app finta: conta le richieste.</summary>
internal sealed class CountingAppCloser : IClientAppCloser
{
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public Task CloseClientApplicationsAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        return Task.CompletedTask;
    }
}

/// <summary>Passo di pulizia finto con esito scelto.</summary>
internal sealed class FakeCleanupStep(string name, Func<CancellationToken, Task<CleanupStepResult>> run) : ICleanupStep
{
    public string Name { get; } = name;

    public Task<CleanupStepResult> RunAsync(CancellationToken cancellationToken) => run(cancellationToken);
}

/// <summary>Processore dei comandi e azioni del cliente su componenti reali del <see cref="AgentUnit.Kit"/>.</summary>
internal sealed class CommandKit : IAsyncDisposable
{
    public CommandKit(AgentUnit.Kit kit)
    {
        Kit = kit;
        Background = new BackgroundWork(NullLogger<BackgroundWork>.Instance);
        Pending = new PendingMessageStore(kit.Time, kit.OptionsValue);
        var session = new SessionCommandHandler(kit.State, kit.Journal, kit.Clock, kit.ServerData, AppCloser, kit.Cleanup, Background, SessionLogger);
        var station = new StationCommandHandler(kit.State, kit.Journal, kit.Clock, Notifier, Pending, kit.Cleanup, kit.RunState, Background, StationLogger);
        Processor = new CommandProcessor(kit.Journal, kit.Clock, [session, station], NullLogger<CommandProcessor>.Instance);
        Actions = new ClientActions(kit.State, kit.Journal, kit.Link, kit.Clock, kit.Alerts, AppCloser, Background, kit.Time, kit.OptionsValue, NullLogger<ClientActions>.Instance);
        Bridge = new ShellStateBridge(kit.State, Notifier);
        kit.State.StateChanged += Bridge.OnStateChanged;
    }

    public AgentUnit.Kit Kit { get; }

    public FakeLogger<SessionCommandHandler> SessionLogger { get; } = new();

    public FakeLogger<StationCommandHandler> StationLogger { get; } = new();

    public RecordingShellNotifier Notifier { get; } = new();

    public CountingAppCloser AppCloser { get; } = new();

    public BackgroundWork Background { get; }

    public PendingMessageStore Pending { get; }

    public CommandProcessor Processor { get; }

    public ClientActions Actions { get; }

    public ShellStateBridge Bridge { get; }

    public static CommandEnvelope Command(CommandType type, CommandPayload? payload = null, DateTimeOffset? expiresAt = null, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), type, payload, AgentUnit.T0, expiresAt ?? AgentUnit.T0.AddMinutes(10));

    /// <summary>Esegue come il dispatcher: risposta, poi il lavoro successivo, poi attende i lavori in background.</summary>
    public async Task<CommandResultMessage> RunAsync(CommandEnvelope command)
    {
        var execution = await Processor.ProcessAsync(command, TestContext.Current.CancellationToken);
        execution.AfterReply?.Invoke();
        await Background.WhenIdleAsync();
        return execution.Result;
    }

    public async ValueTask DisposeAsync()
    {
        Kit.State.StateChanged -= Bridge.OnStateChanged;
        await Background.DisposeAsync();
        Processor.Dispose();
        Actions.Dispose();
    }

    public static bool HasWarning(FakeLogger logger, int eventId) =>
        logger.Collector.GetSnapshot().Any(r => r.Id.Id == eventId && r.Level == LogLevel.Warning);
}
