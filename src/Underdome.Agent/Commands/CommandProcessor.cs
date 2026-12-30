using Microsoft.Extensions.Logging;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Commands;

/// <summary>Esito di un comando e lavoro da avviare dopo aver risposto al server (es. pulizia dopo <c>BeginCleanup</c>, D-27).</summary>
internal sealed record CommandExecution(CommandResultMessage Result, Action? AfterReply);

/// <summary>Esecuzione dei comandi del server (piano 038, par. 5.1).</summary>
// Req: AG-03
internal interface ICommandProcessor
{
    Task<CommandExecution> ProcessAsync(CommandEnvelope command, CancellationToken cancellationToken);
}

/// <summary>Esito di un gestore. <paramref name="AfterReply"/> parte dopo l'invio di <c>CommandResult</c>.</summary>
internal readonly record struct CommandHandlerResult(CommandOutcome Outcome, string? ErrorCode, Action? AfterReply)
{
    public static CommandHandlerResult Succeeded(Action? afterReply = null) => new(CommandOutcome.Succeeded, null, afterReply);

    public static CommandHandlerResult Rejected(string errorCode) => new(CommandOutcome.Rejected, errorCode, null);
}

/// <summary>Gestore di uno o piu' tipi di comando. Il payload e' gia' del tipo atteso (<see cref="CommandPayloads"/>).</summary>
internal interface ICommandHandler
{
    IReadOnlyCollection<CommandType> Types { get; }

    /// <param name="command">Comando da eseguire.</param>
    /// <param name="succeeded">Esito <c>Succeeded</c> da salvare nella stessa transazione del cambio di stato locale.</param>
    /// <param name="cancellationToken">Arresto dell'agente.</param>
    Task<CommandHandlerResult> HandleAsync(CommandEnvelope command, CommandOutcomeRecord succeeded, CancellationToken cancellationToken);
}

/// <summary>Tipo di payload atteso per ogni <see cref="CommandType"/> (stessa tabella della validazione del server).</summary>
// Req: AG-03
internal static class CommandPayloads
{
    public static bool Matches(CommandType type, CommandPayload? payload) => type switch
    {
        CommandType.GrantAccess => payload is GrantAccessPayload g && g.AccessRequestId != Guid.Empty && g.SessionId != Guid.Empty,
        CommandType.DenyAccess => payload is DenyAccessPayload d && d.AccessRequestId != Guid.Empty && Enum.IsDefined(d.Reason),
        CommandType.OpenSession or CommandType.EndSession or CommandType.PauseSession or CommandType.ResumeSession or CommandType.BeginCleanup =>
            payload is SessionPayload s && s.SessionId != Guid.Empty,
        CommandType.ShowMessage => payload is ShowMessagePayload { Text: not null },
        CommandType.CloseApp => payload is CloseAppPayload c && c.CatalogItemId != Guid.Empty,
        CommandType.Shutdown or CommandType.Restart or CommandType.EnterMaintenance or CommandType.ExitMaintenance
            or CommandType.Lock => payload is null,

        // Piano 076/078: nessun payload (controllo attivo) o il salto esplicito; RetryCleanupPayload(false) e' malformato.
        CommandType.RetryCleanup => payload is null or RetryCleanupPayload { SkipRedirectionCheck: true },
        _ => false,
    };
}

/// <summary>
/// Processore dei comandi (piano 038, par. 5.1), un comando alla volta:
/// <list type="number">
/// <item>idempotenza: esito gia' nel journal → stesso esito, nessuna nuova esecuzione;</item>
/// <item>scadenza: <c>ExpiresAt</c> passato → <c>Expired</c>;</item>
/// <item>payload diverso da quello atteso → <c>Rejected/malformed</c>;</item>
/// <item>nessun gestore → <c>Rejected/not-supported</c>;</item>
/// <item>esecuzione → <c>Succeeded</c>, <c>Rejected</c> o <c>Failed</c>; eccezione → <c>Failed/agent-error</c> (dettagli solo nel log);</item>
/// <item>esito nel journal (con lo stato, quando cambia) e risposta; offline il server lo riconsegna al prossimo <c>Hello</c>.</item>
/// </list>
/// </summary>
// Req: AG-03, NF-02
internal sealed class CommandProcessor : ICommandProcessor, IDisposable
{
    private readonly IAgentJournal _journal;
    private readonly IAgentClock _clock;
    private readonly ILogger<CommandProcessor> _logger;
    private readonly Dictionary<CommandType, ICommandHandler> _handlers = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CommandProcessor(IAgentJournal journal, IAgentClock clock, IEnumerable<ICommandHandler> handlers, ILogger<CommandProcessor> logger)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        _journal = journal;
        _clock = clock;
        _logger = logger;
        foreach (var handler in handlers)
        {
            foreach (var type in handler.Types)
            {
                _handlers.Add(type, handler);
            }
        }
    }

    public async Task<CommandExecution> ProcessAsync(CommandEnvelope command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 1. Idempotenza (docs/04 par. 4).
            var known = await _journal.TryGetCommandOutcomeAsync(command.CommandId, cancellationToken).ConfigureAwait(false);
            if (known is not null)
            {
                AgentLog.CommandRepeated(_logger, command.Type, command.CommandId, known.Outcome);
                return new CommandExecution(new CommandResultMessage(known.CommandId, known.Outcome, known.ErrorCode), null);
            }

            var now = _clock.UtcNow;

            // 2. Scadenza.
            if (command.ExpiresAt < now)
            {
                return await FinishAsync(command, new CommandHandlerResult(CommandOutcome.Expired, null, null), now, cancellationToken).ConfigureAwait(false);
            }

            // 3. Payload.
            if (!CommandPayloads.Matches(command.Type, command.Payload))
            {
                return await FinishAsync(command, CommandHandlerResult.Rejected(CommandErrorCodes.Malformed), now, cancellationToken).ConfigureAwait(false);
            }

            // 4. Gestore.
            if (!_handlers.TryGetValue(command.Type, out var handler))
            {
                return await FinishAsync(command, CommandHandlerResult.Rejected(CommandErrorCodes.NotSupported), now, cancellationToken).ConfigureAwait(false);
            }

            // 5. Esecuzione.
            CommandHandlerResult result;
            try
            {
                var succeeded = new CommandOutcomeRecord(command.CommandId, command.Type, CommandOutcome.Succeeded, null, now);
                result = await handler.HandleAsync(command, succeeded, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // Un comando che lancia e' un comando fallito: mai dettagli nell'ErrorCode, solo nel log.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                AgentLog.CommandFailed(_logger, command.Type, command.CommandId, ex);
                result = new CommandHandlerResult(CommandOutcome.Failed, CommandErrorCodes.AgentError, null);
            }

            return await FinishAsync(command, result, now, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private async Task<CommandExecution> FinishAsync(CommandEnvelope command, CommandHandlerResult result, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var code = result.ErrorCode is null || CommandErrorCodes.IsValid(result.ErrorCode) ? result.ErrorCode : CommandErrorCodes.AgentError;

        // 6. Il primo esito salvato vince: se il gestore lo ha gia' salvato con lo stato, resta quello.
        await _journal.RecordCommandOutcomeAsync(new CommandOutcomeRecord(command.CommandId, command.Type, result.Outcome, code, now), cancellationToken)
            .ConfigureAwait(false);
        var saved = await _journal.TryGetCommandOutcomeAsync(command.CommandId, cancellationToken).ConfigureAwait(false);
        var outcome = saved?.Outcome ?? result.Outcome;
        var errorCode = saved is not null ? saved.ErrorCode : code;
        AgentLog.CommandProcessed(_logger, command.Type, command.CommandId, outcome, errorCode);
        return new CommandExecution(
            new CommandResultMessage(command.CommandId, outcome, errorCode),
            outcome == CommandOutcome.Succeeded ? result.AfterReply : null);
    }
}
