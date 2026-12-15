using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Closing;
using Underdome.Agent.Commands;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;

namespace Underdome.Agent.Power;

/// <summary>
/// <c>Shutdown</c> e <c>Restart</c> (piano 045, par. 5.3; WL-05, D-26). Stati locali ammessi: <c>Ready</c>, <c>Maintenance</c>,
/// <c>Blocked</c> (come il server); "termina sessione e spegni" (D-20) lo orchestra il server con <c>EndSession</c>,
/// <c>BeginCleanup</c> e poi <c>Shutdown</c>. Sequenza:
/// <list type="number">
/// <item>chiusura ordinata di tutte le applicazioni del cliente;</item>
/// <item>solo <c>Shutdown</c>: stato locale <c>Off</c> e <c>CleanShutdown = 1</c> (al ritorno <c>AgentStarted</c>); <c>Restart</c>
///   non lascia il flag (al ritorno <c>AgentRestarted</c>, D-26);</item>
/// <item><c>SeShutdownPrivilege</c> e <c>InitiateShutdownW</c> con <c>Agent:Shutdown:DelaySeconds</c>;</item>
/// <item>riuscita → <c>Succeeded</c> (inviato entro l'attesa di Windows); errore → flag e stato ripristinati,
///   <c>Failed/shutdown-failed</c>.</item>
/// </list>
/// Con <c>SessionMode = CurrentUser</c> (PC di sviluppo) l'azione e' <b>sempre simulata</b>: nessuna chiamata a <see cref="IPowerApi"/>.
/// </summary>
// Req: WL-05, AG-03, D-20, D-26
internal sealed class PowerCommandHandler : ICommandHandler
{
    private readonly ILocalStateStore _state;
    private readonly IAgentJournal _journal;
    private readonly AppCloser _closer;
    private readonly IPowerApi _power;
    private readonly AgentSessionMode _mode;
    private readonly uint _delaySeconds;
    private readonly ILogger<PowerCommandHandler> _logger;

    public PowerCommandHandler(
        ILocalStateStore state,
        IAgentJournal journal,
        AppCloser closer,
        IPowerApi power,
        IOptions<AgentOptions> options,
        ILogger<PowerCommandHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _state = state;
        _journal = journal;
        _closer = closer;
        _power = power;
        _mode = options.Value.SessionMode;
        _delaySeconds = (uint)options.Value.Shutdown.DelaySeconds;
        _logger = logger;
    }

    public IReadOnlyCollection<CommandType> Types { get; } = [CommandType.Shutdown, CommandType.Restart];

    public async Task<CommandHandlerResult> HandleAsync(CommandEnvelope command, CommandOutcomeRecord succeeded, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var restart = command.Type == CommandType.Restart;
        var action = restart ? "Restart" : "Shutdown";
        var current = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
        if (current.State is not (StationState.Ready or StationState.Maintenance or StationState.Blocked))
        {
            AgentLog.CommandNotAllowedInState(_logger, command.Type, command.CommandId, current.State);
            return CommandHandlerResult.Rejected(CommandErrorCodes.NotAllowedInState);
        }

        // 1. Chiusura ordinata delle applicazioni del cliente (WM_CLOSE, attesa, terminazione).
        var closed = await _closer.CloseAllAsync(cancellationToken).ConfigureAwait(false);
        if (!closed.Succeeded)
        {
            // Si spegne comunque: SHUTDOWN_FORCE_OTHERS chiude cio' che resta.
            AgentLog.PowerAppsStillRunning(_logger, action, closed.Remaining);
        }

        // 2. Solo per lo spegnimento: Off e spegnimento ordinato nel journal.
        var previous = current.State;
        if (!restart)
        {
            var applied = await _state.ApplyAsync(StationTrigger.Shutdown, ActorType.Operator, null, cancellationToken).ConfigureAwait(false);
            if (!applied.IsSuccess)
            {
                AgentLog.CommandNotAllowedInState(_logger, command.Type, command.CommandId, applied.State.State);
                return CommandHandlerResult.Rejected(CommandErrorCodes.NotAllowedInState);
            }

            await _journal.MarkCleanShutdownAsync(cancellationToken).ConfigureAwait(false);
        }

        // Mai sul PC di sviluppo (CLAUDE.md regola 6): in CurrentUser nessuna chiamata, indipendentemente da altre impostazioni.
        if (_mode != AgentSessionMode.Wts)
        {
            AgentLog.PowerSimulated(_logger, action);
            return CommandHandlerResult.Succeeded();
        }

        // 3-4. Privilegio e spegnimento.
        var error = _power.EnableShutdownPrivilege();
        if (error == 0)
        {
            var flags = PowerFlags.ForceOthers | (restart ? PowerFlags.Restart : PowerFlags.PowerOff);
            error = _power.InitiateShutdown(_delaySeconds, flags, PowerFlags.PlannedOtherReason);
        }

        if (error == 0)
        {
            AgentLog.PowerInitiated(_logger, action, (int)_delaySeconds);
            return CommandHandlerResult.Succeeded();
        }

        // 5. Errore: flag e stato ripristinati (CancellationToken.None: il ripristino non si interrompe a meta').
        if (!restart)
        {
            await _journal.SetMetaAsync(JournalMetaKeys.CleanShutdown, "0", CancellationToken.None).ConfigureAwait(false);
            await _state.ForceAsync(previous, StationTrigger.Shutdown, CancellationToken.None).ConfigureAwait(false);
        }

        AgentLog.PowerFailed(_logger, action, error);
        return new CommandHandlerResult(CommandOutcome.Failed, CommandErrorCodes.ShutdownFailed, null);
    }
}
