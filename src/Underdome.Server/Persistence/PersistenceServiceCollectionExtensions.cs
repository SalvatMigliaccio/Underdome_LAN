using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Underdome.Server.Persistence;

/// <summary>Registrazione della persistenza (piano 009). Da chiamare dopo <c>AddUnderdomeHosting</c>:
/// l'ordine dei servizi ospitati fa partire il database dopo la cartella dei dati.</summary>
public static class PersistenceServiceCollectionExtensions
{
    // Req: SV-02, NF-04, NF-09, CV-01, NF-06
    public static IServiceCollection AddUnderdomePersistence(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<DatabaseOptions>()
            .Bind(configuration.GetSection(DatabaseOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<BackupOptions>()
            .Bind(configuration.GetSection(BackupOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<DatabaseLocation>();
        services.AddDbContext<UnderdomeDbContext>((sp, options) =>
            UnderdomeDbContextOptions.Configure(options, sp.GetRequiredService<DatabaseLocation>().ConnectionString));

        services.AddScoped<ISettingsStore, SettingsStore>();
        services.AddScoped<IAuditWriter, AuditWriter>();
        services.AddScoped<IAlertWriter, AlertWriter>();

        services.AddHostedService<DatabaseInitializer>();
        return services;
    }
}
