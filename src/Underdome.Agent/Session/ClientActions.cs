using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Connection;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;

namespace Underdome.Agent.Session;

/// <summary>Esito di un'azione del cliente; <paramref name="ErrorCode"/> da <see cref="ShellProtocol.ErrorCodes"/>.</summary>
// Req: CV-03
internal readonly record struct ClientActionResult(ShellRequestOutcome Outcome, string? ErrorCode)
{
    public static ClientActionResult Accepted { get; } = new(ShellRequestOutcome.Accepted, null);

    public static ClientActionResult Rejected(string errorCode) => new(ShellRequestOutcome.Rejected, errorCode);
}

/// <summary>
/// Azioni che il cliente chiede dalla shell (piano 038, par. 5.3; usate dalla pipe del piano 041): elenco chiuso, ognuna
/// validata contro lo stato locale. Nessuna azione cambia il conto: il server decide da eventi salvati (TR-04).
/// </summary>
// Req: D-08, CV-03, TR-04, PN-05
internal interface IClientActions
{
    Task<ClientActionResult> RequestAccessAsync(CancellationToken cancellationToken);

    Task<ClientActionResult> CancelAccessRequestAsync(CancellationToken cancellationToken);

    Task<ClientActionResult> EndSessionAsync(CancellationToken cancellationToken);

    Task<ClientActionResult> CallStaffAsync(CancellationToken cancellationToken);
}

/// <inheritdoc cref="IClientActions"/>
internal sealed class ClientActions : IClientActions, IDisposable
{
    private readonly ILocalStateStore _state;
    private readonly IAgentJournal _journal;
    private readonly IServerLink _link;
    private readonly IAgentClock _clock;
    private readonly IAlertReporter _alerts;
    private readonly IClientAppCloser _appCloser;
    private readonly IBackgroundWork _background;
    private readonly TimeProvider _time;
    private readonly TimeSpan _staffCallInterval;
    private readonly ILogger<ClientActions> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long? _lastStaffCallTimestamp;

    public ClientActions(
        ILocalStateStore state,
        IAgentJournal journal,
        IServerLink link,
        IAgentClock clock,
        IAlertReporter alerts,
        IClientAppCloser appCloser,
        IBackgroundWork background,
        TimeProvider time,
        IOptions<AgentOptions> options,
        ILogger<ClientActions> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _state = state;
        _journal = journal;
        _link = link;
        _clock = clock;
        _alerts = alerts;
        _appCloser = appCloser;
        _background = background;
        _time = time;
        _staffCallInterval = TimeSpan.FromSeconds(options.Value.StaffCall.MinIntervalSeconds);
        _logger = logger;
    }

    public async Task<ClientActionResult> RequestAccessAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
            if (current.State != StationState.Ready)
            {
                return Reject(nameof(RequestAccessAsync), ShellProtocol.ErrorCodes.NotAllowedInState);
            }

            // D-08: senza server la richiesta non arriverebbe al gestore; nessun evento accodato.
            if (!_link.IsOnline)
            {
                return Reject(nameof(RequestAccessAsync), ShellProtocol.ErrorCodes.ServerOffline);
            }

            var applied = await _state.ApplyAsync(
                StationTrigger.AccessRequested,
                ActorType.Client,
                s => s with { AccessRequestStatus = LocalAccessRequestStatus.Pending },
                cancellationToken).ConfigureAwait(false);
            if (!applied.IsSuccess)
            {
                return Reject(nameof(RequestAccessAsync), ShellProtocol.ErrorCodes.NotAllowedInState);
            }

            await _journal.AppendEventAsync(AgentEventType.AccessRequested, null, _clock.UtcNow, cancellationToken).ConfigureAwait(false);
            AgentLog.ClientActionAccepted(_logger, nameof(RequestAccessAsync));
            return ClientActionResult.Accepted;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ClientActionResult> CancelAccessRequestAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var applied = await _state.ApplyAsync(
                StationTrigger.AccessCancelled,
                ActorType.Client,
                s => s with { AccessRequestStatus = LocalAccessRequestStatus.Cancelled },
                cancellationToken).ConfigureAwait(false);
            if (!applied.IsSuccess)
            {
                return Reject(nameof(CancelAccessRequestAsync), ShellProtocol.ErrorCodes.NotAllowedInState);
            }

            await _journal.AppendEventAsync(AgentEventType.AccessCancelled, null, _clock.UtcNow, cancellationToken).ConfigureAwait(false);
            AgentLog.ClientActionAccepted(_logger, nameof(CancelAccessRequestAsync));
            return ClientActionResult.Accepted;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ClientActionResult> EndSessionAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
            if (current.State is not (StationState.SessionOpen or StationState.InGame) || current.OpenSessionId is not { } sessionId)
            {
                return Reject(nameof(EndSessionAsync), ShellProtocol.ErrorCodes.NotAllowedInState);
            }

            var applied = await _state.ApplyAsync(StationTrigger.SessionEnded, ActorType.Client, null, cancellationToken).ConfigureAwait(false);
            if (!applied.IsSuccess)
            {
                return Reject(nameof(EndSessionAsync), ShellProtocol.ErrorCodes.NotAllowedInState);
            }

            // Anche offline: l'evento resta nel journal e arriva al collegamento (AG-02, TR-04).
            await _journal.AppendEventAsync(AgentEventType.CloseRequested, new SessionRefPayload(sessionId), _clock.UtcNow, cancellationToken)
                .ConfigureAwait(false);
            AgentLog.ClientActionAccepted(_logger, nameof(EndSessionAsync));
            _background.Run("close-client-apps", _appCloser.CloseClientApplicationsAsync);
            return ClientActionResult.Accepted;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ClientActionResult> CallStaffAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
            if (current.State == StationState.Off)
            {
                return Reject(nameof(CallStaffAsync), ShellProtocol.ErrorCodes.NotAllowedInState);
            }

            var now = _time.GetTimestamp();
            if (_lastStaffCallTimestamp is { } last && _time.GetElapsedTime(last, now) < _staffCallInterval)
            {
                return Reject(nameof(CallStaffAsync), ShellProtocol.ErrorCodes.RateLimited);
            }

            _lastStaffCallTimestamp = now;

            // PN-05: un avviso, consegnato anche dopo un collegamento ripreso (coda del piano 037).
            _alerts.Report(AgentAlertType.StaffCall, "staff-call", "Il cliente chiede l'intervento del gestore.");
            AgentLog.ClientActionAccepted(_logger, nameof(CallStaffAsync));
            return ClientActionResult.Accepted;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private ClientActionResult Reject(string action, string errorCode)
    {
        AgentLog.ClientActionRejected(_logger, action, errorCode);
        return ClientActionResult.Rejected(errorCode);
    }
}
