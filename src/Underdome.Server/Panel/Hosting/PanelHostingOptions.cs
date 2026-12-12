using Microsoft.Extensions.Options;

namespace Underdome.Server.Panel.Hosting;

/// <summary>Opzioni per il serving statico della SPA del pannello (<c>Panel</c> in <c>appsettings.json</c>;
/// piano 020, par. 5.2, Q51, NF-09).</summary>
// Req: NF-09, SC-13, SC-14
public sealed class PanelHostingOptions
{
    public const string SectionName = "Panel";

    /// <summary>Se <c>true</c>, serve i file statici e il fallback <c>index.html</c> da <see cref="StaticRoot"/>
    /// quando la cartella esiste su disco.</summary>
    public bool ServeStaticPanel { get; set; } = true;

    /// <summary>Cartella del bundle <c>web/panel/dist</c>: relativa a <see cref="AppContext.BaseDirectory"/>
    /// oppure percorso assoluto (supporta variabili d'ambiente).</summary>
    public string StaticRoot { get; set; } = "panel";

    /// <summary>Risolve <see cref="StaticRoot"/> in un percorso assoluto normalizzato.</summary>
    public string ResolveStaticRoot()
    {
        var expanded = Environment.ExpandEnvironmentVariables(StaticRoot.Trim());
        return Path.IsPathRooted(expanded)
            ? Path.GetFullPath(expanded)
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, expanded));
    }
}

/// <summary>Valida <see cref="PanelHostingOptions"/> all'avvio (HostRunner EventId 1002 / codice 3; NF-09).</summary>
// Req: NF-09
internal sealed class PanelHostingOptionsValidator : IValidateOptions<PanelHostingOptions>
{
    public ValidateOptionsResult Validate(string? name, PanelHostingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.ServeStaticPanel)
        {
            return ValidateOptionsResult.Success;
        }

        if (string.IsNullOrWhiteSpace(options.StaticRoot))
        {
            return ValidateOptionsResult.Fail(
                "NF-09: Panel:StaticRoot e' obbligatorio quando Panel:ServeStaticPanel e' true.");
        }

        var trimmed = options.StaticRoot.Trim();
        if (trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || trimmed.Contains('\0', StringComparison.Ordinal))
        {
            return ValidateOptionsResult.Fail(
                "NF-09: Panel:StaticRoot contiene caratteri di percorso non validi.");
        }

        try
        {
            var resolved = options.ResolveStaticRoot();
            if (string.IsNullOrWhiteSpace(resolved))
            {
                return ValidateOptionsResult.Fail("NF-09: Panel:StaticRoot non valido.");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return ValidateOptionsResult.Fail($"NF-09: Panel:StaticRoot non valido ({ex.Message}).");
        }

        return ValidateOptionsResult.Success;
    }
}
