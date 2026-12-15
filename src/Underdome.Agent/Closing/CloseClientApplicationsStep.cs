using Underdome.Agent.Cleanup;
using Underdome.Agent.Commands;

namespace Underdome.Agent.Closing;

/// <summary>
/// Passo di pulizia <c>CloseClientApplications</c> (piano 045, par. 5.2; primo di <c>Agent:Cleanup:Steps</c>): chiude tutte le
/// applicazioni del cliente; processi rimasti → <c>apps-still-running</c> (postazione Bloccata, SC-10).
/// </summary>
// Req: AG-05, SC-10, AG-10
internal sealed class CloseClientApplicationsStep : ICleanupStep
{
    private readonly AppCloser _closer;

    public CloseClientApplicationsStep(AppCloser closer)
    {
        _closer = closer;
    }

    public string Name => CleanupStepNames.CloseClientApplications;

    public async Task<CleanupStepResult> RunAsync(CancellationToken cancellationToken)
    {
        var result = await _closer.CloseAllAsync(cancellationToken).ConfigureAwait(false);
        return result.Succeeded ? CleanupStepResult.Success : CleanupStepResult.Failure(CommandErrorCodes.AppsStillRunning);
    }
}
