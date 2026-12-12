using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Underdome.Server.Catalog;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Sessions;
using Underdome.Server.Stations;

namespace Underdome.Server.Panel.Endpoints;

/// <summary>Registrazione delle API REST del pannello, del notificatore real-time e dell'hub <c>/hubs/panel</c>
/// (piano 017, par. 5.1–5.5).</summary>
// Req: PN-01, PN-02, PN-03, PN-04, PN-05, WL-02, WL-03, SC-13, SC-14, D-20, NF-02, NF-06
public static class PanelApiServiceCollectionExtensions
{
    public static IServiceCollection AddUnderdomePanelApi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddScoped<IPanelStationQueries, PanelStationQueries>();
        services.AddScoped<ISessionReportsService, SessionReportsService>();
        services.AddSingleton<IPanelConnectionRegistry, PanelConnectionRegistry>();
        services.AddSingleton<PanelConnectionRevalidator>();
        services.AddHostedService(sp => sp.GetRequiredService<PanelConnectionRevalidator>());
        services.AddSingleton<IPanelNotifier, PanelNotifier>();

        services.AddOptions<HubOptions<PanelHub>>().Configure(hub =>
        {
            hub.EnableDetailedErrors = false;
            hub.KeepAliveInterval = TimeSpan.FromSeconds(15);
            hub.ClientTimeoutInterval = TimeSpan.FromSeconds(30);
        });

        return services;
    }

    public static IEndpointRouteBuilder MapUnderdomePanelApi(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var api = endpoints.MapGroup("/api")
            .AddEndpointFilter<PanelCsrfEndpointFilter>();

        api.MapStationEndpoints();
        api.MapAccessRequestEndpoints();
        api.MapAlertEndpoints();
        api.MapSessionEndpoints();
        api.MapReportEndpoints();
        api.MapCatalogEndpoints();
        api.MapConfigEndpoints();

        endpoints.MapHub<PanelHub>(
            PanelHub.HubPath,
            o => o.Transports = HttpTransportType.WebSockets | HttpTransportType.ServerSentEvents);

        return endpoints;
    }
}
