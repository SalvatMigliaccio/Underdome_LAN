using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Catalog;
using Underdome.Agent.Configuration;
using Underdome.Agent.Connection;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Pipes;
using Underdome.Agent.Session;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Launching;

/// <summary>
/// Avvio di una voce del catalogo chiesto dalla shell (piano 044, par. 5.1; sostituisce il provvisorio del 041). L'unico dato
/// della shell è l'id: comando e argomenti vengono dal catalogo in cache. Controlli in ordine: stato <c>SessionOpen</c> o
/// <c>InGame</c>; voce nota e installata; nessun avvio della stessa voce entro <c>Agent:Launch:DebounceSeconds</c>; comando
/// risolto da <see cref="LaunchCommandResolver"/>; avvio come utente cliente nella sua sessione (Q62). Avviare <b>non</b> fa
/// partire il tempo (Q63): lo fa il monitor quando compare il processo del gioco.
/// </summary>
// Req: AG-07, SC-01, SC-03, TR-03
internal sealed class LaunchService : ILaunchService
{
    private readonly ILocalStateStore _state;
    private readonly ICatalogStore _catalog;
    private readonly LaunchCommandResolver _resolver;
    private readonly IUserProcessLauncher _launcher;
    private readonly IClientSessionTracker _sessions;
    private readonly LaunchTracker _tracker;
    private readonly LaunchedProcessRegistry _launched;
    private readonly IAlertReporter _alerts;
    private readonly TimeProvider _time;
    private readonly TimeSpan _debounce;
    private readonly ILogger<LaunchService> _logger;
    private readonly Dictionary<Guid, long> _recent = [];
    private readonly HashSet<string> _reportedSchemes = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    public LaunchService(
        ILocalStateStore state,
        ICatalogStore catalog,
        LaunchCommandResolver resolver,
        IUserProcessLauncher launcher,
        IClientSessionTracker sessions,
        LaunchTracker tracker,
        LaunchedProcessRegistry launched,
        IAlertReporter alerts,
        TimeProvider time,
        IOptions<AgentOptions> options,
        ILogger<LaunchService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _state = state;
        _catalog = catalog;
        _resolver = resolver;
        _launcher = launcher;
        _sessions = sessions;
        _tracker = tracker;
        _launched = launched;
        _alerts = alerts;
        _time = time;
        _debounce = TimeSpan.FromSeconds(options.Value.Launch.DebounceSeconds);
        _logger = logger;
    }

    public async Task<ClientActionResult> LaunchAsync(Guid catalogItemId, CancellationToken cancellationToken)
    {
        var local = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
        if (local.State is not (StationState.SessionOpen or StationState.InGame))
        {
            return Reject(catalogItemId, ShellProtocol.ErrorCodes.NotAllowedInState);
        }

        await _catalog.EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        if (_catalog.Find(catalogItemId) is not { } item)
        {
            return Reject(catalogItemId, ShellProtocol.ErrorCodes.UnknownItem);
        }

        if (!item.IsInstalled)
        {
            return Reject(catalogItemId, ShellProtocol.ErrorCodes.NotInstalled);
        }

        if (!TryReserve(catalogItemId))
        {
            return Reject(catalogItemId, ShellProtocol.ErrorCodes.Busy);
        }

        _tracker.Requested(item);
        var resolution = _resolver.Resolve(item.Item);
        if (!resolution.IsSuccess)
        {
            AgentLog.LaunchCommandInvalid(_logger, catalogItemId, resolution.Failure, resolution.Scheme);
            if (resolution.Failure == LaunchResolveFailure.HandlerInvalid && resolution.Scheme is { } scheme && ReportOnce(scheme))
            {
                _alerts.Report(AgentAlertType.AgentError, "launch-handler-invalid", $"Il programma che apre i link {scheme}:// non e' registrato o non e' ammesso.");
            }

            return Fail(catalogItemId);
        }

        if (_sessions.Current is not { } session)
        {
            return Fail(catalogItemId);
        }

        try
        {
            var launched = await _launcher.StartAsync(session, resolution.ExecutablePath!, resolution.Arguments, null, cancellationToken).ConfigureAwait(false);
            var executable = Path.GetFileName(resolution.ExecutablePath!);

            // Piano 045: "chiudi tutto" include anche i processi avviati dall'agente.
            _launched.Register(launched.ProcessId, executable);
            AgentLog.LaunchStarted(_logger, catalogItemId, item.Item.Kind, launched.ProcessId, executable);
            _tracker.ProcessStarted(item);
            return ClientActionResult.Accepted;
        }
        catch (ProfileUnavailableException)
        {
            // Piano 070: verso la shell launch-failed; il codice preciso solo nel log (l'avviso lo da' il supervisore).
            AgentLog.LaunchProfileUnavailable(_logger, catalogItemId);
            return Fail(catalogItemId);
        }
        catch (UserProcessStartException ex)
        {
            AgentLog.LaunchStartFailed(_logger, catalogItemId, ex.Win32Error, ex);
            return Fail(catalogItemId);
        }
    }

    private ClientActionResult Reject(Guid catalogItemId, string errorCode)
    {
        AgentLog.LaunchRejected(_logger, catalogItemId, errorCode);
        return ClientActionResult.Rejected(errorCode);
    }

    /// <summary>Avvio non riuscito: la voce si può richiedere subito, la shell riceve <c>Failed</c>.</summary>
    private ClientActionResult Fail(Guid catalogItemId)
    {
        lock (_lock)
        {
            _recent.Remove(catalogItemId);
        }

        _tracker.Failed(catalogItemId, ShellProtocol.ErrorCodes.LaunchFailed);
        return new ClientActionResult(ShellRequestOutcome.Failed, ShellProtocol.ErrorCodes.LaunchFailed);
    }

    private bool TryReserve(Guid catalogItemId)
    {
        var now = _time.GetTimestamp();
        lock (_lock)
        {
            if (_recent.TryGetValue(catalogItemId, out var last) && _time.GetElapsedTime(last, now) < _debounce)
            {
                return false;
            }

            _recent[catalogItemId] = now;
            return true;
        }
    }

    private bool ReportOnce(string scheme)
    {
        lock (_lock)
        {
            return _reportedSchemes.Add(scheme);
        }
    }
}
