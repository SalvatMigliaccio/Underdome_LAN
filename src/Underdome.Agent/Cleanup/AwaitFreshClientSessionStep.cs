using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Commands;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;
using Underdome.Agent.Identity;

namespace Underdome.Agent.Cleanup;

/// <summary>
/// Passo <c>AwaitFreshClientSession</c> (piano 071, par. 5.2, Q117 = A): attende una sessione attiva del cliente (accesso
/// automatico del 072) con profilo valido, non temporaneo e con cartella creata dopo l'inizio di <c>DeleteClientProfile</c>
/// (tolleranza 5 s; senza quel passo, dopo l'inizio della pulizia). Profilo temporaneo = <c>temporary-profile</c>; nessuna
/// sessione con profilo nuovo entro il tempo del passo = <c>fresh-session-timeout</c>. Controllo ogni
/// <c>Agent:Session:PollIntervalMilliseconds</c>.
/// </summary>
// Req: CV-02, SC-07
internal sealed class AwaitFreshClientSessionStep : ICleanupStep
{
    /// <summary>Tolleranza tra l'orologio del passo e la data di creazione della cartella.</summary>
    public static readonly TimeSpan CreationTolerance = TimeSpan.FromSeconds(5);

    private readonly ClientSidGuard _guard;
    private readonly IWtsSessions _wts;
    private readonly IClientProfileLocator _profiles;
    private readonly CleanupRunState _runState;
    private readonly TimeProvider _time;
    private readonly AgentOptions _options;
    private readonly ILogger<AwaitFreshClientSessionStep> _logger;

    public AwaitFreshClientSessionStep(
        ClientSidGuard guard,
        IWtsSessions wts,
        IClientProfileLocator profiles,
        CleanupRunState runState,
        TimeProvider time,
        IOptions<AgentOptions> options,
        ILogger<AwaitFreshClientSessionStep> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _guard = guard;
        _wts = wts;
        _profiles = profiles;
        _runState = runState;
        _time = time;
        _options = options.Value;
        _logger = logger;
    }

    public string Name => CleanupStepNames.AwaitFreshClientSession;

    public async Task<CleanupStepResult> RunAsync(CancellationToken cancellationToken)
    {
        if (_options.SessionMode != AgentSessionMode.Wts)
        {
            AgentLog.CleanupStepSkippedDevMode(_logger, Name);
            return CleanupStepResult.Success;
        }

        var decision = _guard.ResolveAllowedClientSid(Name, useClientSession: true);
        if (decision.Sid is not { } sid)
        {
            return CleanupStepResult.Failure(decision.ErrorCode ?? CommandErrorCodes.ProfileDeleteFailed);
        }

        var now = _time.GetUtcNow();
        var threshold = (_runState.ProfileDeletionStartedUtc ?? _runState.CleanupStartedUtc ?? now) - CreationTolerance;
        var deadline = now + CleanupTiming.Budget(_options.Cleanup.TimeoutFor(Name));
        var interval = TimeSpan.FromMilliseconds(Math.Max(100, _options.Session.PollIntervalMilliseconds));
        var oldProfileLogged = false;

        while (true)
        {
            var active = ClientSessions.Find(_wts, _options.ClientUserName).Any(s => s.State == WtsSessionState.Active);
            if (active && _profiles.TryGetProfile(sid) is { } profile)
            {
                if (profile.IsTemporary)
                {
                    AgentLog.FreshSessionTemporaryProfile(_logger, sid.Value);
                    return CleanupStepResult.Failure(CommandErrorCodes.TemporaryProfile);
                }

                if (profile.DirectoryCreatedUtc is { } created && created >= threshold)
                {
                    AgentLog.FreshSessionReady(_logger, sid.Value);
                    return CleanupStepResult.Success;
                }

                if (!oldProfileLogged)
                {
                    oldProfileLogged = true;
                    AgentLog.FreshSessionOldProfile(_logger, sid.Value);
                }
            }

            if (_time.GetUtcNow() >= deadline)
            {
                AgentLog.FreshSessionTimedOut(_logger, active);
                return CleanupStepResult.Failure(CommandErrorCodes.FreshSessionTimeout);
            }

            await Task.Delay(interval, _time, cancellationToken).ConfigureAwait(false);
        }
    }
}
