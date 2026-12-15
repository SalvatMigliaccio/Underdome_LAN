using System.Buffers;

namespace Underdome.Agent.Catalog;

/// <summary>Forma di un comando di avvio del catalogo.</summary>
internal enum LaunchCommandKind
{
    /// <summary>URI di un launcher consentito (<c>steam://</c>, <c>com.epicgames.launcher://</c>, <c>battlenet://</c>, <c>riotclient://</c>).</summary>
    LauncherUri,

    /// <summary>Percorso assoluto locale <c>X:\…\*.exe</c>.</summary>
    Executable,
}

/// <summary>
/// Controllo locale della forma di <c>LaunchCommand</c> e <c>LaunchArguments</c> (piano 039, par. 5.1): stesse regole del
/// server (piano 019), ripetute come difesa in profondità perché l'agente avvierà il comando come utente cliente (AG-07,
/// SC-03). Elenco chiuso di schemi e di eseguibili vietati: è una regola di sicurezza, non configurazione. Funzione pura.
/// </summary>
// Req: AG-07, SC-03
internal static class LaunchCommandShape
{
    public const int MaxLaunchCommandLength = 512;
    public const int MaxLaunchArgumentsLength = 512;

    /// <summary>Schemi dei launcher ammessi, con il loro prefisso.</summary>
    public static IReadOnlyList<(string Scheme, string Prefix)> AllowedSchemes { get; } =
    [
        ("steam", "steam://"),
        ("com.epicgames.launcher", "com.epicgames.launcher://"),
        ("battlenet", "battlenet://"),
        ("riotclient", "riotclient://"),
    ];

    private static readonly HashSet<string> ForbiddenExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "pwsh", "mshta", "wscript", "cscript", "regsvr32", "rundll32", "certutil", "bitsadmin",
        "msiexec", "wmic", "schtasks", "conhost", "explorer", "forfiles",
    };

    private static readonly SearchValues<char> AllowedUriRemainderChars =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789._~:/?#@!()*+,=%-");

    private static readonly SearchValues<char> InvalidLocalPathChars =
        SearchValues.Create([.. Path.GetInvalidPathChars(), '/', '"', '?', '*', '|', '&', ';', '`', '>', '<']);

    private static readonly SearchValues<char> InvalidFileNameChars = SearchValues.Create(Path.GetInvalidFileNameChars());

    /// <summary>Vero se comando e argomenti hanno una forma ammessa. Non lancia mai eccezioni.</summary>
    /// <param name="command">Comando di avvio.</param>
    /// <param name="arguments">Argomenti (solo per un <c>.exe</c>).</param>
    /// <param name="kind">Forma del comando, se valido.</param>
    /// <param name="error">Motivo tecnico (in inglese, per i log), se non valido.</param>
    public static bool IsValid(string? command, string? arguments, out LaunchCommandKind kind, out string? error)
    {
        kind = LaunchCommandKind.Executable;
        error = ValidateCommand(command, out kind);
        if (error is not null)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(arguments))
        {
            if (kind == LaunchCommandKind.LauncherUri)
            {
                error = "Arguments are not allowed with a launcher URI.";
                return false;
            }

            if (arguments.Length > MaxLaunchArgumentsLength || arguments.Any(char.IsControl))
            {
                error = "The arguments are too long or contain control characters.";
                return false;
            }
        }

        return true;
    }

    /// <summary>Schema del launcher (es. <c>steam</c>) se <paramref name="command"/> inizia con un prefisso ammesso.</summary>
    public static string? TryGetScheme(string? command)
    {
        if (command is null)
        {
            return null;
        }

        foreach (var (scheme, prefix) in AllowedSchemes)
        {
            if (command.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return scheme;
            }
        }

        return null;
    }

    private static string? ValidateCommand(string? command, out LaunchCommandKind kind)
    {
        kind = LaunchCommandKind.Executable;
        if (string.IsNullOrWhiteSpace(command) || command.Length > MaxLaunchCommandLength)
        {
            return "The launch command is empty or too long.";
        }

        if (command.Any(char.IsControl) || command.Trim().Length != command.Length)
        {
            return "The launch command contains control characters or surrounding spaces.";
        }

        if (TryGetScheme(command) is { } scheme)
        {
            kind = LaunchCommandKind.LauncherUri;
            var prefix = AllowedSchemes.First(s => s.Scheme == scheme).Prefix;
            var remainder = command[prefix.Length..];
            return remainder.Length == 0
                || remainder.Contains("..", StringComparison.Ordinal)
                || remainder.AsSpan().ContainsAnyExcept(AllowedUriRemainderChars)
                ? "The launcher URI is incomplete or contains characters that are not allowed."
                : null;
        }

        if (command.Length < 7 || !char.IsAsciiLetter(command[0]) || command[1] != ':' || command[2] != '\\')
        {
            return "The launch command must be an allowed launcher URI or an absolute local path to an .exe.";
        }

        if (command.IndexOf(':', 2) >= 0 || command.AsSpan().IndexOfAny(InvalidLocalPathChars) >= 0)
        {
            return "The launch command contains characters that are not allowed.";
        }

        if (command.Contains(".exe ", StringComparison.OrdinalIgnoreCase) || !command.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return "The launch command must point to an .exe without inline arguments.";
        }

        var segments = command[3..].Split('\\');
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (segment.Length == 0 || segment is "." or ".." || segment.AsSpan().IndexOfAny(InvalidFileNameChars) >= 0)
            {
                return "The launch command contains invalid path segments.";
            }

            if (i < segments.Length - 1 && segment.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return "The launch command contains an intermediate executable segment.";
            }
        }

        var name = Path.GetFileNameWithoutExtension(segments[^1]);
        return string.IsNullOrWhiteSpace(name) || ForbiddenExecutables.Contains(name)
            ? "The executable is not allowed."
            : null;
    }
}
