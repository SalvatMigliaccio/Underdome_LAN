using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Commands;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;
using Underdome.Agent.Identity;

namespace Underdome.Agent.Cleanup;

/// <summary>
/// Passo <c>DeleteClientProfile</c> (piano 071, par. 5.2, Q116 = A):
/// <list type="number">
/// <item>profilo dal localizzatore del 070 <b>prima</b> dell'eliminazione (cartella verificata dentro <c>ProfilesDirectory</c>);
///   nessuna registrazione = riuscito; registrazione presente ma non verificabile = <c>profile-delete-failed</c>, nulla cancellato;</item>
/// <item><c>DeleteProfileW(sid, cartella)</c> con nuovi tentativi ogni 2 s su <c>ERROR_SHARING_VIOLATION</c>,
///   <c>ERROR_ACCESS_DENIED</c>, <c>ERROR_BUSY</c> fino al tempo del passo; altrimenti <c>profile-delete-failed</c>;</item>
/// <item>cartella catturata rimasta → cancellazione gestita che rimuove i collegamenti senza seguirli, solo dentro quella
///   cartella (<see cref="SafeTreeDeleter"/>);</item>
/// <item>verifica: nessuna <c>ProfileList\&lt;SID&gt;</c> ne' <c>&lt;SID&gt;.bak</c>, cartella assente; altrimenti
///   <c>profile-remnants</c>.</item>
/// </list>
/// </summary>
// Req: SC-07, AG-05, SC-10
internal sealed class DeleteClientProfileStep : ICleanupStep
{
    /// <summary>Attesa tra due tentativi di <c>DeleteProfileW</c>.</summary>
    public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(2);

    private const int ErrorAccessDenied = 5;
    private const int ErrorSharingViolation = 32;
    private const int ErrorBusy = 170;

    private readonly ClientSidGuard _guard;
    private readonly IClientProfileLocator _profiles;
    private readonly IProfileListReader _profileList;
    private readonly IProfileApi _api;
    private readonly CleanupRunState _runState;
    private readonly TimeProvider _time;
    private readonly AgentOptions _options;
    private readonly ILogger<DeleteClientProfileStep> _logger;

    public DeleteClientProfileStep(
        ClientSidGuard guard,
        IClientProfileLocator profiles,
        IProfileListReader profileList,
        IProfileApi api,
        CleanupRunState runState,
        TimeProvider time,
        IOptions<AgentOptions> options,
        ILogger<DeleteClientProfileStep> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _guard = guard;
        _profiles = profiles;
        _profileList = profileList;
        _api = api;
        _runState = runState;
        _time = time;
        _options = options.Value;
        _logger = logger;
    }

    public string Name => CleanupStepNames.DeleteClientProfile;

    public async Task<CleanupStepResult> RunAsync(CancellationToken cancellationToken)
    {
        if (_options.SessionMode != AgentSessionMode.Wts)
        {
            AgentLog.CleanupStepSkippedDevMode(_logger, Name);
            return CleanupStepResult.Success;
        }

        var decision = _guard.ResolveAllowedClientSid(Name);
        if (decision.Sid is not { } sid)
        {
            return CleanupStepResult.Failure(decision.ErrorCode ?? CommandErrorCodes.ProfileDeleteFailed);
        }

        var started = _time.GetUtcNow();
        _runState.MarkProfileDeletionStarted(started);
        var deadline = started + CleanupTiming.Budget(_options.Cleanup.TimeoutFor(Name));
        var sidText = sid.Value;
        var bakKey = sidText + ".bak";

        // Il profilo si cattura prima: dopo l'eliminazione la chiave non c'e' piu' e la cartella non si saprebbe dove sta.
        var profile = _profiles.TryGetProfile(sid);
        var hasKey = _profileList.HasProfileKey(sidText);
        if (profile is null)
        {
            if (!hasKey && !_profileList.HasProfileKey(bakKey))
            {
                AgentLog.ClientProfileAbsent(_logger, sidText);
                return CleanupStepResult.Success;
            }

            // Registrato ma non verificabile (fuori da ProfilesDirectory, collegamento, cartella mancante...): mai cancellare.
            AgentLog.ClientProfileDeleteFailed(_logger, sidText, "unverifiable-profile", 0);
            return CleanupStepResult.Failure(CommandErrorCodes.ProfileDeleteFailed);
        }

        var directory = profile.ProfileDirectory;
        if (directory.Length <= 3 || Path.GetDirectoryName(directory) is null)
        {
            AgentLog.ClientProfileDeleteFailed(_logger, sidText, "unsafe-directory", 0);
            return CleanupStepResult.Failure(CommandErrorCodes.ProfileDeleteFailed);
        }

        if (hasKey)
        {
            var attempts = 0;
            while (true)
            {
                attempts++;
                var error = _api.DeleteProfile(sidText, directory);
                if (error == 0)
                {
                    AgentLog.ClientProfileDeleted(_logger, sidText, attempts);
                    break;
                }

                var retryable = error is ErrorSharingViolation or ErrorAccessDenied or ErrorBusy;
                if (!retryable || _time.GetUtcNow() + RetryInterval > deadline)
                {
                    AgentLog.ClientProfileDeleteFailed(_logger, sidText, retryable ? "retries-exhausted" : "api-error", error);
                    return CleanupStepResult.Failure(CommandErrorCodes.ProfileDeleteFailed);
                }

                AgentLog.ClientProfileDeleteRetry(_logger, sidText, attempts, error);
                await Task.Delay(RetryInterval, _time, cancellationToken).ConfigureAwait(false);
            }
        }

        // Cartella rimasta (anche con DeleteProfileW riuscito): cancellazione gestita, solo dentro la cartella catturata.
        if (SafeTreeDeleter.GetAttributesNoFollow(directory) is not null)
        {
            try
            {
                SafeTreeDeleter.Delete(directory, directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                AgentLog.ClientProfileFolderDeleteError(_logger, sidText, ex.GetType().Name, ex.HResult);
            }
        }

        string? remnant = null;
        if (_profileList.HasProfileKey(sidText))
        {
            remnant = "profile-key";
        }
        else if (_profileList.HasProfileKey(bakKey))
        {
            remnant = "bak-key";
        }
        else if (SafeTreeDeleter.GetAttributesNoFollow(directory) is not null)
        {
            remnant = "folder";
        }

        if (remnant is not null)
        {
            AgentLog.ClientProfileRemnants(_logger, sidText, remnant);
            return CleanupStepResult.Failure(CommandErrorCodes.ProfileRemnants);
        }

        return CleanupStepResult.Success;
    }
}
