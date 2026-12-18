using System.Net;
using Microsoft.Extensions.Options;
using Underdome.Server.Catalog.Remote;

namespace Underdome.Server.Catalog;

/// <summary>Registrazione dei servizi e delle opzioni del catalogo e media (piano 019, par. 5.3–5.6; piano 048, par. 5.5).</summary>
// Req: PN-10, FE-09, FE-10, FE-11, SC-13, NF-06, NF-09, D-35
public static class CatalogServiceCollectionExtensions
{
    public static IServiceCollection AddUnderdomeCatalog(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<CatalogOptions>()
            .Bind(configuration.GetSection(CatalogOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<CatalogOptions>, CatalogOptionsValidator>();

        services.AddScoped<IMediaStorageService, MediaStorageService>();
        services.AddScoped<ICatalogService, CatalogService>();
        services.AddHostedService<CatalogMatcherStartupCheck>();

        services.AddUnderdomeRemoteMedia(configuration);

        return services;
    }

    /// <summary>Importazione di immagini da indirizzo https con il client HTTP blindato contro SSRF (piano 048, D-35).</summary>
    // Req: D-35, SC-13, SV-04, NF-09
    private static void AddUnderdomeRemoteMedia(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RemoteFetchOptions>()
            .Bind(configuration.GetSection(RemoteFetchOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<RemoteFetchOptions>, RemoteFetchOptionsValidator>();

        services.AddSingleton<IDnsResolver, SystemDnsResolver>();
        services.AddSingleton<ILocalNetworkAddresses, SystemLocalNetworkAddresses>();
        services.AddSingleton<ISocketConnector, SystemSocketConnector>();
        services.AddSingleton<GuardedConnectCallback>();
        services.AddSingleton<RemoteFetchGate>();
        services.AddSingleton<IRemoteFetchRateLimitAudit, RemoteFetchRateLimitAudit>();
        services.AddScoped<IRemoteMediaImporter, RemoteMediaImporter>();

        services.AddHttpClient(RemoteMediaImporter.HttpClientName, client =>
            {
                // Il timeout totale lo governa RemoteMediaImporter (TotalTimeoutSeconds); nessun header predefinito.
                client.Timeout = Timeout.InfiniteTimeSpan;
                client.DefaultRequestHeaders.Clear();
            })
            .ConfigurePrimaryHttpMessageHandler(sp => CreateRemoteMediaHandler(
                sp.GetRequiredService<IOptionsMonitor<RemoteFetchOptions>>().CurrentValue,
                sp.GetRequiredService<GuardedConnectCallback>()))
            // I logger predefiniti di IHttpClientFactory scriverebbero l'indirizzo completo, query compresa.
            .RemoveAllLoggers();
    }

    /// <summary>Gestore primario del client <c>RemoteMedia</c> (piano 048, par. 5.5): IP controllati alla connessione,
    /// niente proxy, redirect automatici, cookie, credenziali o decompressione; certificato sempre validato.</summary>
    // Req: D-35, SC-13, SV-04
    public static SocketsHttpHandler CreateRemoteMediaHandler(RemoteFetchOptions options, GuardedConnectCallback connectCallback)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(connectCallback);
        return new SocketsHttpHandler
        {
            ConnectCallback = connectCallback.ConnectAsync,
            UseProxy = false,
            Proxy = null,
            AllowAutoRedirect = false,
            UseCookies = false,
            Credentials = null,
            PreAuthenticate = false,
            DefaultProxyCredentials = null,
            AutomaticDecompression = DecompressionMethods.None,
            MaxResponseHeadersLength = options.MaxResponseHeadersKb,
            MaxConnectionsPerServer = 2,
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
            ConnectTimeout = TimeSpan.FromSeconds(options.ConnectTimeoutSeconds),
        };
    }
}
