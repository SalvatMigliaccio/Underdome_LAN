using Microsoft.Extensions.Options;

namespace Underdome.Server.Catalog;

/// <summary>Registrazione dei servizi e delle opzioni del catalogo e media (piano 019, par. 5.3–5.6).</summary>
// Req: PN-10, FE-09, FE-10, FE-11, SC-13, NF-06, NF-09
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

        return services;
    }
}
