using Microsoft.Extensions.Logging;
using Underdome.Agent.Cleanup;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Shell;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;

namespace Underdome.Agent.Commands;

/// <summary>
/// Famiglia B (piano 038, par. 5.2): comandi che il server applica solo a <c>Succeeded</c>. L'agente <b>valida</b> lo
/// stato locale; stato non ammesso → <c>Rejected/not-allowed-in-state</c>.
/// </summary>
// Req: AG-03, D-22, D-28
internal sealed class StationCommandHandler : ICommandHandler
{
    /// <summary>Lunghezza massima del testo di <c>ShowMessage</c> (come la validazione del server).</summary>
    public const int MaxMessageLength = 500;

    private readonly ILocalStateStore _state;
    private readonly IAgentJournal _journal;
    private readonly IAgentClock _clock;
    private readonly IShellNotifier _notifier;
    private readonly PendingMessageStore _pendingMessage;
    private readonly ICleanupRunner _cleanup;
    private readonly CleanupRunState _runState;
    private readonly IBackgroundWork _background;
    private readonly ILogger<StationCommandHandler> _logger;

    public StationCommandHandler(
        ILocalStateStore state,
        IAgentJournal journal,
        IAgentClock clock,
        IShellNotifier notifier,
        PendingMessageStore pendingMessage,
        ICleanupRunner cleanup,
        CleanupRunState runState,
        IBackgroundWork background,
        ILogger<StationCommandHandler> logger)
    {
        _state = state;
        _journal = journal;
        _clock = clock;
        _notifier = notifier;
        _pendingMessage = pendingMessage;
        _cleanup = cleanup;
        _runState = runState;
        _background = background;
        _logger = logger;
    }

    public IReadOnlyCollection<CommandType> Types { get; } =
    [
        CommandType.Lock,
        CommandType.ShowMessage,
        CommandType.EnterMaintenance,
        CommandType.ExitMaintenance,
        CommandType.RetryCleanup,
    ];

    public async Task<CommandHandlerResult> HandleAsync(CommandEnvelope command, CommandOutcomeRecord succeeded, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var current = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
        switch (command.Type)
        {
            case CommandType.Lock:
                // D-28: da Pronta nessun cambio; da Richiesta di accesso equivale al rifiuto della richiesta.
                if (current.State == StationState.Ready)
                {
                    return CommandHandlerResult.Succeeded();
                }

                return current.State == StationState.AccessRequested
                    ? await ApplyAsync(command, StationTrigger.AccessRejected, ActorType.Operator, s => s with { AccessRequestStatus = LocalAccessRequestStatus.Rejected }, succeeded, null, cancellationToken)
                        .ConfigureAwait(false)
                    : NotAllowed(command, current.State);

            case CommandType.ShowMessage:
                return ShowMessage(command, current.State);

            case CommandType.EnterMaintenance:
                if (current.State == StationState.Maintenance)
                {
                    // Gia' in manutenzione (es. BootCompletedMaintenance con lo stesso comando in attesa, piano 037).
                    return CommandHandlerResult.Succeeded();
                }

                // In M4 nessun lavoro di aggiornamento (Fase 2): la shell mostra "Postazione in aggiornamento".
                return current.State is StationState.Ready or StationState.Blocked
                    ? await ApplyAsync(command, StationTrigger.EnterMaintenance, ActorType.Operator, s => s with { MaintenanceRequested = false }, succeeded, null, cancellationToken)
                        .ConfigureAwait(false)
                    : NotAllowed(command, current.State);

            case CommandType.ExitMaintenance:
            {
                if (current.State != StationState.Maintenance)
                {
                    return NotAllowed(command, current.State);
                }

                var result = await ApplyAsync(command, StationTrigger.MaintenanceCompleted, ActorType.Agent, null, succeeded, StartCleanup, cancellationToken)
                    .ConfigureAwait(false);
                if (result.Outcome == CommandOutcome.Succeeded)
                {
                    // Il server passa da Manutenzione a Pulizia con l'evento, prima degli eventi della pulizia (stessa coda).
                    await _journal.AppendEventAsync(AgentEventType.MaintenanceCompleted, null, _clock.UtcNow, cancellationToken).ConfigureAwait(false);
                }

                return result;
            }

            case CommandType.RetryCleanup:
            {
                // Piano 078, par. 5.2: "Riprova senza controllo cartelle" del gestore. Il salto si imposta solo dopo la risposta,
                // subito prima di avviare la pulizia, e vale per quella sola pulizia (mai nel journal).
                Action retry = command.Payload is RetryCleanupPayload { SkipRedirectionCheck: true }
                    ? () => StartCleanupSkippingRedirectionCheck(command.CommandId)
                    : StartCleanup;

                // D-22: da Bloccata si esce solo dal pannello.
                if (current.State == StationState.Blocked)
                {
                    return await ApplyAsync(command, StationTrigger.RetryCleanup, ActorType.Operator, null, succeeded, retry, cancellationToken)
                        .ConfigureAwait(false);
                }

                // Piano 052, par. 5.4: il server emette RetryCleanup solo da Bloccata. Se qui la postazione e' Pronta (o con una
                // richiesta di accesso) senza sessione ne' pulizia in corso, ci si allinea a Pulizia e si ripete una pulizia vera:
                // il server esce da Bloccata solo con i suoi eventi (SC-10).
                if (current.State is StationState.Ready or StationState.AccessRequested && current.OpenSessionId is null && !current.CleanupPending)
                {
                    await _state.AlignAsync(
                        StationTrigger.RetryCleanup,
                        ActorType.Operator,
                        StationState.Cleaning,
                        s => s with { AccessRequestStatus = LocalAccessRequestStatus.None },
                        succeeded,
                        cancellationToken).ConfigureAwait(false);
                    AgentLog.RetryCleanupRealigned(_logger, command.CommandId, current.State);
                    return CommandHandlerResult.Succeeded(retry);
                }

                return NotAllowed(command, current.State);
            }

            default:
                return CommandHandlerResult.Rejected(CommandErrorCodes.NotSupported);
        }
    }

    /// <summary>Testo valido: non vuoto, al massimo 500 caratteri, nessun carattere di controllo.</summary>
    internal static bool IsValidMessage(string text) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= MaxMessageLength && !text.Any(char.IsControl);

    private void StartCleanup() => _background.Run("cleanup", ct => _cleanup.RunAsync(ct));

    private void StartCleanupSkippingRedirectionCheck(Guid commandId)
    {
        _runState.RequestRedirectionCheckSkip(commandId);
        StartCleanup();
    }

    private CommandHandlerResult ShowMessage(CommandEnvelope command, StationState state)
    {
        if (state == StationState.Off)
        {
            return NotAllowed(command, state);
        }

        var text = ((ShowMessagePayload)command.Payload!).Text;
        if (!IsValidMessage(text))
        {
            return CommandHandlerResult.Rejected(CommandErrorCodes.Malformed);
        }

        // Solo la lunghezza nel log, mai il testo.
        var message = new Underdome.Contracts.Shell.ShowMessage(text, _clock.UtcNow);
        var delivered = _notifier.ShowMessage(message);
        if (!delivered)
        {
            _pendingMessage.Set(message);
        }

        AgentLog.MessageForwarded(_logger, command.CommandId, text.Length, delivered);
        return CommandHandlerResult.Succeeded();
    }

    private async Task<CommandHandlerResult> ApplyAsync(
        CommandEnvelope command,
        StationTrigger trigger,
        ActorType source,
        Func<LocalStationState, LocalStationState>? update,
        CommandOutcomeRecord succeeded,
        Action? afterReply,
        CancellationToken cancellationToken)
    {
        var applied = await _state.ApplyAsync(trigger, source, update, succeeded, cancellationToken).ConfigureAwait(false);
        return applied.IsSuccess ? CommandHandlerResult.Succeeded(afterReply) : NotAllowed(command, applied.State.State);
    }

    private CommandHandlerResult NotAllowed(CommandEnvelope command, StationState state)
    {
        AgentLog.CommandNotAllowedInState(_logger, command.Type, command.CommandId, state);
        return CommandHandlerResult.Rejected(CommandErrorCodes.NotAllowedInState);
    }
}
