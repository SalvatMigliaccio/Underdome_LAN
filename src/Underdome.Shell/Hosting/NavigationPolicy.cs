using Underdome.Shell.Configuration;

namespace Underdome.Shell.Hosting;

/// <summary>
/// Politica di navigazione di WebView2 (piano 042, par. 5.3): consentiti solo <c>https://{AppHost}/…</c> e, solo in
/// Development, il server di Vite su <c>http://localhost:&lt;porta&gt;</c>. Ogni altra navigazione (siti esterni, file
/// locali, schemi diversi) si annulla. Funzione pura, verificata dai test (SC-11, SC-12).
/// </summary>
// Req: SC-11, SC-12, AG-06
internal sealed class NavigationPolicy
{
    private readonly string _appHost;
    private readonly Uri? _devServer;

    public NavigationPolicy(ShellOptions options, bool isDevelopment)
    {
        ArgumentNullException.ThrowIfNull(options);
        _appHost = options.AppHost;
        _devServer = isDevelopment ? ParseDevServer(options.DevServerUrl) : null;
    }

    /// <summary>Server di Vite in uso (solo Development e solo se valido), altrimenti <see langword="null"/>.</summary>
    public Uri? DevServer => _devServer;

    /// <summary>Pagina iniziale: il server di Vite in sviluppo, altrimenti il frontend locale.</summary>
    public string StartPage(ShellOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return _devServer is { } dev ? dev.GetLeftPart(UriPartial.Authority) + "/" : options.StartPageUrl;
    }

    /// <summary>Vero se la navigazione verso <paramref name="url"/> è ammessa.</summary>
    public bool IsAllowed(string? url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (IsApp(uri))
        {
            return true;
        }

        return _devServer is { } dev && SameOrigin(uri, dev);
    }

    /// <summary>
    /// Vero se un messaggio del frontend arriva da una pagina ammessa (<c>e.Source</c> che inizia con
    /// <c>https://{AppHost}/</c>, o l'origine del server di Vite in sviluppo).
    /// </summary>
    public bool IsTrustedMessageSource(string? source) => IsAllowed(source);

    private bool IsApp(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && string.IsNullOrEmpty(uri.UserInfo)
        && string.Equals(uri.IdnHost, _appHost, StringComparison.OrdinalIgnoreCase);

    private static bool SameOrigin(Uri uri, Uri origin) =>
        uri.Scheme == origin.Scheme
        && uri.Port == origin.Port
        && string.IsNullOrEmpty(uri.UserInfo)
        && string.Equals(uri.Host, origin.Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>Accetta solo <c>http://localhost:&lt;porta&gt;</c> (con eventuale "/" finale); altrimenti <see langword="null"/>.</summary>
    internal static Uri? ParseDevServer(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri))
        {
            return null;
        }

        var valid = uri.Scheme == Uri.UriSchemeHttp
            && string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            && !uri.IsDefaultPort
            && string.IsNullOrEmpty(uri.UserInfo)
            && uri.AbsolutePath == "/"
            && string.IsNullOrEmpty(uri.Query)
            && string.IsNullOrEmpty(uri.Fragment);
        return valid ? uri : null;
    }
}
