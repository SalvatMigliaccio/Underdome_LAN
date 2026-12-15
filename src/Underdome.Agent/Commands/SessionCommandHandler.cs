using Microsoft.Extensions.Logging;
using Underdome.Agent.Cleanup;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Session;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;

namespace Underdome.Agent.Commands;

/// <summary>
/// Famiglia A (piano 038, par. 5.2): comandi che il server ha gia' applicato (servizio di sessione, piani 011 e 012).
/// L'agente si <b>allinea</b>: prova il trigger locale e, se la macchina a stati lo rifiuta, adotta comunque lo stato atteso
/// con un avviso nel log. Sempre <c>Succeeded</c> salvo payload non valido (gia' fermato dal processore).
/// </summary>
// Req: AG-03, CV-01, TR-05, D-19, D-27
internal sealed class SessionCommandHandler : ICommandHandler
{
    private readonly ILocalStateStore _state;
    private readonly IAgentJournal _journal;
    private readonly IAgentClock _clock;
    private readonly ServerDataStore _serverData;
    private readonly IClientAppCloser _appCloser;
    private readonly ICleanupRunner _cleanup;
    private readonly IBackgroundWork _background;
    private readonly ILogger<SessionCommandHandler> _logger;

    public SessionCommandHandler(
        ILocalStateStore state,
        IAgentJournal journal,
        IAgentClock clock,
        ServerDataStore serverData,
        IClientAppCloser appCloser,
        ICleanupRunner cleanup,
        IBackgroundWork background,
        ILogger<SessionCommandHandler> logger)
    {
        _state = state;
        _journal = journal;
        _clock = clock;
        _serverData = serverData;
        _appCloser = appCloser;
        _cleanup = cleanup;
        _background = background;
        _logger = logger;
    }

    public IReadOnlyCollection<CommandType> Types { get; } =
    [
        CommandType.GrantAccess,
        CommandType.DenyAccess,
        CommandType.OpenSession,
        CommandType.EndSession,
        CommandType.PauseSession,
        CommandType.ResumeSession,
        CommandType.BeginCleanup,
    ];

    public async Task<CommandHandlerResult> HandleAsync(CommandEnvelope command, CommandOutcomeRecord succeeded, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = _clock.UtcNow;
        switch (command.Type)
        {
            case CommandType.GrantAccess:
            {
                var payload = (GrantAccessPayload)command.Payload!;
                await AlignAsync(command, StationTrigger.AccessAccepted, ActorType.Operator, _ => StationState.SessionOpen, s => NewSession(s, payload.SessionId, now) with
                {
                    AccessRequestStatus = LocalAccessRequestStatus.Accepted,
                }, succeeded, cancellationToken).ConfigureAwait(false);
                return CommandHandlerResult.Succeeded();
            }

            case CommandType.DenyAccess:
            {
                // CV-03: il cliente vede se la richiesta e' stata rifiutata o e' scaduta.
                var payload = (DenyAccessPayload)command.Payload!;
                var expired = payload.Reason == AccessDenialReason.Expired;
                await AlignAsync(
                    command,
                    expired ? StationTrigger.AccessExpired : StationTrigger.AccessRejected,
                    expired ? ActorType.System : ActorType.Operator,
                    _ => StationState.Ready,
                    s => s with { AccessRequestStatus = expired ? LocalAccessRequestStatus.Expired : LocalAccessRequestStatus.Rejected },
                    succeeded,
                    cancellationToken).ConfigureAwait(false);
                return CommandHandlerResult.Succeeded();
            }

            case CommandType.OpenSession:
            {
                var payload = (SessionPayload)command.Payload!;
                await AlignAsync(command, StationTrigger.SessionOpened, ActorType.Operator, _ => StationState.SessionOpen, s => NewSession(s, payload.SessionId, now), succeeded, cancellationToken)
                    .ConfigureAwait(false);
                return CommandHandlerResult.Succeeded();
            }

            case CommandType.EndSession:
            {
                var payload = (SessionPayload)command.Payload!;
                await AlignAsync(command, StationTrigger.SessionEnded, ActorType.Operator, _ => StationState.Closing, s => SameSession(s, payload.SessionId), succeeded, cancellationToken)
                    .ConfigureAwait(false);
                return CommandHandlerResult.Succeeded(() => _background.Run("close-client-apps", _appCloser.CloseClientApplicationsAsync));
            }

            case CommandType.PauseSession:
            case CommandType.ResumeSession:
            {
                // TR-05: la pausa e' un attributo della sessione; l'evento locale serve alla stima offline.
                var payload = (SessionPayload)command.Payload!;
                var paused = command.Type == CommandType.PauseSession;
                await AlignAsync(
                    command,
                    paused ? StationTrigger.Paused : StationTrigger.Resumed,
                    ActorType.Operator,
                    current => current.State is StationState.SessionOpen or StationState.InGame
                        ? current.State
                        : current.TimeStartedAt is not null ? StationState.InGame : StationState.SessionOpen,
                    s => SameSession(s, payload.SessionId) with { IsPaused = paused },
                    succeeded,
                    cancellationToken).ConfigureAwait(false);
                await _journal.AppendLocalSessionEventAsync(
                    payload.SessionId,
                    paused ? LocalSessionEventKind.Paused : LocalSessionEventKind.Resumed,
                    now,
                    cancellationToken).ConfigureAwait(false);
                return CommandHandlerResult.Succeeded();
            }

            case CommandType.BeginCleanup:
            {
                // D-19, D-27: conto chiuso (pagato o da pagare dopo) → Pulizia; la pulizia parte dopo la risposta.
                var payload = (SessionPayload)command.Payload!;
                await AlignAsync(command, StationTrigger.BillSettled, ActorType.Operator, _ => StationState.Cleaning, s => SameSession(s, payload.SessionId), succeeded, cancellationToken)
                    .ConfigureAwait(false);
                return CommandHandlerResult.Succeeded(() => _background.Run("cleanup", ct => _cleanup.RunAsync(ct)));
            }

            default:
                return CommandHandlerResult.Rejected(CommandErrorCodes.NotSupported);
        }
    }

    private async Task AlignAsync(
        CommandEnvelope command,
        StationTrigger trigger,
        ActorType source,
        Func<LocalStationState, StationState> expected,
        Func<LocalStationState, LocalStationState> update,
        CommandOutcomeRecord succeeded,
        CancellationToken cancellationToken)
    {
        var current = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
        var result = await _state.AlignAsync(trigger, source, expected(current), update, succeeded, cancellationToken).ConfigureAwait(false);
        if (result.Forced)
        {
            AgentLog.CommandAligned(_logger, command.Type, command.CommandId, current.State, result.State.State);
        }
    }

    /// <summary>Nuova sessione aperta dal server: tempo non partito (TR-03).</summary>
    private LocalStationState NewSession(LocalStationState state, Guid sessionId, DateTimeOffset now)
    {
        if (state.OpenSessionId is { } local && local != sessionId)
        {
            AgentLog.CommandSessionAdopted(_logger, local, sessionId);
        }

        if (state.OpenSessionId == sessionId)
        {
            return state;
        }

        return state with { OpenSessionId = sessionId, SessionOpenedAt = now, TimeStartedAt = null, IsPaused = false };
    }

    /// <summary>Sessione del payload: se diversa da quella locale si adotta, con un avviso (il server e' l'autorita').</summary>
    private LocalStationState SameSession(LocalStationState state, Guid sessionId)
    {
        if (state.OpenSessionId == sessionId)
        {
            return state;
        }

        AgentLog.CommandSessionAdopted(_logger, state.OpenSessionId, sessionId);
        return _serverData.LastSession is { } view && view.SessionId == sessionId
            ? state with { OpenSessionId = sessionId, SessionOpenedAt = view.OpenedAt, TimeStartedAt = view.TimeStartedAt, IsPaused = view.IsPaused }
            : state with { OpenSessionId = sessionId, SessionOpenedAt = null, TimeStartedAt = null, IsPaused = false };
    }
}
