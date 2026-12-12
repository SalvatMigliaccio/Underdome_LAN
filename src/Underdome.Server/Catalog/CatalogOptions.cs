using Microsoft.Extensions.Options;
using Underdome.Server.Hosting;

namespace Underdome.Server.Catalog;

/// <summary>
/// Sezione <c>Catalog</c> (piano 019, par. 5.3; PN-10, FE-11, NF-09, Q49).
/// Nessun valore predefinito nel codice: i valori stanno in <c>appsettings.json</c> e sono validati all'avvio.
/// </summary>
// Req: PN-10, FE-11, NF-09
public sealed class CatalogOptions
{
    public const string SectionName = "Catalog";

    /// <summary>Limite superiore di sicurezza per <see cref="MaxMediaBytes"/> (50 MB).</summary>
    public const long AbsoluteMaxMediaBytes = 50L * 1024 * 1024;

    /// <summary>Limite superiore di sicurezza per <see cref="MaxImageDimensionPx"/>.</summary>
    public const int AbsoluteMaxImageDimensionPx = 16_384;

    /// <summary>Cartella dei media (copertine e loghi), relativa a <c>Storage:DataDirectory</c> o assoluta (coerente con <c>Backup:MediaDirectory</c>).</summary>
    public string MediaDirectory { get; set; } = string.Empty;

    /// <summary>Dimensione massima in byte per una singola immagine caricata (Q49: 5 MB = 5 242 880).</summary>
    public long MaxMediaBytes { get; set; }

    /// <summary>Larghezza o altezza massima in pixel consentita (Q49: 4096).</summary>
    public int MaxImageDimensionPx { get; set; }
}

/// <summary>Validatore all'avvio della sezione <c>Catalog</c> (EventId 1002, codice 3 in caso di errore; D-30, D-31, SC-13, NF-09).</summary>
// Req: PN-10, FE-11, SC-13, NF-09
public sealed class CatalogOptionsValidator : IValidateOptions<CatalogOptions>
{
    private readonly DataPaths _paths;
    private readonly IConfiguration _configuration;

    public CatalogOptionsValidator(DataPaths paths, IConfiguration configuration)
    {
        _paths = paths;
        _configuration = configuration;
    }

    public ValidateOptionsResult Validate(string? name, CatalogOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.MediaDirectory))
        {
            failures.Add("NF-09: Catalog:MediaDirectory e' obbligatorio.");
        }
        else if (options.MediaDirectory.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            failures.Add("NF-09: Catalog:MediaDirectory contiene caratteri di percorso non validi.");
        }
        else
        {
            ValidateMediaDirectoryIsolation(options.MediaDirectory, failures);
        }

        if (options.MaxMediaBytes < 1024 || options.MaxMediaBytes > CatalogOptions.AbsoluteMaxMediaBytes)
        {
            failures.Add($"NF-09: Catalog:MaxMediaBytes deve essere compreso tra 1024 e {CatalogOptions.AbsoluteMaxMediaBytes}.");
        }

        if (options.MaxImageDimensionPx < 1 || options.MaxImageDimensionPx > CatalogOptions.AbsoluteMaxImageDimensionPx)
        {
            failures.Add($"NF-09: Catalog:MaxImageDimensionPx deve essere compreso tra 1 e {CatalogOptions.AbsoluteMaxImageDimensionPx}.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    private void ValidateMediaDirectoryIsolation(string mediaDirectory, List<string> failures)
    {
        var resolvedMedia = NormalizeDirectory(_paths.Resolve(mediaDirectory));
        var dataRoot = NormalizeDirectory(_paths.Root);

        // SC-13 / D-31: MediaDirectory non puo' coincidere con la radice dati ne' esserne genitore.
        if (IsSameOrParent(resolvedMedia, dataRoot))
        {
            failures.Add("SC-13: Catalog:MediaDirectory non puo' coincidere con Storage:DataDirectory o esserne una cartella genitore.");
        }

        CheckProtectedDirectory(resolvedMedia, _configuration["Tls:CertificateDirectory"], "Tls:CertificateDirectory", failures);
        CheckProtectedDirectory(resolvedMedia, _configuration["Panel:Auth:KeysDirectory"], "Panel:Auth:KeysDirectory", failures);

        var dbFile = _configuration["Storage:DatabaseFile"];
        if (!string.IsNullOrWhiteSpace(dbFile))
        {
            var dbDir = Path.GetDirectoryName(_paths.Resolve(dbFile));
            if (!string.IsNullOrWhiteSpace(dbDir) && PathsOverlap(resolvedMedia, NormalizeDirectory(dbDir)))
            {
                failures.Add("SC-13: Catalog:MediaDirectory non puo' sovrapporsi alla cartella di Storage:DatabaseFile.");
            }
        }
    }

    private void CheckProtectedDirectory(
        string resolvedMedia,
        string? configuredRelativeOrAbsolute,
        string settingName,
        List<string> failures)
    {
        if (string.IsNullOrWhiteSpace(configuredRelativeOrAbsolute))
        {
            return;
        }

        var protectedDir = NormalizeDirectory(_paths.Resolve(configuredRelativeOrAbsolute));
        if (PathsOverlap(resolvedMedia, protectedDir))
        {
            failures.Add($"SC-13: Catalog:MediaDirectory non puo' sovrapporsi a {settingName}.");
        }
    }

    private static string NormalizeDirectory(string path)
        => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool PathsOverlap(string a, string b)
        => IsSameOrParent(a, b) || IsSameOrParent(b, a);

    private static bool IsSameOrParent(string candidateParent, string candidateChild)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(candidateParent, candidateChild, comparison))
        {
            return true;
        }

        var prefix = candidateParent + Path.DirectorySeparatorChar;
        return candidateChild.StartsWith(prefix, comparison);
    }
}
