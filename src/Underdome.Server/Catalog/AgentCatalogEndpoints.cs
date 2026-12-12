using Underdome.Contracts.Agents;
using Underdome.Server.Agents;

namespace Underdome.Server.Catalog;

/// <summary>
/// Endpoint HTTP autenticati con <see cref="AgentAuthentication.PolicyName"/> (Bearer token postazione, mai cookie)
/// per la sincronizzazione del catalogo e il download dei media verso gli agenti (piano 019, par. 5.5; FE-09, FE-11, SC-13).
/// </summary>
// Req: FE-09, FE-11, SC-13
public static class AgentCatalogEndpoints
{
    public static IEndpointRouteBuilder MapUnderdomeAgentCatalog(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapGet(AgentProtocol.CatalogPath, GetCatalogAsync)
            .RequireAuthorization(AgentAuthentication.PolicyName);

        endpoints.MapGet($"{AgentProtocol.MediaPathPrefix}/{{sha256}}", GetMediaAsync)
            .RequireAuthorization(AgentAuthentication.PolicyName);

        return endpoints;
    }

    private static async Task<IResult> GetCatalogAsync(
        HttpContext http,
        ICatalogService catalogService,
        CancellationToken cancellationToken)
    {
        // SC-13: StationId sempre e solo dal claim del token Bearer dell'agente, mai da parametro.
        var stationId = AgentAuthentication.StationId(http.User);
        http.Response.Headers.CacheControl = "no-store";
        var catalog = await catalogService.GetForAgentAsync(stationId, cancellationToken).ConfigureAwait(false);
        return Results.Ok(catalog);
    }

    private static async Task<IResult> GetMediaAsync(
        string sha256,
        HttpContext http,
        IMediaStorageService mediaStorage,
        CancellationToken cancellationToken)
    {
        var stationId = AgentAuthentication.StationId(http.User);
        var result = await mediaStorage.TryOpenForAgentAsync(stationId, sha256, cancellationToken).ConfigureAwait(false);
        return CatalogEndpoints.BuildMediaHttpResult(http, result);
    }
}
