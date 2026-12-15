using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Underdome.Contracts.Agents;
using Underdome.Server.Catalog.Remote;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Catalog;

/// <summary>Endpoint REST del pannello per catalogo e media (<c>/api/catalog/*</c>, <c>/api/media/*</c>; piano 019, par. 5.5).</summary>
// Req: PN-10, FE-11, SC-13, SC-14, NF-06, D-35
public static class CatalogEndpoints
{
    /// <summary>Policy di rate limit per operatore di <c>POST /api/media/from-url</c> (piano 048, par. 5.8).</summary>
    public const string RemoteFetchRateLimitPolicy = "remote-media-fetch";

    private const long MaxJsonRequestBytes = 64 * 1024;
    private const long MultipartOverheadBytes = 256 * 1024;

    private static readonly JsonSerializerOptions RequestJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static RouteGroupBuilder MapCatalogEndpoints(this RouteGroupBuilder apiGroup)
    {
        ArgumentNullException.ThrowIfNull(apiGroup);

        var catalog = apiGroup.MapGroup("/catalog");
        catalog.MapGet(string.Empty, ListAsync)
            .RequireAuthorization(PanelAuthentication.OperatorPolicy);
        catalog.MapPost(string.Empty, CreateAsync)
            .RequireAuthorization(PanelAuthentication.AdminPolicy);
        catalog.MapPut("/{id:guid}", UpdateAsync)
            .RequireAuthorization(PanelAuthentication.AdminPolicy);
        catalog.MapDelete("/{id:guid}", DeleteAsync)
            .RequireAuthorization(PanelAuthentication.AdminPolicy);
        catalog.MapPut("/order", ReorderAsync)
            .RequireAuthorization(PanelAuthentication.AdminPolicy);
        catalog.MapPut("/{id:guid}/stations", SetAssignmentsAsync)
            .RequireAuthorization(PanelAuthentication.AdminPolicy);

        var media = apiGroup.MapGroup("/media");
        media.MapPost(string.Empty, UploadMediaAsync)
            .RequireAuthorization(PanelAuthentication.AdminPolicy);
        media.MapPost("/from-url", ImportFromUrlAsync)
            .RequireAuthorization(PanelAuthentication.AdminPolicy)
            .RequireRateLimiting(RemoteFetchRateLimitPolicy);
        media.MapGet("/{sha256}", GetMediaAsync)
            .RequireAuthorization(PanelAuthentication.OperatorPolicy);

        return catalog;
    }

    private static async Task<IResult> ListAsync(
        ICatalogService service,
        CancellationToken cancellationToken)
    {
        var response = await service.ListForPanelAsync(cancellationToken).ConfigureAwait(false);
        return Results.Ok(response);
    }

    private static async Task<IResult> CreateAsync(
        HttpContext http,
        ICatalogService service,
        CancellationToken cancellationToken)
    {
        var (request, readError) = await ReadJsonAsync<CatalogItemRequest>(http, cancellationToken).ConfigureAwait(false);
        if (readError is not null || request is null)
        {
            return readError ?? Results.Json(new { error = "Corpo della richiesta mancante." }, statusCode: StatusCodes.Status400BadRequest);
        }

        if (!TryMapRequest(request, out var input, out var mapError))
        {
            return Results.Json(new { error = mapError }, statusCode: StatusCodes.Status400BadRequest);
        }

        var operatorId = PanelAuthentication.GetOperatorId(http.User);
        var result = await service.CreateAsync(input!, operatorId, cancellationToken).ConfigureAwait(false);
        return result.Status switch
        {
            CatalogResultStatus.Ok => Results.Created($"/api/catalog/{result.Value!.Id}", result.Value),
            CatalogResultStatus.ValidationError => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status400BadRequest),
            _ => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status404NotFound),
        };
    }

    private static async Task<IResult> UpdateAsync(
        Guid id,
        HttpContext http,
        ICatalogService service,
        CancellationToken cancellationToken)
    {
        var (request, readError) = await ReadJsonAsync<CatalogItemRequest>(http, cancellationToken).ConfigureAwait(false);
        if (readError is not null || request is null)
        {
            return readError ?? Results.Json(new { error = "Corpo della richiesta mancante." }, statusCode: StatusCodes.Status400BadRequest);
        }

        if (!TryMapRequest(request, out var input, out var mapError))
        {
            return Results.Json(new { error = mapError }, statusCode: StatusCodes.Status400BadRequest);
        }

        var operatorId = PanelAuthentication.GetOperatorId(http.User);
        var result = await service.UpdateAsync(id, input!, operatorId, cancellationToken).ConfigureAwait(false);
        return result.Status switch
        {
            CatalogResultStatus.Ok => Results.Ok(result.Value),
            CatalogResultStatus.ValidationError => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status400BadRequest),
            _ => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status404NotFound),
        };
    }

    private static async Task<IResult> DeleteAsync(
        Guid id,
        HttpContext http,
        ICatalogService service,
        CancellationToken cancellationToken)
    {
        var operatorId = PanelAuthentication.GetOperatorId(http.User);
        var result = await service.DeleteAsync(id, operatorId, cancellationToken).ConfigureAwait(false);
        return result.Status switch
        {
            CatalogResultStatus.Ok => Results.NoContent(),
            CatalogResultStatus.ValidationError => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status400BadRequest),
            _ => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status404NotFound),
        };
    }

    private static async Task<IResult> ReorderAsync(
        HttpContext http,
        ICatalogService service,
        CancellationToken cancellationToken)
    {
        var (request, readError) = await ReadJsonAsync<CatalogOrderRequest>(http, cancellationToken).ConfigureAwait(false);
        if (readError is not null || request?.OrderedIds is null)
        {
            return readError ?? Results.Json(new { error = "Campo 'orderedIds' obbligatorio." }, statusCode: StatusCodes.Status400BadRequest);
        }

        var operatorId = PanelAuthentication.GetOperatorId(http.User);
        var result = await service.ReorderAsync(request.OrderedIds, operatorId, cancellationToken).ConfigureAwait(false);
        return result.Status switch
        {
            CatalogResultStatus.Ok => Results.Ok(new { catalogVersion = result.Value }),
            CatalogResultStatus.ValidationError => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status400BadRequest),
            _ => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status404NotFound),
        };
    }

    private static async Task<IResult> SetAssignmentsAsync(
        Guid id,
        HttpContext http,
        ICatalogService service,
        CancellationToken cancellationToken)
    {
        var (request, readError) = await ReadJsonAsync<CatalogAssignmentsRequest>(http, cancellationToken).ConfigureAwait(false);
        if (readError is not null || request?.StationIds is null)
        {
            return readError ?? Results.Json(new { error = "Campo 'stationIds' obbligatorio." }, statusCode: StatusCodes.Status400BadRequest);
        }

        var operatorId = PanelAuthentication.GetOperatorId(http.User);
        var result = await service.SetAssignmentsAsync(id, request.StationIds, operatorId, cancellationToken).ConfigureAwait(false);
        return result.Status switch
        {
            CatalogResultStatus.Ok => Results.Ok(result.Value),
            CatalogResultStatus.ValidationError => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status400BadRequest),
            _ => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status404NotFound),
        };
    }

    private static async Task<IResult> UploadMediaAsync(
        HttpContext http,
        IMediaStorageService mediaStorage,
        IOptions<CatalogOptions> catalogOptions,
        CancellationToken cancellationToken)
    {
        if (!http.Request.HasFormContentType)
        {
            return Results.Json(
                new { error = "Contenuto multipart/form-data obbligatorio." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        var maxBytes = catalogOptions.Value.MaxMediaBytes;
        var maxRequestBody = maxBytes + MultipartOverheadBytes;

        var bodySizeFeature = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodySizeFeature is { IsReadOnly: false })
        {
            bodySizeFeature.MaxRequestBodySize = maxRequestBody;
        }

        if (http.Request.ContentLength is { } contentLength && contentLength > maxRequestBody)
        {
            return Results.Json(
                new { error = $"Il file supera la dimensione massima consentita di {maxBytes} byte." },
                statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        var formOptions = new FormOptions
        {
            MultipartBodyLengthLimit = maxRequestBody,
            ValueCountLimit = 16,
            KeyLengthLimit = 256,
        };

        IFormCollection form;
        try
        {
            form = await http.Request.ReadFormAsync(formOptions, cancellationToken).ConfigureAwait(false);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Results.Json(
                new { error = $"Il file supera la dimensione massima consentita di {maxBytes} byte." },
                statusCode: StatusCodes.Status413PayloadTooLarge);
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("limit", StringComparison.OrdinalIgnoreCase))
        {
            return Results.Json(
                new { error = $"Il file supera la dimensione massima consentita di {maxBytes} byte." },
                statusCode: StatusCodes.Status413PayloadTooLarge);
        }
        catch (InvalidDataException)
        {
            return Results.Json(
                new { error = "Richiesta multipart malformata." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        var file = form.Files.GetFile("file");
        if (file is null || form.Files.Count != 1)
        {
            return Results.Json(
                new { error = "Deve essere allegato esattamente un file nel campo 'file'." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        var operatorId = PanelAuthentication.GetOperatorId(http.User);
        await using var stream = file.OpenReadStream();
        var result = await mediaStorage.SaveAsync(stream, file.Length, operatorId, cancellationToken).ConfigureAwait(false);

        return result.Status switch
        {
            MediaUploadStatus.Saved => MediaCreated(result.File!),
            MediaUploadStatus.PayloadTooLarge => Results.Json(
                new { error = result.Error },
                statusCode: StatusCodes.Status413PayloadTooLarge),
            _ => Results.Json(
                new { error = result.Error },
                statusCode: StatusCodes.Status400BadRequest),
        };
    }

    // Req: D-35, PN-10, FE-11, PN-14, NF-06, NF-10 - piano 048, par. 5.8.
    private static async Task<IResult> ImportFromUrlAsync(
        HttpContext http,
        IRemoteMediaImporter importer,
        IOptions<CatalogOptions> catalogOptions,
        CancellationToken cancellationToken)
    {
        var (request, readError) = await ReadJsonAsync<MediaFromUrlRequest>(http, cancellationToken).ConfigureAwait(false);
        if (readError is IStatusCodeHttpResult { StatusCode: StatusCodes.Status413PayloadTooLarge })
        {
            return readError;
        }

        // Corpo assente, vuoto, malformato o senza 'url': l'importatore risponde invalid-url (con audit).
        var operatorId = PanelAuthentication.GetOperatorId(http.User);
        var result = await importer.ImportAsync(request?.Url, operatorId, cancellationToken).ConfigureAwait(false);
        if (result.Succeeded)
        {
            return MediaCreated(result.File!);
        }

        var error = result.Error ?? RemoteFetchError.ConnectionFailed;
        http.Response.Headers.CacheControl = "no-store";
        return Results.Json(
            new
            {
                error = RemoteFetchErrors.Message(error, catalogOptions.Value.MaxMediaBytes, result.UpstreamStatus),
                code = RemoteFetchErrors.Code(error),
            },
            statusCode: RemoteFetchErrors.HttpStatus(error));
    }

    /// <summary>Corpo identico per <c>POST /api/media</c> e <c>POST /api/media/from-url</c> (piano 048, par. 5.8).</summary>
    private static IResult MediaCreated(MediaFile file)
        => Results.Created(
            $"/api/media/{file.Sha256}",
            new
            {
                id = file.Id,
                sha256 = file.Sha256,
                contentType = file.ContentType,
                width = file.Width,
                height = file.Height,
                url = $"/api/media/{file.Sha256}",
            });

    private static async Task<IResult> GetMediaAsync(
        string sha256,
        HttpContext http,
        IMediaStorageService mediaStorage,
        CancellationToken cancellationToken)
    {
        var result = await mediaStorage.TryOpenForPanelAsync(sha256, cancellationToken).ConfigureAwait(false);
        return BuildMediaHttpResult(http, result);
    }

    internal static IResult BuildMediaHttpResult(HttpContext http, MediaReadResult result)
    {
        if (result.Status == MediaReadStatus.InvalidHash)
        {
            return Results.Json(
                new { error = "Identificativo media (SHA-256) non valido." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        if (result.Status == MediaReadStatus.NotFound || result.Stream is null)
        {
            return Results.Json(
                new { error = "Immagine non trovata." },
                statusCode: StatusCodes.Status404NotFound);
        }

        var etag = $"\"{result.Sha256}\"";
        ApplyMediaSecurityHeaders(http.Response, etag);

        if (http.Request.Headers.TryGetValue(HeaderNames.IfNoneMatch, out var ifNoneMatch)
            && string.Equals(ifNoneMatch.ToString().Trim(), etag, StringComparison.Ordinal))
        {
            result.Stream.Dispose();
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        return Results.File(result.Stream, contentType: result.ContentType!);
    }

    private static void ApplyMediaSecurityHeaders(HttpResponse response, string etag)
    {
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.ContentSecurityPolicy = "default-src 'none'";
        response.Headers.CacheControl = "private, max-age=31536000, immutable";
        response.Headers.ETag = etag;
    }

    private static bool TryMapRequest(CatalogItemRequest request, out CatalogItemInput? input, out string? error)
    {
        if (string.IsNullOrWhiteSpace(request.Kind)
            || !Enum.TryParse<CatalogItemKind>(request.Kind.Trim(), ignoreCase: true, out var kind)
            || !Enum.IsDefined(kind))
        {
            input = null;
            error = "Campo 'kind' mancante o non valido (valori ammessi: Game, Launcher, App).";
            return false;
        }

        var launcher = CatalogLauncher.None;
        if (!string.IsNullOrWhiteSpace(request.Launcher))
        {
            if (!Enum.TryParse(request.Launcher.Trim(), ignoreCase: true, out launcher) || !Enum.IsDefined(launcher))
            {
                input = null;
                error = "Campo 'launcher' non valido (valori ammessi: None, Steam, Epic, Riot, BattleNet).";
                return false;
            }
        }

        input = new CatalogItemInput(
            request.Name,
            kind,
            launcher,
            request.LaunchCommand,
            request.LaunchArguments,
            request.ExecutableMatchers,
            request.Description,
            request.CoverMediaId,
            request.LogoMediaId,
            request.Row,
            request.SortOrder,
            request.StationIds);
        error = null;
        return true;
    }

    private static async Task<(T? Value, IResult? Error)> ReadJsonAsync<T>(
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var bodySize = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodySize is { IsReadOnly: false })
        {
            bodySize.MaxRequestBodySize = MaxJsonRequestBytes;
        }

        if (http.Request.ContentLength is > MaxJsonRequestBytes)
        {
            return (default, Results.Json(new { error = "Richiesta troppo grande." }, statusCode: StatusCodes.Status413PayloadTooLarge));
        }

        try
        {
            var value = await JsonSerializer.DeserializeAsync<T>(http.Request.Body, RequestJsonOptions, cancellationToken)
                .ConfigureAwait(false);
            return value is null
                ? (default, Results.Json(new { error = "Corpo JSON vuoto o non valido." }, statusCode: StatusCodes.Status400BadRequest))
                : (value, null);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return (default, Results.Json(new { error = "Richiesta troppo grande." }, statusCode: StatusCodes.Status413PayloadTooLarge));
        }
        catch (JsonException)
        {
            return (default, Results.Json(new { error = "Corpo JSON malformato." }, statusCode: StatusCodes.Status400BadRequest));
        }
    }

    private sealed record CatalogItemRequest(
        string? Name,
        string? Kind,
        string? Launcher,
        string? LaunchCommand,
        string? LaunchArguments,
        IReadOnlyList<string>? ExecutableMatchers,
        string? Description,
        Guid? CoverMediaId,
        Guid? LogoMediaId,
        string? Row,
        int? SortOrder,
        IReadOnlyList<Guid>? StationIds);

    private sealed record MediaFromUrlRequest(string? Url);

    private sealed record CatalogOrderRequest(IReadOnlyList<Guid>? OrderedIds);

    private sealed record CatalogAssignmentsRequest(IReadOnlyList<Guid>? StationIds);
}
