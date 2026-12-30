using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Commands;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;
using Underdome.Agent.Identity;
using Underdome.Agent.Launching;

namespace Underdome.Agent.Cleanup;

/// <summary>
/// Passo <c>InspectProfileRedirections</c> (piano 071, par. 5.2, Q118 = A). Con la sessione del cliente ancora aperta legge in
/// <c>HKU\&lt;SID&gt;</c> <c>User Shell Folders</c>, <c>Shell Folders</c> ed <c>Environment</c>: ogni valore che e' un percorso
/// (anche elementi di elenchi separati da <c>;</c>), dopo l'espansione con le variabili ricavate dal profilo (piano 070) e con
/// l'ambiente della macchina, deve stare dentro la cartella del profilo. Altrimenti <c>profile-redirected</c>. Non cancella mai
/// nulla. Hive non caricato (nessuna sessione) → riuscito con <c>Information</c>. Nel log solo chiave e nome del valore, mai il
/// valore.
/// </summary>
// Req: SC-06, AG-05
internal sealed class InspectProfileRedirectionsStep : ICleanupStep
{
    private readonly ClientSidGuard _guard;
    private readonly IUserHiveReader _hive;
    private readonly IClientProfileLocator _profiles;
    private readonly TrustedEnvironment _trusted;
    private readonly SystemFolders _folders;
    private readonly AgentOptions _options;
    private readonly ILogger<InspectProfileRedirectionsStep> _logger;

    public InspectProfileRedirectionsStep(
        ClientSidGuard guard,
        IUserHiveReader hive,
        IClientProfileLocator profiles,
        TrustedEnvironment trusted,
        SystemFolders folders,
        IOptions<AgentOptions> options,
        ILogger<InspectProfileRedirectionsStep> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _guard = guard;
        _hive = hive;
        _profiles = profiles;
        _trusted = trusted;
        _folders = folders;
        _options = options.Value;
        _logger = logger;
    }

    public string Name => CleanupStepNames.InspectProfileRedirections;

    public Task<CleanupStepResult> RunAsync(CancellationToken cancellationToken)
    {
        if (_options.SessionMode != AgentSessionMode.Wts)
        {
            AgentLog.CleanupStepSkippedDevMode(_logger, Name);
            return Task.FromResult(CleanupStepResult.Success);
        }

        var decision = _guard.ResolveAllowedClientSid(Name, useClientSession: true);
        if (decision.Sid is not { } sid)
        {
            return Task.FromResult(CleanupStepResult.Failure(decision.ErrorCode ?? CommandErrorCodes.ProfileDeleteFailed));
        }

        var values = _hive.ReadRedirectionValues(sid.Value);
        if (values is null)
        {
            AgentLog.ProfileHiveNotLoaded(_logger, sid.Value);
            return Task.FromResult(CleanupStepResult.Success);
        }

        if (_profiles.TryGetProfile(sid) is not { } profile)
        {
            // Senza un profilo verificato non si puo' dire che le cartelle stiano dentro: reindirizzamento non verificabile.
            AgentLog.ProfileRedirected(_logger, "ProfileList", "ProfileImagePath");
            return Task.FromResult(CleanupStepResult.Failure(CommandErrorCodes.ProfileRedirected));
        }

        var variables = ChildEnvironment.DeriveProfileVariables(profile.ProfileDirectory, profile.PublicDirectory, _options.ClientUserName.Trim(), Environment.MachineName);
        var redirected = 0;
        foreach (var value in values)
        {
            if (!IsContained(value, profile.ProfileDirectory, variables))
            {
                redirected++;
                AgentLog.ProfileRedirected(_logger, value.Key, value.Name);
            }
        }

        return Task.FromResult(redirected == 0 ? CleanupStepResult.Success : CleanupStepResult.Failure(CommandErrorCodes.ProfileRedirected));
    }

    /// <summary>Vero se ogni percorso del valore sta dentro <paramref name="profileDirectory"/> (valori che non sono percorsi: vero).</summary>
    internal bool IsContained(UserHiveValue value, string profileDirectory, IReadOnlyDictionary<string, string> variables)
    {
        foreach (var part in value.Value.Split(';'))
        {
            var candidate = Expand(part.Trim(), variables);
            if (candidate.Length == 0 || !LooksLikePath(candidate))
            {
                continue;
            }

            if (IsAllowedSystemValue(value, candidate))
            {
                continue;
            }

            if (!IsInsideProfile(candidate, profileDirectory))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Unica eccezione: <c>Shell Folders\Fonts</c>, che Windows scrive per ogni utente con la cartella dei caratteri di sistema
    /// (<c>%windir%\Fonts</c>, sola lettura per il cliente). Da confermare sul PC pilota.
    /// </summary>
    private bool IsAllowedSystemValue(UserHiveValue value, string candidate) =>
        string.Equals(value.Name, "Fonts", StringComparison.OrdinalIgnoreCase)
        && _folders.Windows.Length > 0
        && TryFull(candidate) is { } full
        && string.Equals(full, Path.Combine(_folders.Windows, "Fonts"), StringComparison.OrdinalIgnoreCase);

    private static bool LooksLikePath(string value) =>
        value[0] is '\\' or '/' or '%'
        || (value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':');

    private static bool IsInsideProfile(string candidate, string profileDirectory)
    {
        // Variabile rimasta non espansa, rete, dispositivo o percorso relativo all'unita': non verificabile = fuori.
        if (candidate.Contains('%', StringComparison.Ordinal)
            || candidate.StartsWith(@"\\", StringComparison.Ordinal)
            || candidate.Contains('/', StringComparison.Ordinal)
            || candidate.Length < 3 || !char.IsAsciiLetter(candidate[0]) || candidate[1] != ':' || candidate[2] != '\\')
        {
            return false;
        }

        if (TryFull(candidate) is not { } full)
        {
            return false;
        }

        var root = profileDirectory.TrimEnd('\\');
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static string? TryFull(string candidate)
    {
        try
        {
            var full = Path.GetFullPath(candidate);
            return full.Length > 3 ? full.TrimEnd('\\') : full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>Espande <c>%NOME%</c> con le variabili ricavate dal profilo, poi con l'ambiente della macchina; le altre restano.</summary>
    private string Expand(string value, IReadOnlyDictionary<string, string> variables)
    {
        if (!value.Contains('%', StringComparison.Ordinal))
        {
            return value;
        }

        var builder = new StringBuilder();
        var index = 0;
        while (index < value.Length)
        {
            var start = value.IndexOf('%', index);
            var end = start < 0 ? -1 : value.IndexOf('%', start + 1);
            if (start < 0 || end < 0)
            {
                builder.Append(value, index, value.Length - index);
                break;
            }

            builder.Append(value, index, start - index);
            var name = value.Substring(start + 1, end - start - 1);
            if (name.Length > 0 && variables.TryGetValue(name, out var derived))
            {
                builder.Append(derived);
            }
            else if (name.Length > 0 && !ChildEnvironment.ProfileDerivedVariables.Contains(name)
                && _trusted.Values.TryGetValue(name, out var machine) && !string.IsNullOrEmpty(machine))
            {
                builder.Append(machine);
            }
            else
            {
                builder.Append(value, start, end - start + 1);
            }

            index = end + 1;
        }

        return builder.ToString();
    }
}
