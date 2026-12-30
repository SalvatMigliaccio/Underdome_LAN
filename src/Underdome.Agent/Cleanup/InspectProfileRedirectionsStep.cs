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
/// Passo <c>InspectProfileRedirections</c> (piano 071, par. 5.2; piano 078, par. 5.1 e 5.2). Con la sessione del cliente ancora
/// aperta legge in <c>HKU\&lt;SID&gt;</c> <c>User Shell Folders</c>, <c>Shell Folders</c> ed <c>Environment</c> e controlla:
/// <list type="bullet">
/// <item><c>User Shell Folders</c> e <c>Shell Folders</c>: ogni valore che e' un percorso (anche elementi separati da <c>;</c>),
///   espanso con le variabili ricavate dal profilo (piano 070) e con l'ambiente della macchina, deve stare dentro la cartella del
///   profilo; unica eccezione <c>Fonts</c> = <c>%windir%\Fonts</c>, solo in <c>Shell Folders</c>;</item>
/// <item><c>Environment</c>: solo le variabili di <see cref="CheckedEnvironmentVariables"/> (costante di sicurezza, non
///   configurabile); <c>Path</c>, <c>OneDrive</c> e ogni altro nome si ignorano (decisione del 2026-12-30, I-3).</item>
/// </list>
/// Fuori dal profilo → <c>profile-redirected</c>. Non cancella mai nulla. Hive non caricato (nessuna sessione) → riuscito con
/// <c>Information</c>. Con il salto chiesto dal gestore (<c>RetryCleanup</c> con <c>SkipRedirectionCheck</c>) la guardia del SID
/// gira comunque, poi il passo riesce senza leggere l'hive, con un <c>Warning</c>. Nel log solo chiave e nome del valore, mai il
/// valore.
/// </summary>
// Req: SC-06, AG-05, D-22
internal sealed class InspectProfileRedirectionsStep : ICleanupStep
{
    /// <summary>Chiave delle cartelle conosciute dell'utente (relativa all'hive).</summary>
    public const string UserShellFoldersKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";

    /// <summary>Chiave delle cartelle conosciute gia' espanse (relativa all'hive).</summary>
    public const string ShellFoldersKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders";

    /// <summary>Chiave delle variabili d'ambiente dell'utente (relativa all'hive).</summary>
    public const string EnvironmentKey = "Environment";

    /// <summary>
    /// Variabili di <c>Environment</c> controllate (piano 078, par. 5.1); ogni altro nome si ignora. Costante di sicurezza: nessuna
    /// opzione per cambiarla. <c>USERNAME</c>, <c>USERDOMAIN</c> e <c>LOGONSERVER</c> non sono percorsi e non ci sono.
    /// </summary>
    public static IReadOnlySet<string> CheckedEnvironmentVariables { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "USERPROFILE",
        "APPDATA",
        "LOCALAPPDATA",
        "TEMP",
        "TMP",
        "HOMEDRIVE",
        "HOMEPATH",
        "PUBLIC",
        "HOMESHARE",
    };

    private static readonly HashSet<string> WholeValueVariables = new(StringComparer.OrdinalIgnoreCase)
    {
        "USERPROFILE",
        "APPDATA",
        "LOCALAPPDATA",
        "TEMP",
        "TMP",
    };

    private readonly ClientSidGuard _guard;
    private readonly IUserHiveReader _hive;
    private readonly IClientProfileLocator _profiles;
    private readonly TrustedEnvironment _trusted;
    private readonly SystemFolders _folders;
    private readonly CleanupRunState _runState;
    private readonly AgentOptions _options;
    private readonly ILogger<InspectProfileRedirectionsStep> _logger;

    public InspectProfileRedirectionsStep(
        ClientSidGuard guard,
        IUserHiveReader hive,
        IClientProfileLocator profiles,
        TrustedEnvironment trusted,
        SystemFolders folders,
        CleanupRunState runState,
        IOptions<AgentOptions> options,
        ILogger<InspectProfileRedirectionsStep> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _guard = guard;
        _hive = hive;
        _profiles = profiles;
        _trusted = trusted;
        _folders = folders;
        _runState = runState;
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

        // Piano 078, par. 5.2: salto chiesto dal gestore per questa sola pulizia, dopo la guardia del SID.
        if (_runState.RedirectionCheckSkipCommandId is { } skipCommandId)
        {
            AgentLog.ProfileRedirectionCheckSkipped(_logger, skipCommandId);
            return Task.FromResult(CleanupStepResult.Success);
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
        UserHiveValue? homeDrive = null;
        UserHiveValue? homePath = null;
        foreach (var value in values)
        {
            bool contained;
            if (string.Equals(value.Key, EnvironmentKey, StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(value.Name, "HOMEDRIVE", StringComparison.OrdinalIgnoreCase))
                {
                    homeDrive = value;
                    continue;
                }

                if (string.Equals(value.Name, "HOMEPATH", StringComparison.OrdinalIgnoreCase))
                {
                    homePath = value;
                    continue;
                }

                contained = IsEnvironmentValueContained(value, profile, variables);
            }
            else
            {
                var allowFonts = string.Equals(value.Key, ShellFoldersKey, StringComparison.OrdinalIgnoreCase);
                contained = IsContained(value, profile.ProfileDirectory, variables, allowFonts);
            }

            if (!contained)
            {
                redirected++;
                AgentLog.ProfileRedirected(_logger, value.Key, value.Name);
            }
        }

        if ((homeDrive is not null || homePath is not null) && !IsHomeContained(homeDrive, homePath, profile.ProfileDirectory, variables))
        {
            redirected++;
            AgentLog.ProfileRedirected(_logger, EnvironmentKey, homeDrive is not null && homePath is not null ? "HOMEDRIVE+HOMEPATH" : (homeDrive ?? homePath)!.Name);
        }

        return Task.FromResult(redirected == 0 ? CleanupStepResult.Success : CleanupStepResult.Failure(CommandErrorCodes.ProfileRedirected));
    }

    /// <summary>
    /// Vero se ogni percorso del valore di <c>User Shell Folders</c>/<c>Shell Folders</c> sta dentro <paramref name="profileDirectory"/>
    /// (valori che non sono percorsi: vero). <paramref name="allowFonts"/>: eccezione <c>Fonts</c>, solo per <c>Shell Folders</c>.
    /// </summary>
    internal bool IsContained(UserHiveValue value, string profileDirectory, IReadOnlyDictionary<string, string> variables, bool allowFonts)
    {
        foreach (var part in value.Value.Split(';'))
        {
            var candidate = Expand(part.Trim(), variables);
            if (candidate.Length == 0 || !LooksLikePath(candidate))
            {
                continue;
            }

            if (allowFonts && IsAllowedFonts(value, candidate))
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

    /// <summary>Regole di <see cref="CheckedEnvironmentVariables"/> (esclusi <c>HOMEDRIVE</c>/<c>HOMEPATH</c>, valutati insieme).</summary>
    private bool IsEnvironmentValueContained(UserHiveValue value, ClientProfile profile, IReadOnlyDictionary<string, string> variables)
    {
        if (WholeValueVariables.Contains(value.Name))
        {
            // Valore intero, mai diviso: un ';' rende il valore non verificabile, quindi reindirizzato.
            return !value.Value.Contains(';', StringComparison.Ordinal)
                && IsInsideProfile(Expand(value.Value.Trim(), variables), profile.ProfileDirectory);
        }

        if (string.Equals(value.Name, "PUBLIC", StringComparison.OrdinalIgnoreCase))
        {
            // Deve coincidere con la cartella pubblica ricavata dal registro della macchina (piano 070).
            return !string.IsNullOrWhiteSpace(profile.PublicDirectory)
                && !value.Value.Contains(';', StringComparison.Ordinal)
                && TryLocalFull(Expand(value.Value.Trim(), variables)) is { } full
                && TryFull(profile.PublicDirectory) is { } expected
                && string.Equals(full, expected, StringComparison.OrdinalIgnoreCase);
        }

        if (string.Equals(value.Name, "HOMESHARE", StringComparison.OrdinalIgnoreCase))
        {
            // Cartella di rete: presente e non vuota = reindirizzata.
            return string.IsNullOrWhiteSpace(value.Value);
        }

        // Qualunque altro nome (Path, OneDrive, variabili di giochi e installatori): ignorato (piano 078, I-3).
        return true;
    }

    /// <summary><c>HOMEDRIVE</c> + <c>HOMEPATH</c> (dall'hive o, se uno manca, dal valore ricavato del piano 070) dentro il profilo.</summary>
    private bool IsHomeContained(UserHiveValue? homeDrive, UserHiveValue? homePath, string profileDirectory, IReadOnlyDictionary<string, string> variables)
    {
        var drive = homeDrive?.Value ?? variables["HOMEDRIVE"];
        var path = homePath?.Value ?? variables["HOMEPATH"];
        var combined = Expand(drive.Trim(), variables) + Expand(path.Trim(), variables);
        return !combined.Contains(';', StringComparison.Ordinal) && IsInsideProfile(combined, profileDirectory);
    }

    /// <summary>
    /// Eccezione di <c>Shell Folders\Fonts</c>, che Windows scrive per ogni utente con la cartella dei caratteri di sistema
    /// (<c>%windir%\Fonts</c>, sola lettura per il cliente). Da confermare sul PC pilota.
    /// </summary>
    private bool IsAllowedFonts(UserHiveValue value, string candidate) =>
        string.Equals(value.Name, "Fonts", StringComparison.OrdinalIgnoreCase)
        && _folders.Windows.Length > 0
        && TryFull(candidate) is { } full
        && string.Equals(full, Path.Combine(_folders.Windows, "Fonts"), StringComparison.OrdinalIgnoreCase);

    private static bool LooksLikePath(string value) =>
        value[0] is '\\' or '/' or '%'
        || (value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':');

    private static bool IsInsideProfile(string candidate, string profileDirectory)
    {
        if (TryLocalFull(candidate) is not { } full)
        {
            return false;
        }

        var root = profileDirectory.TrimEnd('\\');
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Percorso completo di <paramref name="candidate"/> se e' locale e assoluto (<c>X:\...</c>), altrimenti <see langword="null"/>:
    /// variabile rimasta non espansa, rete, dispositivo, percorso relativo o vuoto non sono verificabili (= fuori).
    /// </summary>
    private static string? TryLocalFull(string candidate)
    {
        if (candidate.Contains('%', StringComparison.Ordinal)
            || candidate.StartsWith(@"\\", StringComparison.Ordinal)
            || candidate.Contains('/', StringComparison.Ordinal)
            || candidate.Length < 3 || !char.IsAsciiLetter(candidate[0]) || candidate[1] != ':' || candidate[2] != '\\')
        {
            return null;
        }

        return TryFull(candidate);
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
