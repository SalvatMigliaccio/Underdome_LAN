using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Underdome.Server.Persistence;
using Underdome.Server.Time;

namespace Underdome.Server.Backup;

/// <summary>Registrazione del backup giornaliero (piano 015). Da chiamare dopo
/// <c>AddUnderdomePersistence</c>, che lega la sezione <c>Backup</c> e il database.</summary>
public static class BackupServiceCollectionExtensions
{
    // Req: SV-03, NF-04, NF-06, NF-09
    public static IServiceCollection AddUnderdomeBackup(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddUnderdomeServerTimeZone(configuration);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<BackupOptions>, BackupOptionsValidator>());
        services.AddOptions<BackupOptions>().ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IFileSystem, PhysicalFileSystem>();
        services.AddSingleton<BackupRunner>();
        services.AddSingleton<IBackupRunner>(sp => sp.GetRequiredService<BackupRunner>());
        services.AddHostedService<BackupScheduler>();
        return services;
    }
}
