using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Underdome.Contracts.Agents;
using Underdome.Server.Persistence;

namespace Underdome.Server.Agents;

/// <summary><c>POST /agent/enroll</c> (piano 010, par. 5.3): anonimo, limitato per IP, risposta non memorizzabile.
/// Codice errato e codice scaduto danno la stessa risposta 401 con corpo vuoto.</summary>
// Req: SC-13
public static class EnrollmentEndpoints
{
    /// <summary>Nome del criterio di rate limiting.</summary>
    public const string RateLimitPolicy = "agent-enroll";

    /// <summary>Dimensione massima del corpo della richiesta.</summary>
    public const long MaxRequestBytes = 4096;

    public static IEndpointRouteBuilder MapUnderdomeAgentEnrollment(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(AgentProtocol.EnrollPath, EnrollAsync)
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicy);
        return endpoints;
    }

    private static async Task<IResult> EnrollAsync(HttpContext http, EnrollmentService enrollment, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = MaxRequestBytes;
        }

        EnrollRequest? request;
        try
        {
            request = await JsonSerializer.DeserializeAsync<EnrollRequest>(http.Request.Body, JsonDefaults.Options, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or BadHttpRequestException)
        {
            return Results.BadRequest();
        }

        var result = await enrollment.EnrollAsync(request, NetworkFormats.NormalizeIp(http.Connection.RemoteIpAddress), cancellationToken)
            .ConfigureAwait(false);
        return result.Status switch
        {
            EnrollmentStatus.Enrolled => Results.Ok(result.Response),
            EnrollmentStatus.Rejected => Results.StatusCode(StatusCodes.Status401Unauthorized),
            _ => Results.BadRequest(),
        };
    }
}
