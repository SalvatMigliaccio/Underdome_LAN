using Underdome.Server.Agents;
using Underdome.Server.Hosting;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence;
using Underdome.Server.Time;
using Underdome.Server.Wake;

namespace Underdome.Server.Admin;

/// <summary>
/// Host minimo della riga di comando <c>admin</c> (piano 010, par. 5.8): stessa configurazione del servizio
/// (cartella dell'eseguibile, <c>appsettings.json</c>, <c>appsettings.{Ambiente}.json</c>, <c>appsettings.Local.json</c>),
/// cartella dei dati e database. Niente Kestrel, hub o servizi ospitati: l'host non viene mai avviato.
/// L'ambiente viene da <c>ASPNETCORE_ENVIRONMENT</c> come per il servizio (predefinito Production).
/// </summary>
// Req: SC-13, NF-09
public static class AdminHost
{
    /// <summary>Risolve l'ambiente dell'host admin da <c>ASPNETCORE_ENVIRONMENT</c>/<c>DOTNET_ENVIRONMENT</c> (predefinito Production).</summary>
    public static string ResolveEnvironment()
        => Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
            ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
            ?? Environments.Production;

    public static IHost Build(Action<HostApplicationBuilder>? configure = null)
    {
        var environment = ResolveEnvironment();
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = [],
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = environment,
        });
        builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);

        // Solo avvisi ed errori, su stderr: la console resta per il risultato del comando. Mai codici nei log.
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        builder.Services.AddOptions<StorageOptions>()
            .Bind(builder.Configuration.GetSection(StorageOptions.SectionName))
            .ValidateDataAnnotations();
        builder.Services.AddSingleton<DataPaths>();
        builder.Services.AddUnderdomeDatabaseAccess(builder.Configuration);
        builder.Services.AddUnderdomeServerTimeZone(builder.Configuration);
        builder.Services.AddUnderdomeAgentAdministration(builder.Configuration);
        builder.Services.AddUnderdomeWakeCore(builder.Configuration);
        builder.Services.AddUnderdomePanelAuthCore(builder.Configuration);

        configure?.Invoke(builder);
        return builder.Build();
    }
}
