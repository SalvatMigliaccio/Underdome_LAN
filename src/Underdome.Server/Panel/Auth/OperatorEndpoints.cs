using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Underdome.Server.Persistence;

namespace Underdome.Server.Panel.Auth;

/// <summary>Endpoint REST di gestione operatori (<c>/api/operators</c>, solo <c>Admin</c>; piano 016, par. 5.6).</summary>
// Req: PN-14, SC-14, NF-06
public static class OperatorEndpoints
{
    private const long MaxRequestBytes = 4096;

    public static RouteGroupBuilder MapOperatorEndpoints(this RouteGroupBuilder apiGroup)
    {
        var operators = apiGroup.MapGroup("/operators")
            .RequireAuthorization(PanelAuthentication.AdminPolicy);

        operators.MapGet(string.Empty, ListAsync);
        operators.MapPost(string.Empty, CreateAsync);
        operators.MapPut("/{id:guid}", UpdateAsync);

        return operators;
    }

    private static async Task<IResult> ListAsync(OperatorService service, CancellationToken cancellationToken)
    {
        var list = await service.ListAllAsync(cancellationToken).ConfigureAwait(false);
        return Results.Ok(list);
    }

    private static async Task<IResult> CreateAsync(HttpContext http, OperatorService service, CancellationToken cancellationToken)
    {
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = MaxRequestBytes;
        }

        CreateOperatorRequest? request;
        try
        {
            request = await JsonSerializer.DeserializeAsync<CreateOperatorRequest>(http.Request.Body, JsonDefaults.Options, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or BadHttpRequestException)
        {
            return Results.Json(new { error = "Richiesta non valida." }, statusCode: StatusCodes.Status400BadRequest);
        }

        if (request is null
            || string.IsNullOrWhiteSpace(request.Name)
            || string.IsNullOrEmpty(request.Pin)
            || !OperatorService.TryParseRole(request.Role, out var role))
        {
            return Results.Json(new { error = "Richiesta non valida." }, statusCode: StatusCodes.Status400BadRequest);
        }

        var actor = PanelAuthentication.GetOperatorActor(http.User);
        var result = await service.CreateAsync(request.Name, request.Pin, role, actor, "panel", cancellationToken)
            .ConfigureAwait(false);

        return result.Status switch
        {
            OperatorMutationStatus.Ok => Results.Created($"/api/operators/{result.Operator!.Id:D}", result.Operator),
            OperatorMutationStatus.Conflict => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status409Conflict),
            _ => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status400BadRequest),
        };
    }

    private static async Task<IResult> UpdateAsync(Guid id, HttpContext http, OperatorService service, CancellationToken cancellationToken)
    {
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = MaxRequestBytes;
        }

        UpdateOperatorRequest? request;
        try
        {
            request = await JsonSerializer.DeserializeAsync<UpdateOperatorRequest>(http.Request.Body, JsonDefaults.Options, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or BadHttpRequestException)
        {
            return Results.Json(new { error = "Richiesta non valida." }, statusCode: StatusCodes.Status400BadRequest);
        }

        if (request is null)
        {
            return Results.Json(new { error = "Richiesta non valida." }, statusCode: StatusCodes.Status400BadRequest);
        }

        Persistence.Entities.OperatorRole? role = null;
        if (request.Role is not null)
        {
            if (!OperatorService.TryParseRole(request.Role, out var parsedRole))
            {
                return Results.Json(new { error = "Ruolo operatore non valido." }, statusCode: StatusCodes.Status400BadRequest);
            }

            role = parsedRole;
        }

        var actor = PanelAuthentication.GetOperatorActor(http.User);
        var command = new UpdateOperatorCommand(request.Name, role, request.IsEnabled, request.NewPin, request.Unlock);
        var result = await service.UpdateAsync(id, command, actor, cancellationToken).ConfigureAwait(false);

        return result.Status switch
        {
            OperatorMutationStatus.Ok => Results.Ok(result.Operator),
            OperatorMutationStatus.NotFound => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status404NotFound),
            OperatorMutationStatus.Conflict => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status409Conflict),
            _ => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status400BadRequest),
        };
    }

    private sealed record CreateOperatorRequest(string? Name, string? Pin, string? Role);

    private sealed record UpdateOperatorRequest(
        string? Name,
        string? Role,
        bool? IsEnabled,
        string? NewPin,
        bool? Unlock);
}
