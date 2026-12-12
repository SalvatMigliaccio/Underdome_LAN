namespace Underdome.Server.Panel.Hosting;

/// <summary>
/// Applica gli header di sicurezza HTTP e la Content-Security-Policy rigorosa senza <c>'unsafe-inline'</c>
/// a tutte le risposte HTTP (piano 020, par. 5.2, Q51; SC-13, SC-14, nota M1).
/// Non sovrascrive una CSP gia' impostata da endpoint specifici (es. <c>/api/media/*</c> usa <c>default-src 'none'</c>).
/// </summary>
// Req: SC-13, SC-14
public sealed class PanelSecurityHeadersMiddleware
{
    /// <summary>CSP rigorosa senza <c>'unsafe-inline'</c> e senza origini esterne (Q51).</summary>
    public const string DefaultContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; font-src 'self'; connect-src 'self' wss:; frame-ancestors 'none'; base-uri 'self'; form-action 'self'; object-src 'none'";

    public const string PermissionsPolicyValue =
        "camera=(), microphone=(), geolocation=(), payment=()";

    private readonly RequestDelegate _next;

    public PanelSecurityHeadersMiddleware(RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(next);
        _next = next;
    }

    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.OnStarting(static state =>
            {
                var response = (HttpResponse)state;
                var headers = response.Headers;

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

                // Preserva eventuali CSP piu' restrittive impostate dall'endpoint (es. /api/media/* -> default-src 'none').
                if (string.IsNullOrEmpty(headers.ContentSecurityPolicy))
                {
                    headers.ContentSecurityPolicy = DefaultContentSecurityPolicy;
                }

                return Task.CompletedTask;
            }, context.Response);
        }

        return _next(context);
    }
}
