using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Commands;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;

namespace Underdome.Agent.Cleanup;

/// <summary>
/// Passo <c>CleanLauncherData</c> (piano 071, par. 5.4): pulizia delle voci di <c>Agent:Cleanup:LauncherData</c> con
/// <see cref="LauncherDataCleaner"/>; una voce non pulita = <c>launcher-clean-failed</c>. I dati dei launcher dentro il profilo
/// (Epic, Riot, Battle.net, Discord) spariscono con il passo <c>DeleteClientProfile</c>.
/// Piano 078 (m4): prima di cancellare verifica che non resti alcuna sessione del cliente; se ce n'e' una il passo fallisce
/// con <c>launcher-clean-failed</c> senza toccare nulla (il cliente potrebbe ricreare o usare i file durante la pulizia).
/// </summary>
// Req: SC-06, SC-07, SC-09
internal sealed class CleanLauncherDataStep : ICleanupStep
{
    private readonly LauncherDataCleaner _cleaner;
    private readonly IWtsSessions _wts;
    private readonly AgentOptions _options;
    private readonly ILogger<CleanLauncherDataStep> _logger;

    public CleanLauncherDataStep(LauncherDataCleaner cleaner, IWtsSessions wts, IOptions<AgentOptions> options, ILogger<CleanLauncherDataStep> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _cleaner = cleaner;
        _wts = wts;
        _options = options.Value;
        _logger = logger;
    }

    public string Name => CleanupStepNames.CleanLauncherData;

    public async Task<CleanupStepResult> RunAsync(CancellationToken cancellationToken)
    {
        if (_options.SessionMode != AgentSessionMode.Wts)
        {
            AgentLog.CleanupStepSkippedDevMode(_logger, Name);
            return CleanupStepResult.Success;
        }

        var sessions = ClientSessions.Find(_wts, _options.ClientUserName);
        if (sessions.Count > 0)
        {
            AgentLog.LauncherDataClientSessionPresent(_logger, sessions.Count);
            return CleanupStepResult.Failure(CommandErrorCodes.LauncherCleanFailed);
        }

        foreach (var entry in _options.Cleanup.LauncherData)
        {
            if (!await _cleaner.CleanAsync(entry, cancellationToken).ConfigureAwait(false))
            {
                return CleanupStepResult.Failure(CommandErrorCodes.LauncherCleanFailed);
            }
        }

        return CleanupStepResult.Success;
    }
}
