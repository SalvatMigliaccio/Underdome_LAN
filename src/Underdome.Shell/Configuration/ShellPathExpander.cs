namespace Underdome.Shell.Configuration;

/// <summary>Cartelle note del sistema (piano 051, par. 5.3); interfaccia per i test.</summary>
internal interface IKnownFolders
{
    string ProgramFiles { get; }

    string ProgramData { get; }

    string LocalApplicationData { get; }
}

/// <summary>Cartelle note lette dal sistema con <see cref="Environment.GetFolderPath(Environment.SpecialFolder)"/>, mai dalle variabili d'ambiente.</summary>
internal sealed class SystemKnownFolders : IKnownFolders
{
    public string ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

    public string ProgramData => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    public string LocalApplicationData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
}

/// <summary>
/// Espansione dei percorsi della shell con un elenco chiuso di segnaposti (piano 051, par. 5.3): <c>ProgramFiles</c>,
/// <c>ProgramData</c> e <c>LOCALAPPDATA</c> tra segni di percentuale, risolti dalle cartelle note del sistema. Qualunque altro
/// segnaposto, o un segno di percentuale spaiato, rende il percorso non valido. Nessuna lettura dell'ambiente del processo.
/// </summary>
// Req: NF-09, SC-01
internal sealed class ShellPathExpander
{
    private readonly IKnownFolders _folders;

    public ShellPathExpander(IKnownFolders folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        _folders = folders;
    }

    /// <summary>Espansore con le cartelle note del sistema.</summary>
    public static ShellPathExpander System { get; } = new(new SystemKnownFolders());

    /// <summary>
    /// Percorso espanso; vuoto o solo spazi → stringa vuota (valido). <see langword="false"/> se contiene un segnaposto non
    /// ammesso o un segno di percentuale spaiato.
    /// </summary>
    public bool TryExpand(string? value, out string expanded)
    {
        expanded = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        var text = value.Trim();
        var builder = new global::System.Text.StringBuilder(text.Length);
        var index = 0;
        while (index < text.Length)
        {
            var open = text.IndexOf('%', index);
            if (open < 0)
            {
                builder.Append(text, index, text.Length - index);
                break;
            }

            var close = text.IndexOf('%', open + 1);
            if (close < 0)
            {
                return false;
            }

            var folder = Resolve(text[(open + 1)..close]);
            if (folder is null)
            {
                return false;
            }

            builder.Append(text, index, open - index).Append(folder);
            index = close + 1;
        }

        expanded = builder.ToString();
        return true;
    }

    /// <summary>Percorso espanso, o stringa vuota se non valido (la validazione lo segnala a parte).</summary>
    public string ExpandOrEmpty(string? value) => TryExpand(value, out var expanded) ? expanded : string.Empty;

    private string? Resolve(string name)
    {
        string? folder = null;
        if (string.Equals(name, "ProgramFiles", StringComparison.OrdinalIgnoreCase))
        {
            folder = _folders.ProgramFiles;
        }
        else if (string.Equals(name, "ProgramData", StringComparison.OrdinalIgnoreCase))
        {
            folder = _folders.ProgramData;
        }
        else if (string.Equals(name, "LOCALAPPDATA", StringComparison.OrdinalIgnoreCase))
        {
            folder = _folders.LocalApplicationData;
        }

        // Cartella nota non disponibile: percorso non valido, mai una stringa vuota al posto della cartella.
        return string.IsNullOrEmpty(folder) ? null : folder;
    }
}
