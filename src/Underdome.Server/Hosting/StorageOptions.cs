using System.ComponentModel.DataAnnotations;

namespace Underdome.Server.Hosting;

/// <summary>Sezione <c>Storage</c>: cartella dei dati del server (piano 007, par. 5.4).</summary>
// Req: NF-09 - il percorso viene solo dalla configurazione.
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>Cartella radice dei dati; ammette variabili d'ambiente (<c>%NOME%</c>) e deve
    /// risultare un percorso assoluto dopo l'espansione.</summary>
    [Required(AllowEmptyStrings = false)]
    public string DataDirectory { get; set; } = string.Empty;

    /// <summary>Se vero, la cartella creata dal server riceve un'ACL ristretta (SYSTEM, Administrators,
    /// account del servizio) senza ereditarieta'. <c>false</c> e' ammesso solo in Development (D-31).</summary>
    public bool RestrictAcl { get; set; } = true;

    /// <summary>Il percorso con le variabili d'ambiente espanse.</summary>
    public string ExpandedDataDirectory => Environment.ExpandEnvironmentVariables(DataDirectory ?? string.Empty);

    public static bool HasAbsoluteDataDirectory(StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var expanded = options.ExpandedDataDirectory;
        return !string.IsNullOrWhiteSpace(expanded)
            && !expanded.Contains('%', StringComparison.Ordinal)
            && Path.IsPathFullyQualified(expanded);
    }
}
