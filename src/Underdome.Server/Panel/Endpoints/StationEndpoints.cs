using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Commands;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Stations;
using Underdome.Server.Wake;

namespace Underdome.Server.Panel.Endpoints;

/// <summary>Endpoint REST per postazioni, comandi singoli/di gruppo, WoL, D-20 e amministrazione agenti
/// (<c>/api/stations/*</c>; piano 017, par. 5.4–5.5).</summary>
// Req: PN-01, PN-03, PN-04, WL-02, WL-03, SC-13, D-20, D-22, D-28, NF-06, NF-09
public static class StationEndpoints
{
    private const long MaxRequestBytes = 8192;

    private static readonly HashSet<CommandType> AllowedSingleCommands =
    [
        CommandType.Lock,
        CommandType.ShowMessage,
        CommandType.CloseApp,
        CommandType.Shutdown,
        CommandType.Restart,
        CommandType.EnterMaintenance,
        CommandType.ExitMaintenance,
        CommandType.RetryCleanup,
    ];

    public static RouteGroupBuilder MapStationEndpoints(this RouteGroupBuilder apiGroup)
    {
        var stations = apiGroup.MapGroup("/stations")
            .RequireAuthorization(PanelAuthentication.OperatorPolicy);

        stations.MapGet(string.Empty, ListAsync);
        stations.MapGet("/{id:guid}", GetByIdAsync);
        stations.MapPost("/{id:guid}/commands", IssueSingleCommandAsync);
        stations.MapPost("/{id:guid}/end-and-shutdown", EndAndShutdownAsync);
        stations.MapPost("/commands", IssueGroupCommandAsync);
        stations.MapPost("/{id:guid}/wake", WakeStationAsync);

        stations.MapPost("/{id:guid}/enrollment-code", CreateEnrollmentCodeAsync)
            .RequireAuthorization(PanelAuthentication.AdminPolicy);
        stations.MapPost("/{id:guid}/revoke-token", RevokeTokenAsync)
            .RequireAuthorization(PanelAuthentication.AdminPolicy);

        return stations;
    }

    private static async Task<IResult> ListAsync(
        IPanelStationQueries queries,
        CancellationToken cancellationToken)
    {
        var list = await queries.ListStationsAsync(cancellationToken).ConfigureAwait(false);
        return Results.Ok(list);
    }

    private static async Task<IResult> GetByIdAsync(
        Guid id,
        IPanelStationQueries queries,
        CancellationToken cancellationToken)
    {
        var station = await queries.GetStationAsync(id, cancellationToken).ConfigureAwait(false);
        return station is null
            ? Results.Json(new { error = "Postazione non trovata." }, statusCode: StatusCodes.Status404NotFound)
            : Results.Ok(station);
    }

    private static async Task<IResult> IssueSingleCommandAsync(
        Guid id,
        HttpContext http,
        ICommandService commands,
        CancellationToken cancellationToken)
    {
        var (request, readError) = await ReadJsonAsync<SingleCommandRequest>(http, cancellationToken).ConfigureAwait(false);
        if (readError is not null || request is null || string.IsNullOrWhiteSpace(request.Type))
        {
            return readError ?? Results.Json(new { error = "Tipo di comando mancante o non valido." }, statusCode: StatusCodes.Status400BadRequest);
        }

        if (!Enum.TryParse<CommandType>(request.Type.Trim(), ignoreCase: true, out var commandType)
            || !AllowedSingleCommands.Contains(commandType))
        {
            return Results.Json(
                new { error = "Comando non ammesso da questo endpoint." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        if (!TryBuildCommandPayload(commandType, request.Payload, out var payload, out var payloadError))
        {
            return Results.Json(new { error = payloadError }, statusCode: StatusCodes.Status400BadRequest);
        }

        var actor = PanelAuthentication.GetOperatorActor(http.User);
        var result = await commands.IssueAsync(id, commandType, payload, actor, cancellationToken).ConfigureAwait(false);

        return result.Outcome switch
        {
            IssueOutcome.Issued => Results.Accepted(value: new { commandId = result.CommandId!.Value }),
            IssueOutcome.Invalid => Results.Json(new { error = result.Reason ?? "Comando non valido." }, statusCode: StatusCodes.Status400BadRequest),
            IssueOutcome.StationNotFound => Results.Json(new { error = "Postazione non trovata." }, statusCode: StatusCodes.Status404NotFound),
            IssueOutcome.PreconditionFailed when result.Reason == CommandService.SkipNotApplicableReason => Results.Json(
                new
                {
                    error = "Il salto del controllo dei reindirizzamenti vale solo se l'ultima pulizia e' fallita per profilo reindirizzato.",
                    code = "skip_not_applicable",
                },
                statusCode: StatusCodes.Status409Conflict),
            IssueOutcome.TransitionNotAllowed when commandType == CommandType.Shutdown
                && result.CurrentState is StationState.SessionOpen or StationState.InGame
                => Results.Json(
                    new
                    {
                        error = "La postazione ha una sessione aperta: chiudere la sessione prima di spegnere (D-20).",
                        code = "session_open_confirm_required",
                        currentState = result.CurrentState.Value.ToString(),
                    },
                    statusCode: StatusCodes.Status409Conflict),
            IssueOutcome.TransitionNotAllowed => Results.Json(
                new
                {
                    error = "Comando non consentito nello stato attuale della postazione.",
                    code = "state_not_allowed",
                    currentState = result.CurrentState?.ToString(),
                },
                statusCode: StatusCodes.Status409Conflict),
            _ => Results.StatusCode(StatusCodes.Status500InternalServerError),
        };
    }

    private static async Task<IResult> EndAndShutdownAsync(
        Guid id,
        HttpContext http,
        UnderdomeDbContext db,
        ISessionService sessions,
        ICommandService commands,
        IPanelNotifier panelNotifier,
        CancellationToken cancellationToken)
    {
        var (request, readError) = await ReadJsonAsync<EndAndShutdownRequest>(http, cancellationToken).ConfigureAwait(false);
        if (readError is not null || request?.Paid is null)
        {
            return readError ?? Results.Json(new { error = "Campo 'paid' obbligatorio." }, statusCode: StatusCodes.Status400BadRequest);
        }

        var actor = PanelAuthentication.GetOperatorActor(http.User);
        var paid = request.Paid.Value;

        BillView bill;
        Guid endCommandId;
        Guid cleanupCommandId;
        Guid openSessionId;

        await using (var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            var station = await db.Stations
                .SingleOrDefaultAsync(s => s.Id == id, cancellationToken)
                .ConfigureAwait(false);
            if (station is null)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return Results.Json(new { error = "Postazione non trovata." }, statusCode: StatusCodes.Status404NotFound);
            }

            if (station.CurrentState is not (StationState.SessionOpen or StationState.InGame))
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return Results.Json(
                    new
                    {
                        error = "Nessuna sessione aperta da terminare sulla postazione.",
                        code = "state_not_allowed",
                        currentState = station.CurrentState.ToString(),
                    },
                    statusCode: StatusCodes.Status409Conflict);
            }

            var openSession = await db.Sessions.AsNoTracking()
                .SingleOrDefaultAsync(s => s.StationId == id && s.Status == SessionStatus.Open, cancellationToken)
                .ConfigureAwait(false);
            if (openSession is null)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return Results.Json(
                    new { error = "Nessuna sessione aperta sulla postazione." },
                    statusCode: StatusCodes.Status409Conflict);
            }

            openSessionId = openSession.Id;

            var endResult = await sessions.EndSessionAsync(openSessionId, actor, occurredAt: null, cancellationToken)
                .ConfigureAwait(false);
            if (!endResult.IsOk || endResult.Bill is null || endResult.CommandId is null)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return Results.Json(
                    new { error = "Impossibile chiudere la sessione nello stato attuale." },
                    statusCode: StatusCodes.Status409Conflict);
            }

            // Salva nella stessa transazione cosi' SettleBillAsync e le query AsNoTracking vedono stato Closing e Session Closed.
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            var settleResult = await sessions.SettleBillAsync(openSessionId, paid, actor, cancellationToken)
                .ConfigureAwait(false);
            if (!settleResult.IsOk || settleResult.CommandId is null)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return Results.Json(
                    new { error = "Impossibile chiudere il conto della sessione." },
                    statusCode: StatusCodes.Status409Conflict);
            }

            // D-20 / Q46: all'arrivo di CleanupSucceeded il server emettera' automaticamente Shutdown.
            station.PendingShutdownAfterCleanup = true;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            endCommandId = endResult.CommandId.Value;
            cleanupCommandId = settleResult.CommandId.Value;
            bill = paid
                ? endResult.Bill with { PaymentStatus = PaymentStatus.Paid }
                : endResult.Bill;
        }

        // Dopo il commit: dispatch comandi, notifica agente e notifica pannello.
        await commands.TryDispatchAsync(endCommandId, cancellationToken).ConfigureAwait(false);
        await commands.TryDispatchAsync(cleanupCommandId, cancellationToken).ConfigureAwait(false);
        await sessions.TryNotifySessionUpdatedAsync(id, openSessionId, cancellationToken).ConfigureAwait(false);
        await panelNotifier.NotifySessionClosedAsync(bill, cancellationToken).ConfigureAwait(false);
        await panelNotifier.NotifyStationChangedAsync(id, cancellationToken).ConfigureAwait(false);

        return Results.Ok(new { bill, cleanupCommandId });
    }

    private static async Task<IResult> IssueGroupCommandAsync(
        HttpContext http,
        UnderdomeDbContext db,
        StationPresenceTracker presence,
        IWakeService wake,
        ICommandService commands,
        CancellationToken cancellationToken)
    {
        var (request, readError) = await ReadJsonAsync<GroupCommandRequest>(http, cancellationToken).ConfigureAwait(false);
        if (readError is not null || request is null || string.IsNullOrWhiteSpace(request.Action))
        {
            return readError ?? Results.Json(new { error = "Azione di gruppo mancante o non valida." }, statusCode: StatusCodes.Status400BadRequest);
        }

        var action = request.Action.Trim();
        var actor = PanelAuthentication.GetOperatorActor(http.User);

        if (string.Equals(action, "WakeAll", StringComparison.OrdinalIgnoreCase))
        {
            var idByNumber = await db.Stations.AsNoTracking()
                .ToDictionaryAsync(s => s.Number, s => s.Id, cancellationToken)
                .ConfigureAwait(false);

            var wakeResults = await wake.WakeAllAsync(actor, cancellationToken).ConfigureAwait(false);
            var items = wakeResults
                .Select(r => new GroupCommandStationResult(
                    StationId: idByNumber.GetValueOrDefault(r.StationNumber),
                    StationNumber: r.StationNumber,
                    Outcome: r.Result.Outcome.ToString(),
                    CommandId: null,
                    Reason: r.Result.Error))
                .ToList();

            return Results.Ok(new GroupCommandResponse("WakeAll", items));
        }

        CommandType? commandType = action.ToUpperInvariant() switch
        {
            "SHUTDOWNIDLE" => CommandType.Shutdown,
            "MAINTENANCEIDLE" => CommandType.EnterMaintenance,
            _ => null,
        };

        if (commandType is null)
        {
            return Results.Json(
                new { error = "Azione di gruppo non ammessa. Valori consentiti: WakeAll, ShutdownIdle, MaintenanceIdle." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        var canonicalAction = commandType == CommandType.Shutdown ? "ShutdownIdle" : "MaintenanceIdle";

        // PN-04 / Q46: solo postazioni abilitate, Online e in stato Ready (mai con sessione aperta).
        var candidates = await db.Stations.AsNoTracking()
            .Where(s => s.IsEnabled && s.CurrentState == StationState.Ready)
            .OrderBy(s => s.Number)
            .Select(s => new { s.Id, s.Number })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var results = new List<GroupCommandStationResult>();
        foreach (var station in candidates)
        {
            if (presence.Get(station.Id).Connectivity != ConnectivityState.Online)
            {
                continue;
            }

            var issued = await commands.IssueAsync(station.Id, commandType.Value, payload: null, actor, cancellationToken)
                .ConfigureAwait(false);
            results.Add(new GroupCommandStationResult(
                StationId: station.Id,
                StationNumber: station.Number,
                Outcome: issued.Outcome.ToString(),
                CommandId: issued.CommandId,
                Reason: issued.Reason));
        }

        return Results.Ok(new GroupCommandResponse(canonicalAction, results));
    }

    private static async Task<IResult> WakeStationAsync(
        Guid id,
        HttpContext http,
        IWakeService wake,
        CancellationToken cancellationToken)
    {
        var actor = PanelAuthentication.GetOperatorActor(http.User);
        var result = await wake.WakeAsync(id, actor, cancellationToken).ConfigureAwait(false);

        return result.Outcome switch
        {
            WakeOutcome.Sent => Results.Accepted(value: new
            {
                stationId = id,
                targets = result.Targets.Select(static t => t.ToString()).ToArray(),
            }),
            WakeOutcome.NotFound => Results.Json(new { error = "Postazione non trovata." }, statusCode: StatusCodes.Status404NotFound),
            WakeOutcome.Disabled => Results.Json(new { error = "Postazione disabilitata.", code = "Disabled" }, statusCode: StatusCodes.Status409Conflict),
            WakeOutcome.NoMacAddress => Results.Json(new { error = "Indirizzo MAC non configurato per la postazione.", code = "NoMacAddress" }, statusCode: StatusCodes.Status409Conflict),
            WakeOutcome.AlreadyOnline => Results.Json(new { error = "Postazione gia' accesa e connessa.", code = "AlreadyOnline" }, statusCode: StatusCodes.Status409Conflict),
            WakeOutcome.SendFailed => Results.Json(new { error = result.Error ?? "Invio magic packet non riuscito.", code = "SendFailed" }, statusCode: StatusCodes.Status502BadGateway),
            _ => Results.StatusCode(StatusCodes.Status500InternalServerError),
        };
    }

    private static async Task<IResult> CreateEnrollmentCodeAsync(
        Guid id,
        HttpContext http,
        UnderdomeDbContext db,
        AgentAdminService admin,
        CancellationToken cancellationToken)
    {
        var stationNumber = await db.Stations.AsNoTracking()
            .Where(s => s.Id == id)
            .Select(s => (int?)s.Number)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (stationNumber is null)
        {
            return Results.Json(new { error = "Postazione non trovata." }, statusCode: StatusCodes.Status404NotFound);
        }

        var actor = PanelAuthentication.GetOperatorActor(http.User);
        var code = await admin.CreateEnrollmentCodeAsync(stationNumber.Value, actor, "panel", cancellationToken)
            .ConfigureAwait(false);
        if (code is null)
        {
            return Results.Json(new { error = "Postazione non trovata." }, statusCode: StatusCodes.Status404NotFound);
        }

        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new { stationNumber = code.StationNumber, code = code.Code, expiresAt = code.ExpiresAt });
    }

    private static async Task<IResult> RevokeTokenAsync(
        Guid id,
        HttpContext http,
        UnderdomeDbContext db,
        AgentAdminService admin,
        IPanelNotifier panelNotifier,
        CancellationToken cancellationToken)
    {
        var stationNumber = await db.Stations.AsNoTracking()
            .Where(s => s.Id == id)
            .Select(s => (int?)s.Number)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (stationNumber is null)
        {
            return Results.Json(new { error = "Postazione non trovata." }, statusCode: StatusCodes.Status404NotFound);
        }

        var actor = PanelAuthentication.GetOperatorActor(http.User);
        var revoked = await admin.RevokeTokenAsync(stationNumber.Value, actor, "panel", cancellationToken)
            .ConfigureAwait(false);
        if (!revoked)
        {
            return Results.Json(new { error = "Postazione non trovata." }, statusCode: StatusCodes.Status404NotFound);
        }

        await panelNotifier.NotifyStationChangedAsync(id, cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static bool TryBuildCommandPayload(
        CommandType type,
        JsonElement? rawPayload,
        out CommandPayload? payload,
        out string? error)
    {
        payload = null;
        error = null;

        var hasPayload = rawPayload is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined };

        switch (type)
        {
            case CommandType.ShowMessage:
            {
                if (!hasPayload || rawPayload!.Value.ValueKind != JsonValueKind.Object)
                {
                    error = "ShowMessage richiede un payload con il campo 'text'.";
                    return false;
                }

                if (!TryGetPropertyCaseInsensitive(rawPayload.Value, "text", out var textProp)
                    || textProp.ValueKind != JsonValueKind.String)
                {
                    error = "ShowMessage richiede un campo 'text' di tipo stringa.";
                    return false;
                }

                payload = new ShowMessagePayload(textProp.GetString() ?? string.Empty);
                return true;
            }

            case CommandType.CloseApp:
            {
                if (!hasPayload || rawPayload!.Value.ValueKind != JsonValueKind.Object)
                {
                    error = "CloseApp richiede un payload con il campo 'catalogItemId'.";
                    return false;
                }

                if (!TryGetPropertyCaseInsensitive(rawPayload.Value, "catalogItemId", out var itemProp)
                    || itemProp.ValueKind != JsonValueKind.String
                    || !Guid.TryParse(itemProp.GetString(), out var catalogItemId))
                {
                    error = "CloseApp richiede un 'catalogItemId' GUID valido.";
                    return false;
                }

                payload = new CloseAppPayload(catalogItemId);
                return true;
            }

            case CommandType.RetryCleanup:
            {
                // Req: SC-06, AG-03, D-22 - piano 076, par. 5.2: nessun payload oppure { "skipRedirectionCheck": bool };
                // con false si invia null (agenti non aggiornati rifiuterebbero un payload, D-15).
                if (!hasPayload)
                {
                    return true;
                }

                if (rawPayload!.Value.ValueKind != JsonValueKind.Object
                    || !TryGetPropertyCaseInsensitive(rawPayload.Value, "skipRedirectionCheck", out var skipProp)
                    || skipProp.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    error = "RetryCleanup accetta solo un payload con il campo booleano 'skipRedirectionCheck'.";
                    return false;
                }

                payload = skipProp.ValueKind == JsonValueKind.True ? new RetryCleanupPayload(true) : null;
                return true;
            }

            default:
                if (hasPayload)
                {
                    error = $"Il comando {type} non accetta un payload.";
                    return false;
                }

                return true;
        }
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string propertyName, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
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

    private sealed record SingleCommandRequest(string? Type, JsonElement? Payload);

    private sealed record EndAndShutdownRequest(bool? Paid);

    private sealed record GroupCommandRequest(string? Action);

    public sealed record GroupCommandStationResult(
        Guid StationId,
        int StationNumber,
        string Outcome,
        Guid? CommandId,
        string? Reason);

    public sealed record GroupCommandResponse(
        string Action,
        IReadOnlyList<GroupCommandStationResult> Results);
}
