using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Time;

namespace Underdome.Server.Panel.Endpoints;

/// <summary>Endpoint REST per ciclo di vita sessioni, conto, rettifiche, buchi, storico ed export CSV
/// (<c>/api/stations/{id}/sessions</c>, <c>/api/sessions/*</c>; piano 018, par. 5.3).</summary>
// Req: PN-03, PN-06, PN-07, PN-08, PN-09, TR-02, TR-05, TR-06, D-08, D-19, NF-06
public static class SessionEndpoints
{
    private const long MaxRequestBytes = 8192;
    private const int DefaultPageSize = 50;
    private const int MaxPageSize = 200;
    private const int DefaultCsvRangeDays = 30;
    private const int MaxCsvRangeDays = 366;

    public static IEndpointRouteBuilder MapSessionEndpoints(this RouteGroupBuilder apiGroup)
    {
        ArgumentNullException.ThrowIfNull(apiGroup);

        apiGroup.MapPost("/stations/{id:guid}/sessions", OpenSessionAsync)
            .RequireAuthorization(PanelAuthentication.OperatorPolicy);

        var sessions = apiGroup.MapGroup("/sessions")
            .RequireAuthorization(PanelAuthentication.OperatorPolicy);

        sessions.MapGet(string.Empty, QuerySessionsAsync);
        sessions.MapGet("/export.csv", ExportCsvAsync);
        sessions.MapGet("/{id:guid}", GetSessionDetailAsync);
        sessions.MapPost("/{id:guid}/end", EndSessionAsync);
        sessions.MapPost("/{id:guid}/settle", SettleBillAsync);
        sessions.MapPost("/{id:guid}/pay", MarkPaidAsync);
        sessions.MapPost("/{id:guid}/pause", PauseSessionAsync);
        sessions.MapPost("/{id:guid}/resume", ResumeSessionAsync);
        sessions.MapPost("/{id:guid}/adjust", AdjustSessionAsync);
        sessions.MapPost("/{id:guid}/gaps/{eventId:guid}/resolve", ResolveGapAsync);

        return sessions;
    }

    private static async Task<IResult> OpenSessionAsync(
        Guid id,
        HttpContext http,
        ISessionService sessions,
        CancellationToken cancellationToken)
    {
        var actor = PanelAuthentication.GetOperatorActor(http.User);
        var result = await sessions.OpenSessionAsync(id, actor, cancellationToken).ConfigureAwait(false);

        return result.Status switch
        {
            SessionOperationStatus.Ok => Results.Created(
                $"/api/sessions/{result.SessionId!.Value:D}",
                new
                {
                    sessionId = result.SessionId!.Value,
                    commandId = result.CommandId!.Value,
                }),
            SessionOperationStatus.NotFound => Results.Json(
                new { error = "Postazione non trovata." },
                statusCode: StatusCodes.Status404NotFound),
            SessionOperationStatus.StationOffline => Results.Json(
                new { error = "Postazione offline.", code = "StationOffline" },
                statusCode: StatusCodes.Status409Conflict),
            SessionOperationStatus.NoRateConfigured => Results.Json(
                new { error = "Nessuna tariffa configurata per la postazione.", code = "NoRateConfigured" },
                statusCode: StatusCodes.Status409Conflict),
            _ => Results.Json(
                new { error = "Impossibile aprire una sessione nello stato attuale della postazione.", code = result.Status.ToString() },
                statusCode: StatusCodes.Status409Conflict),
        };
    }

    private static async Task<IResult> GetSessionDetailAsync(
        Guid id,
        ISessionReportsService reports,
        CancellationToken cancellationToken)
    {
        var detail = await reports.GetSessionDetailAsync(id, cancellationToken).ConfigureAwait(false);
        return detail is null
            ? Results.Json(new { error = "Sessione non trovata." }, statusCode: StatusCodes.Status404NotFound)
            : Results.Ok(detail);
    }

    private static async Task<IResult> EndSessionAsync(
        Guid id,
        HttpContext http,
        ISessionService sessions,
        CancellationToken cancellationToken)
    {
        var actor = PanelAuthentication.GetOperatorActor(http.User);
        var result = await sessions.EndSessionAsync(id, actor, occurredAt: null, cancellationToken).ConfigureAwait(false);

        return result.Status switch
        {
            SessionOperationStatus.Ok => Results.Ok(result.Bill!),
            SessionOperationStatus.NotFound => Results.Json(
                new { error = "Sessione non trovata." },
                statusCode: StatusCodes.Status404NotFound),
            _ => Results.Json(
                new { error = "Impossibile chiudere la sessione nello stato attuale.", code = result.Status.ToString() },
                statusCode: StatusCodes.Status409Conflict),
        };
    }

    private static async Task<IResult> SettleBillAsync(
        Guid id,
        HttpContext http,
        ISessionService sessions,
        CancellationToken cancellationToken)
    {
        var (request, readError) = await ReadJsonAsync<SettleBillRequest>(http, cancellationToken).ConfigureAwait(false);
        if (readError is not null || request?.Paid is null)
        {
            return readError ?? Results.Json(
                new { error = "Campo 'paid' obbligatorio." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        var actor = PanelAuthentication.GetOperatorActor(http.User);
        var result = await sessions.SettleBillAsync(id, request.Paid.Value, actor, cancellationToken).ConfigureAwait(false);

        return result.Status switch
        {
            SessionOperationStatus.Ok => Results.Ok(result.Bill!),
            SessionOperationStatus.NotFound => Results.Json(
                new { error = "Sessione non trovata." },
                statusCode: StatusCodes.Status404NotFound),
            _ => Results.Json(
                new { error = "Impossibile chiudere il conto della sessione nello stato attuale.", code = result.Status.ToString() },
                statusCode: StatusCodes.Status409Conflict),
        };
    }

    private static async Task<IResult> MarkPaidAsync(
        Guid id,
        HttpContext http,
        ISessionService sessions,
        CancellationToken cancellationToken)
    {
        var actor = PanelAuthentication.GetOperatorActor(http.User);
        var result = await sessions.MarkPaidAsync(id, actor, cancellationToken).ConfigureAwait(false);

        return result.Status switch
        {
            SessionOperationStatus.Ok => Results.Ok(result.Bill!),
            SessionOperationStatus.NotFound => Results.Json(
                new { error = "Sessione non trovata." },
                statusCode: StatusCodes.Status404NotFound),
            _ => Results.Json(
                new { error = "Impossibile segnare come pagata la sessione nello stato attuale.", code = result.Status.ToString() },
                statusCode: StatusCodes.Status409Conflict),
        };
    }

    private static async Task<IResult> PauseSessionAsync(
        Guid id,
        HttpContext http,
        ISessionService sessions,
        CancellationToken cancellationToken)
    {
        var actor = PanelAuthentication.GetOperatorActor(http.User);
        var result = await sessions.PauseAsync(id, actor, cancellationToken).ConfigureAwait(false);

        return result.Status switch
        {
            SessionOperationStatus.Ok => Results.Ok(new
            {
                sessionId = result.SessionId!.Value,
                commandId = result.CommandId!.Value,
            }),
            SessionOperationStatus.NotFound => Results.Json(
                new { error = "Sessione non trovata." },
                statusCode: StatusCodes.Status404NotFound),
            SessionOperationStatus.AlreadyPaused => Results.Json(
                new { error = "La sessione e' gia' in pausa.", code = "AlreadyPaused" },
                statusCode: StatusCodes.Status409Conflict),
            _ => Results.Json(
                new { error = "Impossibile mettere in pausa la sessione nello stato attuale.", code = result.Status.ToString() },
                statusCode: StatusCodes.Status409Conflict),
        };
    }

    private static async Task<IResult> ResumeSessionAsync(
        Guid id,
        HttpContext http,
        ISessionService sessions,
        CancellationToken cancellationToken)
    {
        var actor = PanelAuthentication.GetOperatorActor(http.User);
        var result = await sessions.ResumeAsync(id, actor, cancellationToken).ConfigureAwait(false);

        return result.Status switch
        {
            SessionOperationStatus.Ok => Results.Ok(new
            {
                sessionId = result.SessionId!.Value,
                commandId = result.CommandId!.Value,
            }),
            SessionOperationStatus.NotFound => Results.Json(
                new { error = "Sessione non trovata." },
                statusCode: StatusCodes.Status404NotFound),
            SessionOperationStatus.NotPaused => Results.Json(
                new { error = "La sessione non e' in pausa.", code = "NotPaused" },
                statusCode: StatusCodes.Status409Conflict),
            _ => Results.Json(
                new { error = "Impossibile riprendere la sessione nello stato attuale.", code = result.Status.ToString() },
                statusCode: StatusCodes.Status409Conflict),
        };
    }

    private static async Task<IResult> AdjustSessionAsync(
        Guid id,
        HttpContext http,
        ISessionService sessions,
        CancellationToken cancellationToken)
    {
        var (request, readError) = await ReadJsonAsync<AdjustSessionBody>(http, cancellationToken).ConfigureAwait(false);
        if (readError is not null || request is null)
        {
            return readError ?? Results.Json(
                new { error = "Corpo della richiesta non valido." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        var actor = PanelAuthentication.GetOperatorActor(http.User);
        var adjustment = new SessionAdjustmentRequest(
            Reason: request.Reason ?? string.Empty,
            NewStart: request.NewStart,
            NewEnd: request.NewEnd,
            AmountOverrideCents: request.AmountOverrideCents,
            ClearAmountOverride: request.ClearAmountOverride ?? false);

        var result = await sessions.AdjustSessionAsync(id, adjustment, actor, cancellationToken).ConfigureAwait(false);

        return result.Status switch
        {
            SessionOperationStatus.Ok => Results.Ok(result.Bill!),
            SessionOperationStatus.ValidationError => Results.Json(
                new { error = result.Error ?? "Dati di rettifica non validi." },
                statusCode: StatusCodes.Status400BadRequest),
            SessionOperationStatus.NotFound => Results.Json(
                new { error = "Sessione non trovata." },
                statusCode: StatusCodes.Status404NotFound),
            _ => Results.Json(
                new { error = "Impossibile rettificare la sessione nello stato attuale.", code = result.Status.ToString() },
                statusCode: StatusCodes.Status409Conflict),
        };
    }

    private static async Task<IResult> ResolveGapAsync(
        Guid id,
        Guid eventId,
        HttpContext http,
        ISessionService sessions,
        CancellationToken cancellationToken)
    {
        var (request, readError) = await ReadJsonAsync<ResolveGapBody>(http, cancellationToken).ConfigureAwait(false);
        if (readError is not null || request?.Billable is null)
        {
            return readError ?? Results.Json(
                new { error = "Campo 'billable' obbligatorio." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        var actor = PanelAuthentication.GetOperatorActor(http.User);
        var result = await sessions.ResolveGapAsync(id, eventId, request.Billable.Value, actor, cancellationToken)
            .ConfigureAwait(false);

        return result.Status switch
        {
            SessionOperationStatus.Ok => Results.Ok(result.Bill!),
            SessionOperationStatus.NotFound => Results.Json(
                new { error = "Sessione o buco non trovato." },
                statusCode: StatusCodes.Status404NotFound),
            _ => Results.Json(
                new { error = "Impossibile risolvere il buco nello stato attuale.", code = result.Status.ToString() },
                statusCode: StatusCodes.Status409Conflict),
        };
    }

    private static async Task<IResult> QuerySessionsAsync(
        string? from,
        string? to,
        Guid? stationId,
        string? paymentStatus,
        int? page,
        int? pageSize,
        ISessionReportsService reports,
        CancellationToken cancellationToken)
    {
        if (!TryParseOptionalDate(from, nameof(from), out var parsedFrom, out var fromError))
        {
            return fromError!;
        }

        if (!TryParseOptionalDate(to, nameof(to), out var parsedTo, out var toError))
        {
            return toError!;
        }

        if (parsedFrom.HasValue && parsedTo.HasValue && parsedFrom.Value > parsedTo.Value)
        {
            return Results.Json(
                new { error = "La data 'from' non puo' essere successiva alla data 'to'." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        if (!TryParseOptionalPaymentStatus(paymentStatus, out var parsedPaymentStatus, out var paymentError))
        {
            return paymentError!;
        }

        var effectivePage = page ?? 1;
        if (effectivePage < 1)
        {
            return Results.Json(
                new { error = "Il parametro 'page' deve essere maggiore o uguale a 1." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        var effectivePageSize = pageSize ?? DefaultPageSize;
        if (effectivePageSize is < 1 or > MaxPageSize)
        {
            return Results.Json(
                new { error = $"Il parametro 'pageSize' deve essere compreso tra 1 e {MaxPageSize}." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        var result = await reports.QuerySessionsAsync(
            parsedFrom,
            parsedTo,
            stationId,
            parsedPaymentStatus,
            effectivePage,
            effectivePageSize,
            cancellationToken).ConfigureAwait(false);

        return Results.Ok(result);
    }

    private static async Task<IResult> ExportCsvAsync(
        string? from,
        string? to,
        Guid? stationId,
        string? paymentStatus,
        HttpContext http,
        ISessionReportsService reports,
        ServerTimeZone timeZone,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!TryParseOptionalDate(from, nameof(from), out var parsedFrom, out var fromError))
        {
            return fromError!;
        }

        if (!TryParseOptionalDate(to, nameof(to), out var parsedTo, out var toError))
        {
            return toError!;
        }

        if (!TryParseOptionalPaymentStatus(paymentStatus, out var parsedPaymentStatus, out var paymentError))
        {
            return paymentError!;
        }

        var todayLocal = DateOnly.FromDateTime(timeZone.ToLocal(time.GetUtcNow()).Date);
        var effectiveTo = parsedTo ?? (parsedFrom is { } f && f > todayLocal ? f : todayLocal);
        var effectiveFrom = parsedFrom ?? effectiveTo.AddDays(-(DefaultCsvRangeDays - 1));

        if (effectiveFrom > effectiveTo)
        {
            return Results.Json(
                new { error = "La data 'from' non puo' essere successiva alla data 'to'." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        var totalDays = effectiveTo.DayNumber - effectiveFrom.DayNumber + 1;
        if (totalDays > MaxCsvRangeDays)
        {
            return Results.Json(
                new { error = $"L'intervallo massimo per l'esportazione CSV e' di {MaxCsvRangeDays} giorni." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        var rows = await reports.QuerySessionsForCsvAsync(
            effectiveFrom,
            effectiveTo,
            stationId,
            parsedPaymentStatus,
            cancellationToken).ConfigureAwait(false);

        var bytes = SessionCsvExporter.ExportToUtf8BomBytes(rows, timeZone);
        var fileName = string.Create(
            CultureInfo.InvariantCulture,
            $"underdome-sessioni-{effectiveFrom:yyyy-MM-dd}-{effectiveTo:yyyy-MM-dd}.csv");

        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.ContentDisposition = $"attachment; filename=\"{fileName}\"";

        return Results.Bytes(bytes, contentType: "text/csv; charset=utf-8");
    }

    private static bool TryParseOptionalDate(
        string? raw,
        string paramName,
        out DateOnly? value,
        out IResult? error)
    {
        value = null;
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        if (DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            value = parsed;
            return true;
        }

        error = Results.Json(
            new { error = $"Parametro '{paramName}' non valido. Formato atteso: YYYY-MM-DD." },
            statusCode: StatusCodes.Status400BadRequest);
        return false;
    }

    private static bool TryParseOptionalPaymentStatus(
        string? raw,
        out PaymentStatus? value,
        out IResult? error)
    {
        value = null;
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        if (Enum.TryParse<PaymentStatus>(raw.Trim(), ignoreCase: true, out var parsed)
            && Enum.IsDefined(parsed))
        {
            value = parsed;
            return true;
        }

        error = Results.Json(
            new { error = "Parametro 'paymentStatus' non valido. Valori ammessi: Paid, Unpaid." },
            statusCode: StatusCodes.Status400BadRequest);
        return false;
    }

    private static async Task<(T? Body, IResult? Error)> ReadJsonAsync<T>(HttpContext http, CancellationToken cancellationToken)
        where T : class
    {
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = MaxRequestBytes;
        }

        try
        {
            var body = await JsonSerializer.DeserializeAsync<T>(http.Request.Body, JsonDefaults.Options, cancellationToken)
                .ConfigureAwait(false);
            return (body, null);
        }
        catch (Exception ex) when (ex is JsonException or BadHttpRequestException)
        {
            return (null, Results.Json(new { error = "Corpo della richiesta non valido." }, statusCode: StatusCodes.Status400BadRequest));
        }
    }

    private sealed record SettleBillRequest(bool? Paid);

    private sealed record AdjustSessionBody(
        string? Reason,
        DateTimeOffset? NewStart,
        DateTimeOffset? NewEnd,
        long? AmountOverrideCents,
        bool? ClearAmountOverride);

    private sealed record ResolveGapBody(bool? Billable);
}
