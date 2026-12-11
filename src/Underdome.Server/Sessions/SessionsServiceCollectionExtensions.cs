using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Underdome.Server.Sessions;

/// <summary>Registrazione dei servizi di sessioni, richieste di accesso e conto sul server (piano 012).
/// Da chiamare dopo <c>AddUnderdomePersistence</c>, <c>AddUnderdomeAgents</c> e <c>AddUnderdomeStationsAndCommands</c>.</summary>
public static class SessionsServiceCollectionExtensions
{
    // Req: TR-01, TR-02, TR-03, TR-04, TR-05, CV-01, CV-03, D-08, D-19, D-23, PN-06, PN-07, NF-06, NF-09
    public static IServiceCollection AddUnderdomeSessions(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<SessionOptions>()
            .Bind(configuration.GetSection(SessionOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<SessionOptions>, SessionOptionsValidator>());

        services.AddOptions<SessionMonitoringOptions>()
            .Bind(configuration.GetSection(SessionMonitoringOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<SessionMonitoringOptions>, SessionMonitoringOptionsValidator>());

        services.AddScoped<ISessionBilling, SessionBilling>();
        services.AddScoped<ISessionService, SessionService>();
        services.AddSingleton<AccessRequestExpiryService>();
        services.AddHostedService(sp => sp.GetRequiredService<AccessRequestExpiryService>());
        services.AddSingleton<SessionHourlyMonitor>();
        services.AddHostedService(sp => sp.GetRequiredService<SessionHourlyMonitor>());
        return services;
    }
}
