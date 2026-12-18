using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Agents;
using Underdome.Domain.Stations;
using Underdome.Server.Agents.Ingestion;
using Underdome.Server.Catalog;
using Underdome.Server.Catalog.Remote;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence;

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

        // Req: SC-13, SC-14, NF-04, Q22, Q43, D-35 - finestra fissa per IP remoto concatenata a una finestra globale multi-IP
        // su POST /agent/enroll (piano 010) e POST /api/auth/login (piano 016): oltre il limite 429.
        // Il limiter per IP precede il globale cosi' un singolo IP rumoroso non esaurisce il budget globale.
        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.OnRejected = (context, cancellationToken) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    var seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
                    context.HttpContext.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
                }

                // Piano 048, par. 5.8: l'importazione da indirizzo risponde con il corpo { error, code } del pannello.
                if (string.Equals(GetRateLimitPolicy(context.HttpContext), CatalogEndpoints.RemoteFetchRateLimitPolicy, StringComparison.Ordinal))
                {
                    return OnRemoteFetchRejectedAsync(context, cancellationToken);
                }

                return ValueTask.CompletedTask;
            };
            limiter.AddPolicy(EnrollmentEndpoints.RateLimitPolicy, _ => RateLimitPartition.GetNoLimiter("chained"));
            limiter.AddPolicy(AuthEndpoints.LoginRateLimitPolicy, _ => RateLimitPartition.GetNoLimiter("chained"));
            limiter.AddPolicy(CatalogEndpoints.RemoteFetchRateLimitPolicy, _ => RateLimitPartition.GetNoLimiter("chained"));
            limiter.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext, string>(http =>
                {
                    var policy = GetRateLimitPolicy(http);
                    if (string.Equals(policy, EnrollmentEndpoints.RateLimitPolicy, StringComparison.Ordinal))
                    {
                        var limit = http.RequestServices.GetRequiredService<IOptions<AgentOptions>>().Value.EnrollRateLimit;
                        var ip = NetworkFormats.NormalizeIp(http.Connection.RemoteIpAddress) ?? "unknown";
                        return RateLimitPartition.GetFixedWindowLimiter(
                            "enroll:" + ip,
                            _ => new FixedWindowRateLimiterOptions
                            {
                                PermitLimit = limit.PermitLimit,
                                Window = TimeSpan.FromSeconds(limit.WindowSeconds),
                                QueueLimit = 0,
                                AutoReplenishment = true,
                            });
                    }

                    if (string.Equals(policy, AuthEndpoints.LoginRateLimitPolicy, StringComparison.Ordinal))
                    {
                        var limit = http.RequestServices.GetRequiredService<IOptions<PanelAuthOptions>>().Value.LoginRateLimit;
                        var ip = NetworkFormats.NormalizeIp(http.Connection.RemoteIpAddress) ?? "unknown";
                        return RateLimitPartition.GetFixedWindowLimiter(
                            "panel-login:" + ip,
                            _ => new FixedWindowRateLimiterOptions
                            {
                                PermitLimit = limit.PermitLimit,
                                Window = TimeSpan.FromSeconds(limit.WindowSeconds),
                                QueueLimit = 0,
                                AutoReplenishment = true,
                            });
                    }

                    // Req: D-35, NF-09 - piano 048: finestra fissa per operatore su POST /api/media/from-url.
                    if (string.Equals(policy, CatalogEndpoints.RemoteFetchRateLimitPolicy, StringComparison.Ordinal))
                    {
                        var limit = http.RequestServices.GetRequiredService<IOptionsMonitor<RemoteFetchOptions>>().CurrentValue.RateLimit;
                        var operatorKey = PanelAuthentication.TryGetOperatorId(http.User, out var operatorId)
                            ? operatorId.ToString("N")
                            : "unknown";
                        return RateLimitPartition.GetFixedWindowLimiter(
                            "remote-media:" + operatorKey,
                            _ => new FixedWindowRateLimiterOptions
                            {
                                PermitLimit = limit.PermitLimit,
                                Window = TimeSpan.FromSeconds(limit.WindowSeconds),
                                QueueLimit = 0,
                                AutoReplenishment = true,
                            });
                    }

                    return RateLimitPartition.GetNoLimiter("other");
                }),
                PartitionedRateLimiter.Create<HttpContext, string>(http =>
                {
                    var policy = GetRateLimitPolicy(http);
                    if (string.Equals(policy, EnrollmentEndpoints.RateLimitPolicy, StringComparison.Ordinal))
                    {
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
                    }

                    if (string.Equals(policy, AuthEndpoints.LoginRateLimitPolicy, StringComparison.Ordinal))
                    {
                        var limit = http.RequestServices.GetRequiredService<IOptions<PanelAuthOptions>>().Value.LoginRateLimit;
                        return RateLimitPartition.GetFixedWindowLimiter(
                            "panel-login-global",
                            _ => new FixedWindowRateLimiterOptions
                            {
                                PermitLimit = limit.GlobalPermitLimit,
                                Window = TimeSpan.FromSeconds(limit.WindowSeconds),
                                QueueLimit = 0,
                                AutoReplenishment = true,
                            });
                    }

                    return RateLimitPartition.GetNoLimiter("other");
                }));
        });

        services.AddSignalR().AddHubOptions<AgentHub>(hub =>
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
        services.AddScoped<IStationConfigBuilder, StationConfigBuilder>();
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

    /// <summary>Rifiuto 429 dell'importazione da indirizzo: voce <c>MediaFetchFailed</c> al massimo una volta per operatore
    /// per finestra del limitatore (piano 050, par. 5.1, Q84 = A), poi il corpo <c>{ error, code }</c>. Il corpo della
    /// richiesta non si legge: nessun indirizzo, host o query nel registro. Un errore del registro non cambia la risposta.</summary>
    // Req: NF-06, PN-14, D-35
    private static async ValueTask OnRemoteFetchRejectedAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var http = context.HttpContext;
        var services = http.RequestServices;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(CatalogEndpoints).FullName!);
        var limit = services.GetRequiredService<IOptionsMonitor<RemoteFetchOptions>>().CurrentValue.RateLimit;
        int? retryAfterSeconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
            : null;

        try
        {
            if (!PanelAuthentication.TryGetOperatorId(http.User, out var operatorId))
            {
                CatalogLog.RemoteFetchRateLimitNoOperator(logger);
            }
            else
            {
                var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
                var audit = services.GetRequiredService<IRemoteFetchRateLimitAudit>();
                if (audit.TryReserve(operatorId, now, TimeSpan.FromSeconds(limit.WindowSeconds)))
                {
                    await services.GetRequiredService<IAuditWriter>().WriteAsync(
                        Actor.Operator(operatorId),
                        AuditActions.MediaFetchFailed,
                        "RemoteMedia",
                        "(rate-limited)",
                        new
                        {
                            code = RemoteFetchErrors.Code(RemoteFetchError.RateLimited),
                            permitLimit = limit.PermitLimit,
                            windowSeconds = limit.WindowSeconds,
                            retryAfterSeconds,
                        },
                        cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    CatalogLog.RemoteFetchRateLimitAuditSuppressed(logger, operatorId);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            CatalogLog.RemoteFetchRateLimitAuditFailed(logger, ex);
        }

        await http.Response.WriteAsJsonAsync(
            new
            {
                error = RemoteFetchErrors.Message(RemoteFetchError.RateLimited),
                code = RemoteFetchErrors.Code(RemoteFetchError.RateLimited),
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static string? GetRateLimitPolicy(HttpContext http)
        => http.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;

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
