using Microsoft.Extensions.Logging;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;

namespace Underdome.Agent.Cleanup;

/// <summary>
/// Regole delle voci di <c>Agent:Cleanup:LauncherData</c> (piano 071, par. 5.4), usate dal validatore (codice 3) e, come difesa in
/// profondita', da <see cref="LauncherDataCleaner"/>. Motivi brevi in italiano, mai nomi di file trovati.
/// </summary>
// Req: SC-06, SC-07, NF-09
internal static class LauncherDataRules
{
    /// <summary>Lunghezza massima del nome di un launcher.</summary>
    public const int MaxLauncherNameLength = 64;

    private static readonly char[] Wildcards = ['*', '?'];

    /// <summary>Nome semplice: 1-64 caratteri, nessun carattere di controllo, nessun separatore.</summary>
    public static bool IsValidLauncherName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.Length <= MaxLauncherNameLength
        && !name.Any(c => char.IsControl(c) || c is '\\' or '/' or ':');

    /// <summary>
    /// Motivo per cui <paramref name="root"/> (gia' espansa) non e' una cartella ammessa, o <see langword="null"/>: assoluta,
    /// locale (<c>X:\...</c>), normalizzata, non radice di un'unita', non dentro <c>Windows</c> o <paramref name="agentDataRoot"/>,
    /// non uguale o dentro <c>ProgramData</c> e <c>ProfilesDirectory</c> (piano 078, M-1), non uguale a <c>Program Files</c> o
    /// <c>Program Files (x86)</c> (Steam e Ubisoft Connect stanno dentro).
    /// </summary>
    public static string? CheckRoot(string? root, SystemFolders folders, string agentDataRoot)
    {
        ArgumentNullException.ThrowIfNull(folders);
        if (string.IsNullOrWhiteSpace(root))
        {
            return "vuoto";
        }

        if (root.Contains('%', StringComparison.Ordinal) || root.Any(char.IsControl))
        {
            return "variabile non espansa o carattere non valido";
        }

        if (root.StartsWith(@"\\", StringComparison.Ordinal) || root.Contains('/', StringComparison.Ordinal))
        {
            return "percorso non locale";
        }

        if (root.Length < 3 || !char.IsAsciiLetter(root[0]) || root[1] != ':' || root[2] != '\\' || !Path.IsPathFullyQualified(root))
        {
            return "percorso non assoluto";
        }

        var trimmed = Trim(root);
        if (!string.Equals(Path.GetFullPath(trimmed), trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return "percorso non normalizzato";
        }

        if (trimmed.Length <= 3)
        {
            return "radice di un'unita'";
        }

        if (IsSameOrInside(trimmed, folders.Windows))
        {
            return "dentro la cartella di Windows";
        }

        if (IsSameOrInside(trimmed, agentDataRoot))
        {
            return "dentro i dati dell'agente";
        }

        if (IsInsideProtectedRoot(trimmed, folders))
        {
            return "dentro ProgramData o la cartella dei profili";
        }

        string[] system = [folders.ProgramFiles, folders.ProgramFilesX86];
        return system.Any(folder => !string.IsNullOrWhiteSpace(folder) && Path.IsPathFullyQualified(folder)
                && string.Equals(Trim(Path.GetFullPath(folder)), trimmed, StringComparison.OrdinalIgnoreCase))
            ? "cartella di sistema"
            : null;
    }

    /// <summary>
    /// Vero se <paramref name="root"/> (assoluta, normalizzata) coincide con <c>ProgramData</c> o <c>ProfilesDirectory</c> o sta
    /// dentro (piano 078, M-1): cartelle condivise o di altri utenti, mai da pulire con schemi. Validatore e difesa in profondita' di
    /// <see cref="LauncherDataCleaner"/>.
    /// </summary>
    public static bool IsInsideProtectedRoot(string root, SystemFolders folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        return IsSameOrInside(root, folders.ProgramData) || IsSameOrInside(root, folders.ProfilesDirectory);
    }

    /// <summary>
    /// Motivo per cui <paramref name="pattern"/> non e' uno schema ammesso, o <see langword="null"/>: relativo, segmenti separati da
    /// <c>\</c>, nessun segmento vuoto, <c>.</c> o <c>..</c>, nessun carattere vietato nei nomi di file (<c>:</c> compresi),
    /// <c>*</c> e <c>?</c> solo nell'ultimo segmento, mai uno schema fatto solo di caratteri jolly (cancellerebbe tutta la cartella).
    /// </summary>
    public static string? CheckPattern(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return "vuoto";
        }

        if (pattern.StartsWith('\\') || pattern.Contains('/', StringComparison.Ordinal) || pattern.Contains(':', StringComparison.Ordinal))
        {
            return "non relativo";
        }

        var segments = pattern.Split('\\');
        var invalid = Path.GetInvalidFileNameChars().Where(c => c is not '*' and not '?').ToArray();
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (segment.Length == 0 || segment != segment.Trim())
            {
                return "segmento vuoto o con spazi ai bordi";
            }

            if (segment is "." or ".." || segment.EndsWith('.'))
            {
                return "segmento '.' o '..'";
            }

            if (segment.IndexOfAny(invalid) >= 0)
            {
                return "carattere non valido";
            }

            if (i < segments.Length - 1 && segment.IndexOfAny(Wildcards) >= 0)
            {
                return "caratteri jolly fuori dall'ultimo segmento";
            }
        }

        if (segments.Length == 1 && segments[0].All(c => c is '*' or '?' or '.'))
        {
            return "solo caratteri jolly";
        }

        return null;
    }

    /// <summary>Vero se l'ultimo segmento contiene caratteri jolly.</summary>
    public static bool HasWildcard(string segment) => segment.IndexOfAny(Wildcards) >= 0;

    private static bool IsSameOrInside(string path, string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder))
        {
            return false;
        }

        var root = Trim(Path.GetFullPath(folder));
        return string.Equals(path, root, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string Trim(string path) => path.Length > 3 ? path.TrimEnd(Path.DirectorySeparatorChar) : path;
}

/// <summary>
/// Pulizia dei file di accesso dei launcher fuori dal profilo (piano 071, par. 5.4): per ogni voce, se <c>Root</c> esiste, cancella
/// solo gli elementi che corrispondono agli schemi configurati, sotto <c>Root</c>, senza seguire i collegamenti
/// (<see cref="SafeTreeDeleter"/>). Launcher non installato (cartella o un suo antenato assente) = voce saltata con
/// <c>Information</c>. <c>Root</c> dentro <c>ProgramData</c> o la cartella dei profili, o un antenato di <c>Root</c> (compresa) che e'
/// un collegamento → voce fallita senza cancellare nulla (piano 078, M-1). Errore → un nuovo tentativo dopo 1 s → fallimento. Nel log
/// nome del launcher e schema, mai i nomi dei file trovati.
/// </summary>
// Req: SC-06, SC-07, SC-09, NF-09
internal sealed class LauncherDataCleaner
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    private readonly TimeProvider _time;
    private readonly SystemFolders _folders;
    private readonly ILogger<LauncherDataCleaner> _logger;

    public LauncherDataCleaner(TimeProvider time, SystemFolders folders, ILogger<LauncherDataCleaner> logger)
    {
        _time = time;
        _folders = folders;
        _logger = logger;
    }

    /// <summary>Vero se la voce e' pulita (o il launcher non e' installato).</summary>
    public async Task<bool> CleanAsync(AgentLauncherDataOptions entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var launcher = LauncherDataRules.IsValidLauncherName(entry.Launcher) ? entry.Launcher : "?";
        var root = entry.ExpandedRoot;
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) || root.StartsWith(@"\\", StringComparison.Ordinal) || Path.GetFullPath(root).Length <= 3)
        {
            AgentLog.LauncherDataInvalid(_logger, launcher, "root");
            return false;
        }

        root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        if (LauncherDataRules.IsInsideProtectedRoot(root, _folders))
        {
            // Difesa in profondita' (piano 078, M-1): il validatore lo rifiuta gia' con il codice 3.
            AgentLog.LauncherDataInvalid(_logger, launcher, "root-protected");
            return false;
        }

        switch (CheckRootChain(root, out var linkedDepth))
        {
            case RootChain.Missing:
                AgentLog.LauncherDataSkipped(_logger, launcher);
                return true;
            case RootChain.Linked:
                AgentLog.LauncherDataRootLinked(_logger, launcher, linkedDepth);
                return false;
            case RootChain.NotADirectory:
                AgentLog.LauncherDataInvalid(_logger, launcher, "root-not-a-directory");
                return false;
            default:
                break;
        }

        foreach (var pattern in entry.Patterns)
        {
            if (LauncherDataRules.CheckPattern(pattern) is not null)
            {
                AgentLog.LauncherDataInvalid(_logger, launcher, "pattern");
                return false;
            }

            if (!await CleanPatternWithRetryAsync(launcher, root, pattern, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        return true;
    }

    private async Task<bool> CleanPatternWithRetryAsync(string launcher, string root, string pattern, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var outcome = CleanPattern(root, pattern);
                if (outcome < 0)
                {
                    AgentLog.LauncherDataLinkInPath(_logger, launcher, pattern);
                    return false;
                }

                AgentLog.LauncherDataCleaned(_logger, launcher, pattern, outcome);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 2)
                {
                    AgentLog.LauncherDataCleanFailed(_logger, launcher, pattern, ex.GetType().Name, ex.HResult);
                    return false;
                }

                await Task.Delay(RetryDelay, _time, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private enum RootChain
    {
        Ok,
        Missing,
        Linked,
        NotADirectory,
    }

    /// <summary>
    /// Piano 078, M-1: ogni antenato di <paramref name="root"/>, dalla prima cartella sotto la radice dell'unita' fino a
    /// <paramref name="root"/> compresa, letto senza seguire i collegamenti. <paramref name="depth"/>: profondita' (1 = prima
    /// cartella sotto la radice) del primo collegamento trovato.
    /// </summary>
    private static RootChain CheckRootChain(string root, out int depth)
    {
        depth = 0;
        var drive = Path.GetPathRoot(root)!;
        var current = drive;
        foreach (var segment in root[drive.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            depth++;
            current = Path.Combine(current, segment);
            if (SafeTreeDeleter.GetAttributesNoFollow(current) is not { } attributes)
            {
                return RootChain.Missing;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                return RootChain.Linked;
            }

            if ((attributes & FileAttributes.Directory) == 0)
            {
                return RootChain.NotADirectory;
            }
        }

        return RootChain.Ok;
    }

    /// <summary>Elementi cancellati, oppure -1 se un segmento intermedio e' un collegamento (mai seguito).</summary>
    private static int CleanPattern(string root, string pattern)
    {
        var segments = pattern.Split('\\');
        var current = root;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            current = Path.Combine(current, segments[i]);
            if (SafeTreeDeleter.GetAttributesNoFollow(current) is not { } attributes)
            {
                return 0;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                return -1;
            }

            if ((attributes & FileAttributes.Directory) == 0)
            {
                return 0;
            }
        }

        var last = segments[^1];
        List<string> matches;
        if (LauncherDataRules.HasWildcard(last))
        {
            matches = [.. Directory.EnumerateFileSystemEntries(current, last, new EnumerationOptions
            {
                RecurseSubdirectories = false,
                AttributesToSkip = 0,
                IgnoreInaccessible = false,
                MatchType = MatchType.Simple,
                MatchCasing = MatchCasing.CaseInsensitive,
                ReturnSpecialDirectories = false,
            })];
        }
        else
        {
            var candidate = Path.Combine(current, last);
            matches = SafeTreeDeleter.GetAttributesNoFollow(candidate) is null ? [] : [candidate];
        }

        var deleted = 0;
        foreach (var match in matches)
        {
            // Mai la radice stessa: solo elementi strettamente dentro Root.
            if (!SafeTreeDeleter.IsInside(match, root) || string.Equals(Path.GetFullPath(match).TrimEnd(Path.DirectorySeparatorChar), root, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            SafeTreeDeleter.Delete(match, root);
            deleted++;
        }

        return deleted;
    }
}
