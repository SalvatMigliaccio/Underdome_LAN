using Microsoft.EntityFrameworkCore;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;

namespace Underdome.Server.Panel.Endpoints;

/// <summary>Endpoint REST per le richieste di accesso (<c>/api/access-requests/*</c>; piano 017, par. 5.5; PN-02).</summary>
// Req: PN-02, D-08, NF-06
public static class AccessRequestEndpoints
{
    public static RouteGroupBuilder MapAccessRequestEndpoints(this RouteGroupBuilder apiGroup)
    {
        var requests = apiGroup.MapGroup("/access-requests")
            .RequireAuthorization(PanelAuthentication.OperatorPolicy);

        requests.MapGet(string.Empty, ListAsync);
        requests.MapPost("/{id:guid}/accept", AcceptAsync);
        requests.MapPost("/{id:guid}/reject", RejectAsync);

        return requests;
    }

    private static async Task<IResult> ListAsync(
        string? status,
        UnderdomeDbContext db,
        CancellationToken cancellationToken)
    {
        AccessRequestStatus? filterStatus = AccessRequestStatus.Pending;
        if (!string.IsNullOrWhiteSpace(status))
        {
            var trimmed = status.Trim();
            if (string.Equals(trimmed, "All", StringComparison.OrdinalIgnoreCase))
            {
                filterStatus = null;
            }
            else if (Enum.TryParse<AccessRequestStatus>(trimmed, ignoreCase: true, out var parsed)
                && Enum.IsDefined(parsed))
            {
                filterStatus = parsed;
            }
            else
            {
                return Results.Json(
                    new { error = "Parametro 'status' non valido." },
                    statusCode: StatusCodes.Status400BadRequest);
            }
        }

        var query = db.AccessRequests.AsNoTracking();
        if (filterStatus is { } targetStatus)
        {
            query = query.Where(r => r.Status == targetStatus);
        }

        var rows = await query
            .OrderByDescending(r => r.RequestedAt)
            .ThenByDescending(r => r.Id)
            .Join(
                db.Stations.AsNoTracking(),
                r => r.StationId,
                s => s.Id,
                (r, s) => new AccessRequestView(
                    r.Id,
                    r.StationId,
                    s.Number,
                    s.DisplayName,
                    r.RequestedAt,
                    r.ExpiresAt,
                    r.Status,
                    r.HandledBy,
                    r.HandledAt,
                    r.SessionId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(rows);
    }

    private static async Task<IResult> AcceptAsync(
        Guid id,
        HttpContext http,
        ISessionService sessions,
        CancellationToken cancellationToken)
    {
        var actor = PanelAuthentication.GetOperatorActor(http.User);
        var result = await sessions.AcceptAccessRequestAsync(id, actor, cancellationToken).ConfigureAwait(false);

        return result.Status switch
        {
            SessionOperationStatus.Ok => Results.Ok(new
            {
                sessionId = result.SessionId!.Value,
                commandId = result.CommandId!.Value,
            }),
            SessionOperationStatus.NotFound => Results.Json(new { error = "Richiesta di accesso non trovata." }, statusCode: StatusCodes.Status404NotFound),
            SessionOperationStatus.Expired => Results.Json(new { error = "Richiesta di accesso scaduta." }, statusCode: StatusCodes.Status410Gone),
            SessionOperationStatus.StationOffline => Results.Json(new { error = "Postazione offline.", code = "StationOffline" }, statusCode: StatusCodes.Status409Conflict),
            SessionOperationStatus.NoRateConfigured => Results.Json(new { error = "Nessuna tariffa configurata per la postazione.", code = "NoRateConfigured" }, statusCode: StatusCodes.Status409Conflict),
            _ => Results.Json(new { error = "Richiesta di accesso non piu' accettabile nello stato attuale.", code = result.Status.ToString() }, statusCode: StatusCodes.Status409Conflict),
        };
    }

    private static async Task<IResult> RejectAsync(
        Guid id,
        HttpContext http,
        ISessionService sessions,
        CancellationToken cancellationToken)
    {
        var actor = PanelAuthentication.GetOperatorActor(http.User);
        var result = await sessions.RejectAccessRequestAsync(id, actor, cancellationToken).ConfigureAwait(false);

        return result.Status switch
        {
            SessionOperationStatus.Ok => Results.Ok(new
            {
                accessRequestId = id,
                commandId = result.CommandId!.Value,
            }),
            SessionOperationStatus.NotFound => Results.Json(new { error = "Richiesta di accesso non trovata." }, statusCode: StatusCodes.Status404NotFound),
            SessionOperationStatus.Expired => Results.Json(new { error = "Richiesta di accesso scaduta." }, statusCode: StatusCodes.Status410Gone),
            _ => Results.Json(new { error = "Richiesta di accesso non piu' rifiutabile nello stato attuale.", code = result.Status.ToString() }, statusCode: StatusCodes.Status409Conflict),
        };
    }
}
