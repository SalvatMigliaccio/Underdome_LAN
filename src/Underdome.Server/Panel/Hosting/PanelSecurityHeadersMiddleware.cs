namespace Underdome.Server.Panel.Hosting;

/// <summary>
/// Applica gli header di sicurezza HTTP e la Content-Security-Policy rigorosa senza <c>'unsafe-inline'</c>
/// a tutte le risposte HTTP (piano 020, par. 5.2, Q51; SC-13, SC-14, nota M1).
/// Non sovrascrive una CSP gia' impostata da endpoint specifici (es. <c>/api/media/*</c> usa <c>default-src 'none'</c>).
/// </summary>
// Req: SC-13, SC-14
public sealed class PanelSecurityHeadersMiddleware
{
    public const string PermissionsPolicyValue =
        "camera=(), microphone=(), geolocation=(), payment=()";

    /// <summary>Valore dell'header <c>Cross-Origin-Opener-Policy</c> (piano 030, par. 5.1).</summary>
    public const string CrossOriginOpenerPolicyValue = "same-origin";

    private const string CspBeforeConnect =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; font-src 'self'; connect-src 'self'";

    private const string CspAfterConnect =
        "; frame-ancestors 'none'; base-uri 'self'; form-action 'self'; object-src 'none'";

    private readonly RequestDelegate _next;

    public PanelSecurityHeadersMiddleware(RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(next);
        _next = next;
    }

    /// <summary>CSP rigorosa senza <c>'unsafe-inline'</c> e senza origini esterne (Q51); il WebSocket e' ammesso
    /// solo verso l'host della richiesta (<c>wss://{host}</c>, piano 030 par. 5.1), mai con <c>wss:</c> generico.
    /// Con host vuoto o con caratteri fuori da <c>[A-Za-z0-9.\-:\[\]]</c> la voce <c>wss://</c> viene omessa.</summary>
    public static string BuildContentSecurityPolicy(HostString host)
    {
        var value = host.HasValue ? host.ToUriComponent() : string.Empty;
        return IsSafeHost(value)
            ? string.Concat(CspBeforeConnect, " wss://", value, CspAfterConnect)
            : string.Concat(CspBeforeConnect, CspAfterConnect);
    }

    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.OnStarting(static state =>
            {
                var http = (HttpContext)state;
                var headers = http.Response.Headers;

                if (string.IsNullOrEmpty(headers.XContentTypeOptions))
                {
                    headers.XContentTypeOptions = "nosniff";
                }

                if (string.IsNullOrEmpty(headers.XFrameOptions))
                {
                    headers.XFrameOptions = "DENY";
                }

                if (string.IsNullOrEmpty(headers["Referrer-Policy"]))
                {
                    headers["Referrer-Policy"] = "no-referrer";
                }

                if (string.IsNullOrEmpty(headers["Permissions-Policy"]))
                {
                    headers["Permissions-Policy"] = PermissionsPolicyValue;
                }

                // COOP: isola il contesto di navigazione del pannello dalle finestre di altre origini (piano 030);
                // un valore gia' impostato dall'endpoint resta invariato.
                if (string.IsNullOrEmpty(headers["Cross-Origin-Opener-Policy"]))
                {
                    headers["Cross-Origin-Opener-Policy"] = CrossOriginOpenerPolicyValue;
                }

                // Strict-Transport-Security volutamente assente (Q55, piano 030): certificato autogenerato (D-24),
                // accesso anche per indirizzo IP e rischio di blocco del pannello in caso di errore di certificato.

                // Preserva eventuali CSP piu' restrittive impostate dall'endpoint (es. /api/media/* -> default-src 'none').
                if (string.IsNullOrEmpty(headers.ContentSecurityPolicy))
                {
                    headers.ContentSecurityPolicy = BuildContentSecurityPolicy(http.Request.Host);
                }

                return Task.CompletedTask;
            }, context);
        }

        return _next(context);
    }

    private static bool IsSafeHost(string host)
    {
        if (string.IsNullOrEmpty(host))
        {
            return false;
        }

        foreach (var ch in host)
        {
            var allowed = char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or ':' or '[' or ']';
            if (!allowed)
            {
                return false;
            }
        }

        return true;
    }
}
