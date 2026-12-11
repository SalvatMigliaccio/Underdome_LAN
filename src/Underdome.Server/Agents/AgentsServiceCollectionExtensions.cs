using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Agents;
using Underdome.Server.Agents.Ingestion;

namespace Underdome.Server.Agents;

/// <summary>Registrazione di agenti, autenticazione per postazione e hub (piano 010). Da chiamare dopo
/// <c>AddUnderdomePersistence</c>.</summary>
public static class AgentsServiceCollectionExtensions
{
    /// <summary>Opzioni e servizi usati anche dalla riga di comando <c>admin</c> (nessun hub, nessun servizio ospitato).</summary>
    // Req: SC-13, NF-09
    public static IServiceCollection AddUnderdomeAgentAdministration(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<AgentOptions>()
            .Bind(configuration.GetSection(AgentOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(AgentOptions.IsConsistent,
                "NF-09: Agents:EnrollRateLimit (PermitLimit >= 1, GlobalPermitLimit >= PermitLimit, WindowSeconds >= 1), AlertRateLimit (PermitLimit >= 1, WindowSeconds >= 1), HubClientTimeoutSeconds > HubKeepAliveSeconds, OfflineAfterSeconds > HeartbeatIntervalSeconds.")
            .ValidateOnStart();
        services.AddSingleton<IAgentConnectionRegistry, AgentConnectionRegistry>();
        services.AddScoped<AgentAdminService>();
        return services;
    }

    // Req: SC-13, AG-02, PN-05, NF-09
    public static IServiceCollection AddUnderdomeAgents(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddUnderdomeAgentAdministration(configuration);

        services.AddAuthentication()
            .AddScheme<AgentTokenAuthenticationOptions, AgentTokenAuthenticationHandler>(AgentAuthentication.Scheme, null);
        services.AddAuthorizationBuilder()
            .AddPolicy(AgentAuthentication.PolicyName, policy => policy
                .AddAuthenticationSchemes(AgentAuthentication.Scheme)
                .RequireAuthenticatedUser()
                .RequireClaim(AgentAuthentication.StationIdClaim));

        // Req: SC-13, NF-04, Q22 - finestra fissa per IP remoto concatenata a una finestra globale multi-IP
        // su POST /agent/enroll: oltre il limite 429. Il limiter per IP precede il globale cosi' un singolo IP
        // rumoroso non esaurisce il budget globale.
        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.AddPolicy(EnrollmentEndpoints.RateLimitPolicy, _ => RateLimitPartition.GetNoLimiter("chained"));
            limiter.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext, string>(http =>
                {
                    if (!IsEnrollEndpoint(http))
                    {
                        return RateLimitPartition.GetNoLimiter("other");
                    }

                    var limit = http.RequestServices.GetRequiredService<IOptions<AgentOptions>>().Value.EnrollRateLimit;
                    return RateLimitPartition.GetFixedWindowLimiter(
                        NetworkFormats.NormalizeIp(http.Connection.RemoteIpAddress) ?? "unknown",
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = limit.PermitLimit,
                            Window = TimeSpan.FromSeconds(limit.WindowSeconds),
                            QueueLimit = 0,
                            AutoReplenishment = true,
                        });
                }),
                PartitionedRateLimiter.Create<HttpContext, string>(http =>
                {
                    if (!IsEnrollEndpoint(http))
                    {
                        return RateLimitPartition.GetNoLimiter("other");
                    }

                    var limit = http.RequestServices.GetRequiredService<IOptions<AgentOptions>>().Value.EnrollRateLimit;
                    return RateLimitPartition.GetFixedWindowLimiter(
                        "enroll-global",
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = limit.GlobalPermitLimit,
                            Window = TimeSpan.FromSeconds(limit.WindowSeconds),
                            QueueLimit = 0,
                            AutoReplenishment = true,
                        });
                }));
        });

        services.AddSignalR();
        services.AddOptions<HubOptions<AgentHub>>().Configure(hub =>
        {
            // MapHub legge HubOptions<AgentHub> prima di HostRunner.RunAsync: non risolviamo qui IOptions<AgentOptions>.Value
            // cosi' eventuali opzioni Agents:* non valide vengono intercettate da ValidateOnStart dentro HostRunner (EventId 1002, codice 3; D-30, NF-09).
            var section = configuration.GetSection(AgentOptions.SectionName);
            if (TryReadPositiveInt(section, nameof(AgentOptions.HubKeepAliveSeconds), out var keepAlive))
            {
                hub.KeepAliveInterval = TimeSpan.FromSeconds(keepAlive);
            }

            if (TryReadPositiveInt(section, nameof(AgentOptions.HubClientTimeoutSeconds), out var clientTimeout))
            {
                hub.ClientTimeoutInterval = TimeSpan.FromSeconds(clientTimeout);
            }

            if (TryReadPositiveInt(section, nameof(AgentOptions.MaxMessageBytes), out var maxBytes))
            {
                hub.MaximumReceiveMessageSize = maxBytes;
            }

            hub.EnableDetailedErrors = false;
        });

        services.AddSingleton<StationPresenceTracker>();
        services.AddSingleton<StationPresenceService>();
        services.AddScoped<EnrollmentService>();
        services.AddSingleton<AgentConnectionRevalidator>();
        services.AddHostedService(sp => sp.GetRequiredService<AgentConnectionRevalidator>());
        services.AddSingleton<PresenceMonitor>();
        services.AddHostedService(sp => sp.GetRequiredService<PresenceMonitor>());
        return services;
    }

    /// <summary>Ricezione eventi e segnalazioni degli agenti (piano 013). Da chiamare dopo
    /// <c>AddUnderdomeAgents</c>, <c>AddUnderdomeStationsAndCommands</c> e <c>AddUnderdomeSessions</c>.</summary>
    // Req: TR-04, NF-04, AG-04, PN-05, SC-13
    public static IServiceCollection AddUnderdomeAgentIngestion(this IServiceCollection services)
    {
        services.AddSingleton<AgentAlertRateLimiter>();
        services.AddScoped<IAgentEventIngestionService, AgentEventIngestionService>();
        services.AddScoped<IAgentAlertIngestionService, AgentAlertIngestionService>();
        return services;
    }

    private static bool IsEnrollEndpoint(HttpContext http)
        => string.Equals(
            http.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName,
            EnrollmentEndpoints.RateLimitPolicy,
            StringComparison.Ordinal);

    private static bool TryReadPositiveInt(IConfigurationSection section, string key, out int value)
        => int.TryParse(section[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value > 0;

    /// <summary>Middleware: autenticazione, autorizzazione e rate limiting (dopo il routing implicito).</summary>
    public static IApplicationBuilder UseUnderdomeAgents(this IApplicationBuilder app)
    {
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        return app;
    }

    /// <summary><c>POST /agent/enroll</c> e hub <c>/hubs/agent</c> (solo WebSocket).</summary>
    public static IEndpointRouteBuilder MapUnderdomeAgents(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapUnderdomeAgentEnrollment();
        endpoints.MapHub<AgentHub>(AgentProtocol.HubPath, o => o.Transports = HttpTransportType.WebSockets);
        return endpoints;
    }
}
