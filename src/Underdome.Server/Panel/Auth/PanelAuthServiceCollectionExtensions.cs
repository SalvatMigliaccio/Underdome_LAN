using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Underdome.Server.Hosting;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Security;

namespace Underdome.Server.Panel.Auth;

/// <summary>Registrazione dell'autenticazione operatori, Data Protection, cookie, CSRF e API
/// (<c>/api/auth/*</c>, <c>/api/operators</c>; piano 016).</summary>
// Req: PN-14, SC-14, SC-13, NF-09, D-30, D-31
public static class PanelAuthServiceCollectionExtensions
{
    /// <summary>Opzioni e servizi core condivisi con la riga di comando <c>admin</c> (nessun cookie, nessun Data Protection, nessun servizio ospitato).</summary>
    public static IServiceCollection AddUnderdomePanelAuthCore(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddUnderdomeSecrets();
        services.AddOptions<PanelAuthOptions>()
            .Bind(configuration.GetSection(PanelAuthOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<PanelAuthOptions>, PanelAuthOptionsValidator>());

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<PinPepperProvider>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<PanelAuthOptions>>().Value;
            var paths = sp.GetRequiredService<DataPaths>();
            return new PinPepperProvider(
                paths.Resolve(options.KeysDirectory),
                sp.GetRequiredService<ISecretProtector>(),
                sp.GetRequiredService<ILogger<PinPepperProvider>>(),
                new PanelKeysAclPolicy(paths.RestrictAcl, paths.EnforceAcl));
        });
        services.TryAddSingleton<IPinPepperProvider>(sp => sp.GetRequiredService<PinPepperProvider>());
        services.TryAddSingleton<IPinHasher, PinHasher>();
        services.TryAddSingleton<OperatorAuthLock>();
        services.TryAddSingleton<LoginSourceTracker>();
        services.AddScoped<OperatorService>();
        return services;
    }

    /// <summary>Registrazione completa dell'autenticazione del pannello sull'host ASP.NET Core.</summary>
    public static IServiceCollection AddUnderdomePanelAuth(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddUnderdomePanelAuthCore(configuration);

        // Inizializzazione cartella keys\, verifica ACL D-31 e caricamento/creazione pin-pepper.dpapi
        // in StartingAsync dentro HostRunner (dopo ValidateOnStart e DataDirectoryInitializer).
        services.AddHostedService<PanelKeysInitializer>();

        // Data Protection: chiavi salvate in <dati>\keys\ (risolte pigramente tramite IConfigureOptions
        // cosi' PanelAuthOptions non viene risolta prima di HostRunner.RunAsync) e cifrate con DPAPI LocalMachine.
        var dataProtection = services.AddDataProtection()
            .SetApplicationName("Underdome.Server");
        if (OperatingSystem.IsWindows())
        {
            dataProtection.ProtectKeysWithDpapi(protectToLocalMachine: true);
        }

        services.AddSingleton<IConfigureOptions<KeyManagementOptions>, PanelDataProtectionKeysSetup>();

        // Cookie di sessione operatore (Q39, SC-14): __Host- fuori da Development, HttpOnly, Secure, SameSite=Strict.
        services.AddAuthentication()
            .AddCookie(PanelAuthentication.Scheme);
        services.AddSingleton<IPostConfigureOptions<CookieAuthenticationOptions>, PanelCookieOptionsSetup>();

        // Politiche di autorizzazione del pannello (schema esplicito PanelCookie: mai token agente).
        services.AddAuthorizationBuilder()
            .AddPolicy(PanelAuthentication.OperatorPolicy, policy => policy
                .AddAuthenticationSchemes(PanelAuthentication.Scheme)
                .RequireAuthenticatedUser()
                .RequireClaim(PanelAuthentication.OperatorIdClaim))
            .AddPolicy(PanelAuthentication.AdminPolicy, policy => policy
                .AddAuthenticationSchemes(PanelAuthentication.Scheme)
                .RequireAuthenticatedUser()
                .RequireClaim(PanelAuthentication.OperatorIdClaim)
                .RequireClaim(PanelAuthentication.OperatorRoleClaim, nameof(OperatorRole.Admin)));

        // Protezione CSRF (Q40): header X-CSRF-TOKEN + cookie __Host-underdome.csrf (fuori da Development).
        services.AddAntiforgery();
        services.AddSingleton<IPostConfigureOptions<Microsoft.AspNetCore.Antiforgery.AntiforgeryOptions>, PanelAntiforgeryOptionsSetup>();

        return services;
    }

    /// <summary>Mappa gli endpoint <c>/api/auth/*</c> e <c>/api/operators</c> con il filtro CSRF e <c>Cache-Control: no-store</c>.</summary>
    public static IEndpointRouteBuilder MapUnderdomePanelAuth(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var api = endpoints.MapGroup("/api")
            .AddEndpointFilter<PanelCsrfEndpointFilter>();

        api.MapAuthEndpoints();
        api.MapOperatorEndpoints();
        return endpoints;
    }
}

/// <summary>Configura il repository delle chiavi Data Protection su <c>&lt;dati&gt;\keys\</c> al primo utilizzo,
/// evitando risoluzioni anticipate di <see cref="PanelAuthOptions"/> prima di <c>HostRunner.RunAsync</c>.</summary>
internal sealed class PanelDataProtectionKeysSetup : IConfigureOptions<KeyManagementOptions>
{
    private readonly DataPaths _paths;
    private readonly IOptions<PanelAuthOptions> _options;
    private readonly ILoggerFactory _loggerFactory;

    public PanelDataProtectionKeysSetup(DataPaths paths, IOptions<PanelAuthOptions> options, ILoggerFactory loggerFactory)
    {
        _paths = paths;
        _options = options;
        _loggerFactory = loggerFactory;
    }

    public void Configure(KeyManagementOptions options)
    {
        var keysDir = _paths.Resolve(_options.Value.KeysDirectory);
        options.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(keysDir), _loggerFactory);
    }
}

/// <summary>Configura il cookie di autenticazione del pannello usando l'ambiente e il <see cref="TimeProvider"/> da DI.</summary>
internal sealed class PanelCookieOptionsSetup : IPostConfigureOptions<CookieAuthenticationOptions>
{
    private readonly IHostEnvironment _environment;
    private readonly TimeProvider _timeProvider;

    public PanelCookieOptionsSetup(IHostEnvironment environment, TimeProvider timeProvider)
    {
        _environment = environment;
        _timeProvider = timeProvider;
    }

    public void PostConfigure(string? name, CookieAuthenticationOptions options)
    {
        if (!string.Equals(name, PanelAuthentication.Scheme, StringComparison.Ordinal))
        {
            return;
        }

        options.Cookie.Name = _environment.IsDevelopment()
            ? PanelAuthentication.DevelopmentCookieName
            : PanelAuthentication.ProductionCookieName;
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.Path = "/";
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.IsEssential = true;

        // La scadenza scorrevole e' gestita esplicitamente in ValidatePrincipalAsync cosi' legge
        // Panel.InactivityMinutes da Settings in tempo reale e rispetta X-Underdome-Background: 1.
        options.SlidingExpiration = false;
        options.TimeProvider = _timeProvider;

        options.Events = new CookieAuthenticationEvents
        {
            OnValidatePrincipal = PanelAuthentication.ValidatePrincipalAsync,
            OnRedirectToLogin = context =>
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            },
            OnRedirectToAccessDenied = context =>
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            },
        };
    }
}

/// <summary>Configura nome e attributi del cookie antiforgery secondo l'ambiente (Q39, Q40).</summary>
internal sealed class PanelAntiforgeryOptionsSetup : IPostConfigureOptions<Microsoft.AspNetCore.Antiforgery.AntiforgeryOptions>
{
    private readonly IHostEnvironment _environment;

    public PanelAntiforgeryOptionsSetup(IHostEnvironment environment)
    {
        _environment = environment;
    }

    public void PostConfigure(string? name, Microsoft.AspNetCore.Antiforgery.AntiforgeryOptions options)
    {
        options.HeaderName = PanelAuthentication.CsrfHeaderName;
        options.Cookie.Name = _environment.IsDevelopment()
            ? PanelAuthentication.DevelopmentCsrfCookieName
            : PanelAuthentication.ProductionCsrfCookieName;
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.Path = "/";
        options.Cookie.IsEssential = true;
    }
}

/// <summary>Verifica la cartella <c>keys\</c> (ACL D-31) e carica/genera <c>pin-pepper.dpapi</c> in
/// <c>StartingAsync</c>: dopo la validazione delle opzioni e prima che Kestrel accetti richieste (D-30).</summary>
internal sealed class PanelKeysInitializer : IHostedLifecycleService
{
    private readonly PinPepperProvider _pepper;
    private readonly HostExitState _exitState;
    private readonly ILogger<PanelKeysInitializer> _logger;

    public PanelKeysInitializer(PinPepperProvider pepper, HostExitState exitState, ILogger<PanelKeysInitializer> logger)
    {
        _pepper = pepper;
        _exitState = exitState;
        _logger = logger;
    }

    public Task StartingAsync(CancellationToken cancellationToken)
    {
        try
        {
            _pepper.EnsureLoaded();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var reason = ex is PanelKeysException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
            var problem = (ex as PanelKeysException)?.Problem ?? PanelKeysProblem.PepperUnusable;
            if (problem == PanelKeysProblem.AclTooOpen)
            {
                var paths = ex.Data[PinPepperProvider.OpenPathsKey] as IReadOnlyList<string> ?? [_pepper.KeysDirectory];
                PanelAuthLog.KeysAclRejected(_logger, paths);
            }
            else
            {
                PanelAuthLog.PinPepperUnusable(_logger, _pepper.KeysDirectory, reason);
            }

            _exitState.Fail(HostExitCodes.InvalidConfiguration);
            throw new StartupAbortedException($"SC-14: chiavi del pannello non utilizzabili ({problem})");
        }

        return Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
