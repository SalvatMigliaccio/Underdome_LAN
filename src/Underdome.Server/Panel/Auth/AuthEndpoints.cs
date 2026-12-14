using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.Features;
using Underdome.Server.Agents;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;

namespace Underdome.Server.Panel.Auth;

/// <summary>Endpoint REST di autenticazione del pannello (<c>/api/auth/*</c>, piano 016, par. 5.6).</summary>
// Req: PN-14, SC-14, SC-13, Q39, Q40, Q45
public static class AuthEndpoints
{
    /// <summary>Nome del criterio di rate limiting per <c>POST /api/auth/login</c>.</summary>
    public const string LoginRateLimitPolicy = "panel-login";

    /// <summary>Dimensione massima del corpo JSON di login.</summary>
    public const long MaxLoginRequestBytes = 4096;

    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder apiGroup)
    {
        var auth = apiGroup.MapGroup("/auth");

        auth.MapGet("/operators", GetLoginOperatorsAsync)
            .AllowAnonymous();

        auth.MapGet("/csrf", GetCsrfTokenAsync)
            .AllowAnonymous();

        auth.MapPost("/login", LoginAsync)
            .AllowAnonymous()
            .RequireRateLimiting(LoginRateLimitPolicy)
            .WithMetadata(new SkipPanelCsrfAttribute());

        auth.MapPost("/logout", LogoutAsync)
            .RequireAuthorization(PanelAuthentication.OperatorPolicy);

        auth.MapGet("/me", GetMeAsync)
            .RequireAuthorization(PanelAuthentication.OperatorPolicy);

        return auth;
    }

    private static async Task<IResult> GetLoginOperatorsAsync(OperatorService operators, CancellationToken cancellationToken)
    {
        var list = await operators.ListLoginOperatorsAsync(cancellationToken).ConfigureAwait(false);
        return Results.Ok(list);
    }

    private static async Task<IResult> GetCsrfTokenAsync(HttpContext http, IAntiforgery antiforgery)
    {
        // Se la richiesta ha gia' un cookie operatore valido, lega il token CSRF a quel principal.
        var auth = await http.AuthenticateAsync(PanelAuthentication.Scheme).ConfigureAwait(false);
        if (auth.Succeeded && auth.Principal is not null)
        {
            http.User = auth.Principal;
        }

        var tokens = antiforgery.GetAndStoreTokens(http);
        return Results.Ok(new CsrfTokenResponse(tokens.RequestToken!));
    }

    private static async Task<IResult> LoginAsync(
        HttpContext http,
        OperatorService operators,
        IAntiforgery antiforgery,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!http.Request.HasJsonContentType())
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = MaxLoginRequestBytes;
        }

        LoginRequest? request;
        try
        {
            request = await JsonSerializer.DeserializeAsync<LoginRequest>(http.Request.Body, JsonDefaults.Options, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or BadHttpRequestException)
        {
            return Results.Json(new { error = "Richiesta non valida." }, statusCode: StatusCodes.Status400BadRequest);
        }

        if (request is null || request.OperatorId == Guid.Empty || string.IsNullOrEmpty(request.Pin))
        {
            return Results.Json(new { error = "Richiesta non valida." }, statusCode: StatusCodes.Status400BadRequest);
        }

        var remoteIp = NetworkFormats.NormalizeIp(http.Connection.RemoteIpAddress);
        var result = await operators.AuthenticateAsync(request.OperatorId, request.Pin, remoteIp, cancellationToken)
            .ConfigureAwait(false);

        switch (result.Status)
        {
            case LoginAttemptStatus.LockedOut:
                http.Response.Headers.RetryAfter = result.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
                return Results.Json(
                    new { error = "Operatore temporaneamente bloccato.", retryAfterSeconds = result.RetryAfterSeconds },
                    statusCode: StatusCodes.Status423Locked);

            case LoginAttemptStatus.InvalidCredentials:
                return Results.Json(
                    new { error = "Credenziali non valide." },
                    statusCode: StatusCodes.Status401Unauthorized);

            case LoginAttemptStatus.Succeeded:
            {
                var op = result.Operator!;
                var principal = PanelAuthentication.CreatePrincipal(op, result.SessionId!.Value);
                var properties = PanelAuthentication.CreateProperties(time.GetUtcNow(), result.InactivityMinutes);
                await http.SignInAsync(PanelAuthentication.Scheme, principal, properties).ConfigureAwait(false);
                http.User = principal;

                var tokens = antiforgery.GetAndStoreTokens(http);
                return Results.Ok(new AuthSessionResponse(
                    new AuthenticatedOperator(op.Id, op.Name, op.Role.ToString()),
                    result.InactivityMinutes,
                    tokens.RequestToken!));
            }

            default:
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    private static async Task<IResult> LogoutAsync(HttpContext http, OperatorService operators, CancellationToken cancellationToken)
    {
        var operatorId = PanelAuthentication.GetOperatorId(http.User);
        if (!PanelAuthentication.TryGetSessionId(http.User, out var sessionId))
        {
            // Non raggiungibile: la validazione del cookie rifiuta i principal senza sessione (piano 029).
            await http.SignOutAsync(PanelAuthentication.Scheme).ConfigureAwait(false);
            return Results.StatusCode(StatusCodes.Status401Unauthorized);
        }

        await operators.RecordLogoutAsync(operatorId, sessionId, cancellationToken).ConfigureAwait(false);
        await http.SignOutAsync(PanelAuthentication.Scheme).ConfigureAwait(false);

        // Chiude solo le connessioni hub di questo dispositivo, non quelle dello stesso operatore altrove.
        http.RequestServices.GetService<IPanelConnectionRegistry>()?.CloseSession(sessionId);
        return Results.NoContent();
    }

    private static async Task<IResult> GetMeAsync(
        HttpContext http,
        OperatorService operators,
        IAntiforgery antiforgery,
        CancellationToken cancellationToken)
    {
        var operatorId = PanelAuthentication.GetOperatorId(http.User);
        var current = await operators.GetAuthenticatedAsync(operatorId, cancellationToken).ConfigureAwait(false);
        if (current is null)
        {
            await http.SignOutAsync(PanelAuthentication.Scheme).ConfigureAwait(false);
            return Results.StatusCode(StatusCodes.Status401Unauthorized);
        }

        var tokens = antiforgery.GetAndStoreTokens(http);
        return Results.Ok(new AuthSessionResponse(current.Value.Operator, current.Value.InactivityMinutes, tokens.RequestToken!));
    }

    private sealed record LoginRequest(Guid OperatorId, string? Pin);

    private sealed record CsrfTokenResponse(string Token);

    private sealed record AuthSessionResponse(AuthenticatedOperator Operator, int InactivityMinutes, string CsrfToken);
}
