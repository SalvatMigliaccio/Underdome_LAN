using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Underdome.Server.Agents;
using Underdome.Server.Time;

namespace Underdome.Server.Wake;

/// <summary>Registrazione dei servizi di Wake-on-LAN e sveglie programmate (piano 014).
/// Da chiamare dopo <c>AddUnderdomePersistence</c>, <c>AddUnderdomeAgents</c> e <c>AddUnderdomeStationsAndCommands</c>.</summary>
public static class WakeServiceCollectionExtensions
{
    /// <summary>Opzioni e servizi di invio WoL usati anche dalla riga di comando <c>admin wake</c> (nessun servizio ospitato).</summary>
    // Req: WL-01, RT-04, NF-09
    public static IServiceCollection AddUnderdomeWakeCore(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddUnderdomeServerTimeZone(configuration);
        services.AddOptions<WakeOptions>()
            .Bind(configuration.GetSection(WakeOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<WakeOptions>, WakeOptionsValidator>());

        services.TryAddSingleton<StationPresenceTracker>();
        services.TryAddSingleton<INetworkInterfaceProvider, SystemNetworkInterfaceProvider>();
        services.TryAddSingleton<BroadcastAddressResolver>();
        services.TryAddSingleton<IWakePacketSender, UdpWakePacketSender>();
        services.TryAddScoped<IWakeService, WakeService>();
        return services;
    }

    /// <summary>Servizi WoL completi per l'host del server, inclusi monitor di timeout e sveglie programmate.</summary>
    // Req: WL-01, WL-02, WL-03, D-21, RT-04, NF-06, NF-09
    public static IServiceCollection AddUnderdomeWake(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddUnderdomeWakeCore(configuration);

        services.AddSingleton<WakeTimeoutMonitor>();
        services.AddHostedService(sp => sp.GetRequiredService<WakeTimeoutMonitor>());
        services.AddSingleton<WakeScheduleService>();
        services.AddHostedService(sp => sp.GetRequiredService<WakeScheduleService>());
        return services;
    }
}
