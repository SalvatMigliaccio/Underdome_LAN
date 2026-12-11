using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Net.Http.Headers;

namespace Underdome.Server.Panel.Auth;

/// <summary>Esclude un singolo endpoint (<c>POST /api/auth/login</c>) dal token antiforgery header,
/// applicando invece la verifica same-origin su <c>Sec-Fetch-Site</c> / <c>Origin</c> / <c>Referer</c> (Q40).</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SkipPanelCsrfAttribute : Attribute;

/// <summary>
/// Filtro applicato al gruppo <c>/api/*</c> (piano 016, par. 5.4; SC-14, Q40):
/// imposta <c>Cache-Control: no-store</c> su tutte le risposte; sulle mutazioni (<c>POST</c>, <c>PUT</c>,
/// <c>PATCH</c>, <c>DELETE</c>) richiede un token ASP.NET Core Antiforgery valido nell'header
/// <c>X-CSRF-TOKEN</c>, eccetto <c>POST /api/auth/login</c> che viene verificato per same-origin.
/// </summary>
// Req: SC-14
public sealed class PanelCsrfEndpointFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var http = context.HttpContext;
        http.Response.Headers.CacheControl = "no-store";

        if (IsMutatingMethod(http.Request.Method))
        {
            var logger = http.RequestServices.GetRequiredService<ILogger<PanelCsrfEndpointFilter>>();
            var skipCsrf = http.GetEndpoint()?.Metadata.GetMetadata<SkipPanelCsrfAttribute>() is not null;

            if (skipCsrf)
            {
                var env = http.RequestServices.GetRequiredService<IHostEnvironment>();
                if (!IsAllowedLoginOrigin(http.Request, env.IsDevelopment(), out var reason))
                {
                    PanelAuthLog.CsrfRejected(logger, http.Request.Method, http.Request.Path.Value ?? string.Empty, reason);
                    return Results.Json(
                        new { error = "Richiesta cross-site non consentita." },
                        statusCode: StatusCodes.Status403Forbidden);
                }
            }
            else
            {
                if (!http.Request.Headers.TryGetValue(PanelAuthentication.CsrfHeaderName, out var tokenHeader)
                    || string.IsNullOrWhiteSpace(tokenHeader))
                {
                    PanelAuthLog.CsrfRejected(logger, http.Request.Method, http.Request.Path.Value ?? string.Empty, "missing-header");
                    return Results.Json(
                        new { error = "Token CSRF mancante o non valido." },
                        statusCode: StatusCodes.Status403Forbidden);
                }

                var antiforgery = http.RequestServices.GetRequiredService<IAntiforgery>();
                try
                {
                    await antiforgery.ValidateRequestAsync(http).ConfigureAwait(false);
                }
                catch (AntiforgeryValidationException)
                {
                    PanelAuthLog.CsrfRejected(logger, http.Request.Method, http.Request.Path.Value ?? string.Empty, "invalid-token");
                    return Results.Json(
                        new { error = "Token CSRF mancante o non valido." },
                        statusCode: StatusCodes.Status403Forbidden);
                }
            }
        }

        return await next(context).ConfigureAwait(false);
    }

    private static bool IsMutatingMethod(string method)
        => HttpMethods.IsPost(method)
            || HttpMethods.IsPut(method)
            || HttpMethods.IsPatch(method)
            || HttpMethods.IsDelete(method);

    /// <summary>Verifica che <c>POST /api/auth/login</c> non arrivi da un contesto cross-site (Q40).</summary>
    internal static bool IsAllowedLoginOrigin(HttpRequest request, bool isDevelopment, out string reason)
    {
        reason = string.Empty;

        if (request.Headers.TryGetValue("Sec-Fetch-Site", out var fetchSiteValues))
        {
            var fetchSite = fetchSiteValues.ToString().Trim();
            if (string.Equals(fetchSite, "cross-site", StringComparison.OrdinalIgnoreCase))
            {
                reason = "sec-fetch-site-cross-site";
                return false;
            }
        }

        if (request.Headers.TryGetValue(HeaderNames.Origin, out var originValues))
        {
            var origin = originValues.ToString().Trim();
            if (origin.Length == 0)
            {
                reason = "origin-empty";
                return false;
            }

            if (!MatchesRequestOrigin(request, origin, isDevelopment))
            {
                reason = "origin-mismatch";
                return false;
            }
        }
        else if (request.Headers.TryGetValue(HeaderNames.Referer, out var refererValues))
        {
            var referer = refererValues.ToString().Trim();
            if (referer.Length > 0 && !MatchesRequestOrigin(request, referer, isDevelopment))
            {
                reason = "referer-mismatch";
                return false;
            }
        }

        return true;
    }

    private static bool MatchesRequestOrigin(HttpRequest request, string headerUrl, bool isDevelopment)
    {
        if (!Uri.TryCreate(headerUrl, UriKind.Absolute, out var sourceUri))
        {
            return false;
        }

        if (!string.Equals(sourceUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(sourceUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var requestHost = request.Host.Host;
        var requestPort = request.Host.Port ?? (request.IsHttps ? 443 : 80);

        if (string.Equals(sourceUri.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(sourceUri.Host, requestHost, StringComparison.OrdinalIgnoreCase)
            && sourceUri.Port == requestPort)
        {
            return true;
        }

        // In Development il proxy Vite gira su http://localhost:5174 verso https://localhost:5443 (Q39).
        if (isDevelopment && sourceUri.IsLoopback && IsLoopbackHost(requestHost))
        {
            return true;
        }

        return false;
    }

    private static bool IsLoopbackHost(string host)
        => string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "127.0.0.1", StringComparison.Ordinal)
            || string.Equals(host, "::1", StringComparison.Ordinal)
            || string.Equals(host, "[::1]", StringComparison.Ordinal);
}
