using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Underdome.Agent.Cleanup;
using Underdome.Agent.Configuration;
using Underdome.Agent.Connection;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Support;

/// <summary>Collegamento al server finto (piano 037): risposte scelte dal test, messaggi registrati.</summary>
internal sealed class FakeServerLink : IServerLink
{
    public bool IsOnline { get; set; }

    public HelloResponse? LastHello { get; set; }

    /// <summary>Risposta del primo Hello (null = il server non risponde entro il tempo).</summary>
    public HelloResponse? FirstHello { get; set; }

    public Func<EventBatch, EventAck> OnReportEvents { get; set; } =
        batch => new EventAck(batch.Events.Count == 0 ? 0 : batch.Events[^1].Sequence, []);

    public ConcurrentQueue<EventBatch> Batches { get; } = new();

    public ConcurrentQueue<StationStatus> Heartbeats { get; } = new();

    public ConcurrentQueue<AgentAlert> Alerts { get; } = new();

    public ConcurrentQueue<CommandResultMessage> Results { get; } = new();

    public event EventHandler? ConnectivityChanged;

    public event EventHandler<HelloResponse>? HelloCompleted;

    public event EventHandler<CommandEnvelope>? CommandReceived;

    public Task<HelloResponse?> WaitForFirstHelloAsync(TimeSpan timeout, CancellationToken cancellationToken) => Task.FromResult(FirstHello);

    public Task<EventAck> ReportEventsAsync(EventBatch batch, CancellationToken cancellationToken)
    {
        if (!IsOnline)
        {
            throw new ServerOfflineException();
        }

        // Solo i lotti accettati (un'eccezione del server non registra il lotto).
        var ack = OnReportEvents(batch);
        Batches.Enqueue(batch);
        return Task.FromResult(ack);
    }

    public Task SendHeartbeatAsync(StationStatus status, CancellationToken cancellationToken)
    {
        Heartbeats.Enqueue(status);
        return Task.CompletedTask;
    }

    public Task SendAlertAsync(AgentAlert alert, CancellationToken cancellationToken)
    {
        Alerts.Enqueue(alert);
        return Task.CompletedTask;
    }

    public Task SendCommandResultAsync(CommandResultMessage result, CancellationToken cancellationToken)
    {
        Results.Enqueue(result);
        return Task.CompletedTask;
    }

    public ConcurrentQueue<InstalledItems> Installed { get; } = new();

    public Task ReportInstalledAsync(InstalledItems items, CancellationToken cancellationToken)
    {
        if (!IsOnline)
        {
            throw new ServerOfflineException();
        }

        Installed.Enqueue(items);
        return Task.CompletedTask;
    }

    public void RaiseHello(HelloResponse response)
    {
        LastHello = response;
        IsOnline = true;
        ConnectivityChanged?.Invoke(this, EventArgs.Empty);
        HelloCompleted?.Invoke(this, response);
    }

    public void RaiseCommand(CommandEnvelope command) => CommandReceived?.Invoke(this, command);
}

/// <summary>Consegna finta: esito scelto per sequenza (predefinito accettato).</summary>
internal sealed class FakeDelivery : IEventDelivery
{
    public Func<long, EventDeliveryResult> Result { get; set; } = _ => EventDeliveryResult.Accepted;

    public List<long> Waited { get; } = [];

    public Task<EventDeliveryResult> WaitAsync(long sequence, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Waited.Add(sequence);
        return Task.FromResult(Result(sequence));
    }
}

/// <summary>Opzioni e componenti dell'agente per i test unitari del piano 037.</summary>
internal static class AgentUnit
{
    public static readonly DateTimeOffset T0 = new(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);

    public static IOptions<AgentOptions> Options(Action<AgentOptions>? configure = null)
    {
        var options = new AgentOptions
        {
            ServiceName = "Underdome.Agent.Test",
            DataDirectory = Path.GetTempPath(),
            CacheDirectory = Path.GetTempPath(),
            SessionMode = AgentSessionMode.CurrentUser,
            Journal = { LastAliveIntervalSeconds = 30, ExecutedCommandsRetention = 500, GapThresholdSeconds = 30 },
            Clock = { WarnSkewSeconds = 60 },
            Boot = { WaitForServerSeconds = 20 },
            Outbox = { MaxBatchSize = 100, RetryIntervalSeconds = 5 },
            Alerts = { MaxQueuedOffline = 50 },
            Cleanup = { StepTimeoutSeconds = 60, PartialCleanupAcknowledged = false },
            Messages = { PendingTtlMinutes = 5 },
            StaffCall = { MinIntervalSeconds = 30 },
            Shell = { RestartDelayMilliseconds = 500, CrashLoopThreshold = 5, CrashLoopWindowSeconds = 60, CrashLoopDelayMilliseconds = 2000, StartRetryDelayMilliseconds = 2000, ForeignShellExitTimeoutMilliseconds = 2000 },
            Session = { PollIntervalMilliseconds = 1000 },
            Catalog = { MaxItems = 500 },
            Media = { MaxBytes = 5_242_880 },
            Installed = { ScanIntervalMinutes = 10 },
            Pipe = { Name = "Underdome.Shell.Test." + Guid.NewGuid().ToString("N"), HelloTimeoutSeconds = 5, MaxRequestsPerSecond = 20, SupervisedShellWaitMilliseconds = 2000 },
            Launch = { DebounceSeconds = 10, TimeoutSeconds = 900 },
            Processes = { ScanIntervalSeconds = 2 },
            Close = { GraceSeconds = 10, ShellAckTimeoutSeconds = 2, PollIntervalMilliseconds = 500 },
            Shutdown = { DelaySeconds = 5 },
        };
        foreach (var scheme in new[] { "steam", "com.epicgames.launcher", "battlenet", "riotclient" })
        {
            options.Launch.AllowedSchemes.Add(scheme);
        }

        foreach (var forbidden in new[] { "cmd.exe", "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe", "explorer.exe" })
        {
            options.Launch.ForbiddenHandlerExecutables.Add(forbidden);
        }

        options.Launch.LauncherProcessNames["Steam"] = ["steam.exe"];
        options.Launch.LauncherProcessNames["Epic"] = ["EpicGamesLauncher.exe"];
        options.Launch.LauncherProcessNames["Riot"] = ["RiotClientServices.exe", "Riot Client.exe"];
        options.Launch.LauncherProcessNames["BattleNet"] = ["Battle.net.exe"];
        foreach (var delay in new[] { 1, 2, 5, 10, 30 })
        {
            options.Reconnect.DelaysSeconds.Add(delay);
        }

        foreach (var name in AgentTestHost.DefaultUserVariables)
        {
            options.ChildEnvironment.UserVariables.Add(name);
        }

        configure?.Invoke(options);
        return Microsoft.Extensions.Options.Options.Create(options);
    }

    public static StationConfig Config(int heartbeatSeconds = 10) =>
        new(4, "Postazione 4", "Standard", "Select+Start", 300, 30, heartbeatSeconds);

    public static HelloResponse Hello(
        DateTimeOffset serverTime,
        StationState serverState = StationState.Off,
        SessionView? session = null,
        IReadOnlyList<CommandEnvelope>? pending = null,
        long serverLastSequence = 0,
        long catalogVersion = 0) =>
        new(serverTime, Config(), catalogVersion, serverLastSequence, pending ?? [], serverState, session);

    public static SessionView Session(Guid id, DateTimeOffset openedAt, DateTimeOffset? timeStartedAt) =>
        new(id, SessionStatusView.Open, openedAt, timeStartedAt, false, 0, 150, PaymentStatusView.Unpaid, openedAt, 300, 30);

    /// <summary>Componenti reali su un journal in cartella temporanea.</summary>
    internal sealed class Kit : IAsyncDisposable
    {
        private readonly TempDirectory _temp = new("agent-unit");

        public Kit(DateTimeOffset now, Action<AgentOptions>? configure = null, IEnumerable<ICleanupStep>? steps = null, IJournalFaultInjector? faults = null)
        {
            OptionsValue = Options(configure);
            Time = new Underdome.Server.Tests.Support.TimerTimeProvider(now);
            Journal = new AgentJournal(_temp.Combine("agent.db"), 500, Time, faults);
            Clock = new AgentClock(Time);
            State = new LocalStateStore(Journal, Clock, NullLogger<LocalStateStore>.Instance);
            Alerts = new AlertQueue(Clock, Options(), NullLogger<AlertQueue>.Instance);
            ServerData = new ServerDataStore(Journal);
            BootState = new BootState();
            Cleanup = new CleanupRunner(Journal, State, Clock, Time, steps ?? [], OptionsValue, NullLogger<CleanupRunner>.Instance, RunState);
        }

        public IOptions<AgentOptions> OptionsValue { get; }

        public CleanupRunner Cleanup { get; }

        /// <summary>Piano 071: stato della pulizia condiviso con i passi.</summary>
        public CleanupRunState RunState { get; } = new();

        public Underdome.Server.Tests.Support.TimerTimeProvider Time { get; }

        public AgentJournal Journal { get; }

        public AgentClock Clock { get; }

        public LocalStateStore State { get; }

        public AlertQueue Alerts { get; }

        public ServerDataStore ServerData { get; }

        public BootState BootState { get; }

        public FakeServerLink Link { get; } = new();

        public FakeDelivery Delivery { get; } = new();

        public BootSequence Boot() => new(
            Journal,
            State,
            Link,
            Delivery,
            Cleanup,
            Clock,
            Options(),
            BootState,
            NullLogger<BootSequence>.Instance);

        public HelloReconciler Reconciler() => new(
            Journal,
            Clock,
            State,
            ServerData,
            BootState,
            Alerts,
            Time,
            Options(),
            NullLogger<HelloReconciler>.Instance);

        public async Task<IReadOnlyList<AgentEvent>> EventsAsync() =>
            await Journal.GetPendingEventsAsync(0, 1000, TestContext.Current.CancellationToken);

        public async ValueTask DisposeAsync()
        {
            await Journal.DisposeAsync();
            State.Dispose();
            Cleanup.Dispose();
            ServerData.Dispose();
            _temp.Dispose();
        }
    }
}
