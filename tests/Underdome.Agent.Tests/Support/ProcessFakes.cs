using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Underdome.Agent.Catalog;
using Underdome.Agent.Launching;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Processes;
using Underdome.Agent.Session;
using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Catalog;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Support;

/// <summary>Elenco dei processi finto (piano 044): processi scelti dal test, percorsi leggibili o negati, aperture contate.</summary>
internal sealed class FakeProcessList : IProcessSnapshot
{
    private readonly ConcurrentDictionary<int, (ProcessEntry Entry, string? Path)> _processes = new();
    private int _nextPid = 5000;

    public ConcurrentQueue<int> PathQueries { get; } = new();

    public int Add(string imageName, int sessionId = 1, string? path = null)
    {
        var pid = Interlocked.Increment(ref _nextPid);
        _processes[pid] = (new ProcessEntry(pid, imageName, sessionId), path);
        return pid;
    }

    public void Remove(int pid) => _processes.TryRemove(pid, out _);

    public void RemoveAll(string imageName)
    {
        foreach (var (pid, process) in _processes)
        {
            if (string.Equals(process.Entry.ImageName, imageName, StringComparison.OrdinalIgnoreCase))
            {
                _processes.TryRemove(pid, out _);
            }
        }
    }

    public IReadOnlyList<ProcessEntry> Capture() => [.. _processes.Values.Select(p => p.Entry).OrderBy(e => e.ProcessId)];

    public string? TryGetImagePath(int processId)
    {
        PathQueries.Enqueue(processId);
        return _processes.TryGetValue(processId, out var p) ? p.Path : null;
    }
}

/// <summary>Avvio come utente finto: registra eseguibile e argomenti.</summary>
internal sealed class RecordingUserLauncher : IUserProcessLauncher
{
    public ConcurrentQueue<(string Executable, string? Arguments, int SessionId)> Starts { get; } = new();

    public bool Fail { get; set; }

    /// <summary>Vero: l'avvio fallisce con <see cref="ProfileUnavailableException"/> (piano 070).</summary>
    public bool ProfileUnavailable { get; set; }

    public Task<LaunchedProcess> StartAsync(ClientSession session, string executablePath, string? arguments, string? workingDirectory, CancellationToken cancellationToken)
    {
        if (ProfileUnavailable)
        {
            throw new ProfileUnavailableException();
        }

        if (Fail)
        {
            throw new UserProcessStartException(2, new FileNotFoundException("finto"));
        }

        Starts.Enqueue((executablePath, arguments, session.SessionId));
        return Task.FromResult(new LaunchedProcess(4242, AgentUnit.T0));
    }

    public Task<LaunchedProcess> StartShellAsync(ClientSession session, string executablePath, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Le voci del catalogo non passano dall'avvio della shell.");
}

/// <summary>Registro finto: comandi dei gestori in HKLM e, separati, in HKCU (mai letti dall'agente).</summary>
internal sealed class FakeHandlerRegistry : ILauncherHandlerRegistry
{
    public Dictionary<string, string> Machine { get; } = new(StringComparer.Ordinal);

    /// <summary>Gestori registrati solo per l'utente: l'interfaccia dell'agente non permette di leggerli.</summary>
    public Dictionary<string, string> UserOnly { get; } = new(StringComparer.Ordinal);

    public List<string> Reads { get; } = [];

    public string? ReadMachineOpenCommand(string scheme)
    {
        Reads.Add(scheme);
        return Machine.GetValueOrDefault(scheme);
    }
}

/// <summary>Monitor dei processi con stato, journal e catalogo reali (piano 044).</summary>
internal sealed class ProcessKit : IAsyncDisposable
{
    public static readonly Guid SessionId = Guid.Parse("4b1c7a52-0000-4000-8000-000000000044");

    public ProcessKit()
    {
        Catalog = new CatalogKit();
        Unit = Catalog.Unit;
        Monitor = CreateMonitor(Unit.State);
    }

    public CatalogKit Catalog { get; }

    public AgentUnit.Kit Unit { get; }

    public FakeProcessList Processes { get; } = new();

    public FakeSessionTracker Sessions { get; } = new(new ClientSession(1, "S-1-5-21-1-2-3-1001", "Cliente"));

    public RunningProcessView View { get; } = new();

    public ConnectedShellProcess Shell { get; } = new();

    public RecordingShellNotifier Notifier { get; } = new();

    public ProcessMonitor Monitor { get; private set; }

    public async Task InitializeAsync(StationState state = StationState.SessionOpen, params AgentCatalogItem[] items)
    {
        var ct = TestContext.Current.CancellationToken;
        await Catalog.InitializeAsync();
        var local = state is StationState.SessionOpen or StationState.InGame
            ? PipeStates.Session(SessionId, AgentUnit.T0, null) with { State = state }
            : LocalStationState.Initial(AgentUnit.T0) with { State = state };
        await Unit.Journal.SaveStateAsync(local, ct);
        await Catalog.Store.ReplaceAsync(1, [.. items.Select(i => CatalogItemValidator.Validate(i).Item!)], ct);
        await Catalog.Store.SetInstalledAsync(items.ToDictionary(i => i.Id, _ => true), AgentUnit.T0, ct);
    }

    public Task ScanAsync() => Monitor.ScanAsync(TestContext.Current.CancellationToken);

    /// <summary>Riavvio dell'agente: nuovo stato locale e nuovo monitor sullo stesso journal.</summary>
    public LocalStateStore Restart()
    {
        var state = new LocalStateStore(Unit.Journal, Unit.Clock, NullLogger<LocalStateStore>.Instance);
        Monitor.Dispose();
        Monitor = CreateMonitor(state);
        return state;
    }

    public async Task<List<AgentEvent>> GameEventsAsync() =>
        [.. (await Unit.EventsAsync()).Where(e => e.Type is AgentEventType.FirstGameStarted or AgentEventType.GameStarted or AgentEventType.GameStopped)];

    public async ValueTask DisposeAsync()
    {
        Monitor.Dispose();
        await Catalog.DisposeAsync();
    }

    private ProcessMonitor CreateMonitor(ILocalStateStore state) => new(
        Sessions,
        Processes,
        Catalog.Store,
        state,
        Unit.Journal,
        Unit.Clock,
        View,
        Shell,
        Unit.Time,
        Unit.OptionsValue,
        NullLogger<ProcessMonitor>.Instance);
}

/// <summary>Voci di prova del piano 044.</summary>
internal static class ProcessSamples
{
    public static AgentCatalogItem Fortnite { get; } = CatalogSamples.Item(
        "Fortnite", launchCommand: "com.epicgames.launcher://apps/Fortnite?action=launch", matchers: ["FortniteClient-Win64-Shipping.exe"], sortOrder: 1);

    public static AgentCatalogItem RocketLeague { get; } = CatalogSamples.Item(
        "Rocket League", launchCommand: @"D:\Games\RocketLeague\RocketLeague.exe", matchers: ["RocketLeague.exe"], sortOrder: 2);

    public static AgentCatalogItem Epic { get; } = CatalogSamples.Item(
        "Epic Games", launchCommand: @"C:\Program Files (x86)\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe",
        kind: CatalogItemKind.Launcher, matchers: ["EpicGamesLauncher.exe"], row: "launchers", sortOrder: 3);

    public static AgentCatalogItem Discord { get; } = CatalogSamples.Item(
        "Discord", launchCommand: @"C:\Apps\Discord\Discord.exe", kind: CatalogItemKind.App, matchers: ["Discord.exe"], row: "apps", sortOrder: 4);
}
