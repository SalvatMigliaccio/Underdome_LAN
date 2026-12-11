using Microsoft.EntityFrameworkCore;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;

namespace Underdome.Server.Panel.Endpoints;

/// <summary>Endpoint REST per gli avvisi del pannello (<c>/api/alerts/*</c>; piano 017, par. 5.5; PN-05).</summary>
// Req: PN-05, NF-06
public static class AlertEndpoints
{
    private const int DefaultLimit = 100;
    private const int MaxLimit = 200;

    public static RouteGroupBuilder MapAlertEndpoints(this RouteGroupBuilder apiGroup)
    {
        var alerts = apiGroup.MapGroup("/alerts")
            .RequireAuthorization(PanelAuthentication.OperatorPolicy);

        alerts.MapGet(string.Empty, ListAsync);
        alerts.MapPost("/{id:guid}/ack", AcknowledgeAsync);

        return alerts;
    }

    private static async Task<IResult> ListAsync(
        bool? open,
        int? limit,
        UnderdomeDbContext db,
        CancellationToken cancellationToken)
    {
        var effectiveOpen = open ?? true;
        var effectiveLimit = limit ?? DefaultLimit;
        if (effectiveLimit is < 1 or > MaxLimit)
        {
            return Results.Json(
                new { error = $"Il parametro 'limit' deve essere compreso tra 1 e {MaxLimit}." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        var query = db.Alerts.AsNoTracking();
        if (effectiveOpen)
        {
            query = query.Where(a => a.AcknowledgedAt == null);
        }

        var alerts = await query
            .OrderByDescending(a => a.CreatedAt)
            .ThenByDescending(a => a.Id)
            .Take(effectiveLimit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var stationIds = alerts
            .Where(a => a.StationId.HasValue)
            .Select(a => a.StationId!.Value)
            .Distinct()
            .ToList();

        var stationNumbers = stationIds.Count > 0
            ? await db.Stations.AsNoTracking()
                .Where(s => stationIds.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, s => s.Number, cancellationToken)
                .ConfigureAwait(false)
            : [];

        var views = alerts
            .Select(a => new AlertView(
                a.Id,
                a.Type,
                a.StationId,
                a.StationId is { } sid && stationNumbers.TryGetValue(sid, out var number) ? number : null,
                a.SessionId,
                a.CreatedAt,
                a.AcknowledgedBy,
                a.AcknowledgedAt,
                a.DetailsJson))
            .ToList();

        return Results.Ok(views);
    }

    private static async Task<IResult> AcknowledgeAsync(
        Guid id,
        HttpContext http,
        UnderdomeDbContext db,
        IAuditWriter audit,
        IPanelNotifier panelNotifier,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var alert = await db.Alerts
            .SingleOrDefaultAsync(a => a.Id == id, cancellationToken)
            .ConfigureAwait(false);
        if (alert is null)
        {
            return Results.Json(new { error = "Avviso non trovato." }, statusCode: StatusCodes.Status404NotFound);
        }

        if (alert.AcknowledgedAt is { } alreadyAt)
        {
            return Results.Ok(new
            {
                id = alert.Id,
                acknowledgedBy = alert.AcknowledgedBy,
                acknowledgedAt = alreadyAt,
            });
        }

        var operatorId = PanelAuthentication.GetOperatorId(http.User);
        var actor = PanelAuthentication.GetOperatorActor(http.User);
        var now = time.GetUtcNow();

        alert.AcknowledgedBy = operatorId;
        alert.AcknowledgedAt = now;

        // AuditWriter chiama SaveChangesAsync salvando sia l'avviso che l'audit nella stessa transazione.
        await audit.WriteAsync(
            actor,
            AuditActions.AlertAcknowledged,
            "Alert",
            alert.Id.ToString(),
            new
            {
                alertType = alert.Type.ToString(),
                stationId = alert.StationId,
                sessionId = alert.SessionId,
            },
            cancellationToken).ConfigureAwait(false);

        await panelNotifier.NotifyAlertAcknowledgedAsync(alert.Id, operatorId, now, cancellationToken).ConfigureAwait(false);
        if (alert.StationId is { } stationId)
        {
            await panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
        }

        return Results.Ok(new
        {
            id = alert.Id,
            acknowledgedBy = operatorId,
            acknowledgedAt = now,
        });
    }
}
