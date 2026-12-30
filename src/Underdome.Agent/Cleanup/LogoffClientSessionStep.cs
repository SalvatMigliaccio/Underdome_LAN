using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Commands;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;

namespace Underdome.Agent.Cleanup;

/// <summary>
/// Passo <c>LogoffClientSession</c> (piano 071, par. 5.2): logout di <b>tutte</b> le sessioni dell'utente cliente, anche
/// disconnesse (<c>WTSEnumerateSessionsW</c> + nome utente → <c>WTSLogoffSession(..., wait: true)</c>), poi controllo ogni 500 ms
/// finche' non ne resta nessuna. Nessuna sessione = riuscito; sessioni rimaste entro il tempo del passo = <c>logoff-failed</c>.
/// Le sessioni di altri utenti (amministratore) non si toccano mai.
/// </summary>
// Req: AG-05, SC-07
internal sealed class LogoffClientSessionStep : ICleanupStep
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    private readonly IWtsSessions _wts;
    private readonly ClientSidGuard _guard;
    private readonly TimeProvider _time;
    private readonly AgentOptions _options;
    private readonly ILogger<LogoffClientSessionStep> _logger;

    public LogoffClientSessionStep(IWtsSessions wts, ClientSidGuard guard, TimeProvider time, IOptions<AgentOptions> options, ILogger<LogoffClientSessionStep> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _wts = wts;
        _guard = guard;
        _time = time;
        _options = options.Value;
        _logger = logger;
    }

    public string Name => CleanupStepNames.LogoffClientSession;

    public async Task<CleanupStepResult> RunAsync(CancellationToken cancellationToken)
    {
        if (_options.SessionMode != AgentSessionMode.Wts)
        {
            AgentLog.CleanupStepSkippedDevMode(_logger, Name);
            return CleanupStepResult.Success;
        }

        var decision = _guard.ResolveAllowedClientSid(Name);
        if (decision.Sid is null)
        {
            return CleanupStepResult.Failure(decision.ErrorCode ?? CommandErrorCodes.ProfileDeleteFailed);
        }

        var deadline = _time.GetUtcNow() + CleanupTiming.Budget(_options.Cleanup.TimeoutFor(Name));
        var sessions = ClientSessions.Find(_wts, _options.ClientUserName);
        if (sessions.Count == 0)
        {
            AgentLog.ClientLogoffNothingToDo(_logger);
            return CleanupStepResult.Success;
        }

        foreach (var session in sessions)
        {
            // WTSLogoffSession con attesa e' bloccante: fuori dal thread del percorso, annullabile dal tempo massimo.
            var error = await Task.Run(() => _wts.Logoff(session.SessionId), cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
            AgentLog.ClientLogoffRequested(_logger, session.SessionId, session.State, error);
        }

        while (true)
        {
            var remaining = ClientSessions.Find(_wts, _options.ClientUserName).Count;
            if (remaining == 0)
            {
                AgentLog.ClientLogoffCompleted(_logger, sessions.Count);
                return CleanupStepResult.Success;
            }

            if (_time.GetUtcNow() >= deadline)
            {
                AgentLog.ClientLogoffTimedOut(_logger, remaining);
                return CleanupStepResult.Failure(CommandErrorCodes.LogoffFailed);
            }

            await Task.Delay(PollInterval, _time, cancellationToken).ConfigureAwait(false);
        }
    }
}
