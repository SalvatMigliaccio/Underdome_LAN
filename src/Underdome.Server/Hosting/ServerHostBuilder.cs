using System.Runtime.Versioning;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging.EventLog;
using Microsoft.Extensions.Options;

namespace Underdome.Server.Hosting;

/// <summary>Creazione e configurazione dell'host web (piano 007, par. 5.1). <c>Program.cs</c> non contiene logica.</summary>
public static class ServerHostBuilder
{
    /// <summary>Crea il builder: da servizio il content root e' la cartella dell'eseguibile
    /// (la cartella di lavoro sarebbe System32); aggiunge <c>appsettings.Local.json</c> facoltativo.</summary>
    // Req: SV-01
    public static WebApplicationBuilder CreateBuilder(string[] args)
    {
        var options = new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = OperatingSystem.IsWindows() && WindowsServiceHelpers.IsWindowsService()
                ? AppContext.BaseDirectory
                : null,
        };

        var builder = WebApplication.CreateBuilder(options);

        // Impostazioni locali non versionate (vedi appsettings.Local.json.example). Nessun segreto.
        builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);
        return builder;
    }

    /// <summary>Servizio di Windows, regole "solo HTTPS", cartella dei dati e codici di uscita.</summary>
    // Req: SV-01, SV-05, SC-13, NF-09
    public static IServiceCollection AddUnderdomeHosting(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // Innocuo da console; attivo solo quando il processo e' avviato dal Service Control Manager.
        services.AddWindowsService();

        services.AddOptions<ServiceOptions>()
            .Bind(configuration.GetSection(ServiceOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // Nome del servizio e sorgente dell'Event Log da Service:Name (Q10, Q13).
        services.AddOptions<WindowsServiceLifetimeOptions>()
            .Configure<IOptions<ServiceOptions>>((o, service) => o.ServiceName = service.Value.Name);
        // Solo da servizio: da console resta la sorgente predefinita (nessuna sorgente da creare sul PC di sviluppo).
        if (OperatingSystem.IsWindows() && WindowsServiceHelpers.IsWindowsService())
        {
            ConfigureEventLogSource(services);
        }

        // Req: SC-13, D-24 - solo HTTPS, in ogni ambiente; scatta prima che Kestrel apra la porta.
        services.AddSingleton<IValidateOptions<TransportSecurityOptions>, TransportSecurityOptionsValidator>();
        services.AddOptions<TransportSecurityOptions>().ValidateOnStart();

        services.AddOptions<StorageOptions>()
            .Bind(configuration.GetSection(StorageOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(StorageOptions.HasAbsoluteDataDirectory,
                "Storage:DataDirectory deve essere un percorso assoluto dopo l'espansione delle variabili d'ambiente.")
            // Req: SC-13, D-31 - senza ACL ristretta la chiave della CA (DPAPI LocalMachine) e' leggibile da tutti.
            .Validate<IHostEnvironment>(
                (storage, environment) => storage.RestrictAcl || environment.IsDevelopment(),
                "SC-13: Storage:RestrictAcl=false e' ammesso solo nell'ambiente Development (D-31).")
            .ValidateOnStart();
        services.AddSingleton<DataPaths>();
        services.AddHostedService<DataDirectoryInitializer>();

        services.AddSingleton<HostExitState>();
        services.AddHostedService<BoundAddressesVerifier>();

        return services;
    }

    [SupportedOSPlatform("windows")]
    private static void ConfigureEventLogSource(IServiceCollection services)
        => services.AddOptions<EventLogSettings>()
            .Configure<IOptions<ServiceOptions>>((o, service) => o.SourceName = service.Value.Name);

    /// <summary>Unico endpoint pubblico (Q09 della M1): segnala che il server e' su, senza dati interni.</summary>
    public static IEndpointRouteBuilder MapUnderdomeHealth(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/health", () => Results.Text("ok"));
        return endpoints;
    }
}
