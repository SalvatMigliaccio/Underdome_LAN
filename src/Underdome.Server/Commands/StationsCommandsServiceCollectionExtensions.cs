using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Underdome.Server.Stations;

namespace Underdome.Server.Commands;

/// <summary>Registrazione dei servizi di stato delle postazioni e dei comandi verso gli agenti (piano 011).
/// Da chiamare dopo <c>AddUnderdomePersistence</c> e <c>AddUnderdomeAgents</c>.</summary>
public static class StationsCommandsServiceCollectionExtensions
{
    // Req: CV-01, AG-03, NF-02, NF-06, NF-09, SC-13, WL-05
    public static IServiceCollection AddUnderdomeStationsAndCommands(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<CommandOptions>()
            .Bind(configuration.GetSection(CommandOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<CommandOptions>, CommandOptionsValidator>());

        services.AddScoped<IStationStateService, StationStateService>();
        services.AddScoped<IStationQueries, StationQueries>();
        services.AddSingleton<ICommandDispatcher, CommandDispatcher>();
        services.AddSingleton<ForeignCommandResultLimiter>(); // piano 030, par. 5.2: stato per postazione condiviso tra le richieste
        services.AddScoped<ICommandService, CommandService>();
        services.AddSingleton<CommandExpiryService>();
        services.AddHostedService(sp => sp.GetRequiredService<CommandExpiryService>());
        return services;
    }
}
