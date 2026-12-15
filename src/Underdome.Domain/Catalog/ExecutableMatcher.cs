using System.Diagnostics.CodeAnalysis;

namespace Underdome.Domain.Catalog;

/// <summary>Forma di un matcher degli eseguibili (piano 034, par. 5.3; Q65).</summary>
// Req: AG-09, TR-03
public enum ExecutableMatcherKind
{
    /// <summary>Solo il nome del file dell'immagine, ad esempio <c>FortniteClient-Win64-Shipping.exe</c>.</summary>
    FileName,

    /// <summary>Percorso assoluto locale di un <c>.exe</c>, ad esempio <c>D:\Games\LoL\Game\League of Legends.exe</c>.</summary>
    FullPath,

    /// <summary>Cartella assoluta locale terminata da <c>\</c>: qualunque <c>.exe</c> al suo interno, anche in sottocartelle.</summary>
    Folder,
}

/// <summary>
/// Matcher di un eseguibile del catalogo: riconosce i processi di una voce (AG-09, TR-03). Tre forme, senza
/// caratteri jolly, confronto senza distinzione di maiuscole (piano 034, par. 5.3; Q65). Funzione pura.
/// </summary>
// Req: AG-09, TR-03
public sealed record ExecutableMatcher
{
    /// <summary>Lunghezza massima di un matcher (allineata al server).</summary>
    public const int MaxLength = 260;

    private const string ExeExtension = ".exe";
    private const string ExtendedPathPrefix = @"\\?\";

    private ExecutableMatcher(ExecutableMatcherKind kind, string value)
    {
        Kind = kind;
        Value = value;
    }

    /// <summary>Forma del matcher.</summary>
    public ExecutableMatcherKind Kind { get; }

    /// <summary>Testo del matcher, così come è stato accettato.</summary>
    public string Value { get; }

    /// <summary>Se il confronto richiede il percorso completo del processo (<see cref="ExecutableMatcherKind.FullPath"/> e <see cref="ExecutableMatcherKind.Folder"/>).</summary>
    public bool RequiresPath => Kind != ExecutableMatcherKind.FileName;

    /// <summary>Interpreta un matcher. Non lancia mai eccezioni.</summary>
    /// <param name="raw">Testo del matcher.</param>
    /// <param name="matcher">Matcher valido, se la funzione restituisce <c>true</c>.</param>
    /// <param name="error">Motivo tecnico del rifiuto (in inglese, per i log), se la funzione restituisce <c>false</c>.</param>
    public static bool TryParse(string? raw, [NotNullWhen(true)] out ExecutableMatcher? matcher, out string? error)
    {
        matcher = null;
        error = Validate(raw, out var kind);
        if (error is not null)
        {
            return false;
        }

        matcher = new ExecutableMatcher(kind, raw!);
        return true;
    }

    /// <summary>Se il processo corrisponde al matcher. Input vuoti o mancanti danno <c>false</c>, mai eccezioni.</summary>
    /// <param name="processFileName">Nome del file dell'immagine del processo.</param>
    /// <param name="processFullPath">Percorso completo dell'immagine, se noto.</param>
    public bool Matches(string processFileName, string? processFullPath)
    {
        if (Kind == ExecutableMatcherKind.FileName)
        {
            return !string.IsNullOrEmpty(processFileName)
                && string.Equals(Value, processFileName, StringComparison.OrdinalIgnoreCase);
        }

        var path = NormalizeProcessPath(processFullPath);
        if (path is null)
        {
            return false;
        }

        return Kind == ExecutableMatcherKind.FullPath
            ? string.Equals(Value, path, StringComparison.OrdinalIgnoreCase)
            : path.Length > Value.Length
                && path.StartsWith(Value, StringComparison.OrdinalIgnoreCase)
                && path.EndsWith(ExeExtension, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Restituisce null se valido, altrimenti il motivo del rifiuto.</summary>
    private static string? Validate(string? raw, out ExecutableMatcherKind kind)
    {
        kind = ExecutableMatcherKind.FileName;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "The matcher is empty.";
        }

        if (raw.Length > MaxLength)
        {
            return $"The matcher is longer than {MaxLength} characters.";
        }

        if (raw.Contains('/', StringComparison.Ordinal))
        {
            return "Use '\\' as path separator.";
        }

        var isPath = raw.Contains('\\', StringComparison.Ordinal) || raw.Contains(':', StringComparison.Ordinal);
        if (!isPath)
        {
            return ValidateSegment(raw) ?? ValidateExe(raw);
        }

        // Percorso: X:\ assoluto locale, niente UNC, niente relativi, niente flussi alternativi.
        if (raw.Length < 3 || !char.IsAsciiLetter(raw[0]) || raw[1] != ':' || raw[2] != '\\')
        {
            return "A path must be an absolute local path like 'D:\\Games\\game.exe'.";
        }

        var isFolder = raw.EndsWith('\\');
        var rest = raw[3..];
        if (isFolder)
        {
            rest = rest.Length == 0 ? rest : rest[..^1];
        }

        if (rest.Length > 0)
        {
            var segments = rest.Split('\\');
            foreach (var segment in segments)
            {
                if (ValidateSegment(segment) is { } segmentError)
                {
                    return segmentError;
                }
            }

            if (!isFolder && ValidateExe(segments[^1]) is { } exeError)
            {
                return exeError;
            }
        }
        else if (!isFolder)
        {
            return "A path must end with an '.exe' file name or with '\\' for a folder.";
        }

        kind = isFolder ? ExecutableMatcherKind.Folder : ExecutableMatcherKind.FullPath;
        return null;
    }

    private static string? ValidateSegment(string segment)
    {
        if (segment.Length == 0)
        {
            return "The path contains an empty segment ('\\\\').";
        }

        if (segment is "." or "..")
        {
            return "Relative segments ('.' and '..') are not allowed.";
        }

        if (segment[0] == ' ' || segment[^1] == ' ' || segment[^1] == '.')
        {
            return "A name cannot start or end with a space or end with a dot.";
        }

        foreach (var c in segment)
        {
            if (c < 32 || c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*')
            {
                return "The matcher contains wildcards or characters not valid in a file name.";
            }
        }

        return null;
    }

    private static string? ValidateExe(string fileName) =>
        fileName.Length > ExeExtension.Length && fileName.EndsWith(ExeExtension, StringComparison.OrdinalIgnoreCase)
            ? null
            : "The file name must end with '.exe'.";

    /// <summary>
    /// Percorso del processo con separatori <c>\</c>, senza prefisso <c>\\?\</c> e senza <c>\</c> doppi;
    /// null se vuoto o con segmenti relativi.
    /// </summary>
    private static string? NormalizeProcessPath(string? processFullPath)
    {
        if (string.IsNullOrWhiteSpace(processFullPath))
        {
            return null;
        }

        var path = processFullPath.Replace('/', '\\');
        if (path.StartsWith(ExtendedPathPrefix, StringComparison.Ordinal))
        {
            path = path[ExtendedPathPrefix.Length..];
        }

        while (path.Contains(@"\\", StringComparison.Ordinal))
        {
            path = path.Replace(@"\\", @"\", StringComparison.Ordinal);
        }

        foreach (var segment in path.Split('\\'))
        {
            if (segment is "." or "..")
            {
                return null;
            }
        }

        return path;
    }
}
