using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Underdome.Server.Panel.Hubs;

namespace Underdome.Server.Panel.Hosting;

/// <summary>Registrazione e middleware per il serving della SPA <c>web/panel/dist</c> e degli header di sicurezza
/// (piano 020, par. 5.2, Q51; SC-13, SC-14, NF-09).</summary>
// Req: SC-13, SC-14, NF-09
public static class PanelStaticFilesExtensions
{
    public const string ImmutableAssetsCacheControl = "public, max-age=31536000, immutable";
    public const string NoCacheControl = "no-cache";
    internal static readonly object StaticFileMissedKey = new();

    private static readonly PathString[] ReservedPrefixes =
    [
        new("/api"),
        new("/hubs"),
        new("/agent"),
        new("/health"),
    ];

    public static IServiceCollection AddUnderdomePanelHosting(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<PanelHostingOptions>()
            .Bind(configuration.GetSection(PanelHostingOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PanelHostingOptions>, PanelHostingOptionsValidator>();
        services.AddSingleton<PanelStaticFilesRuntime>();
        services.AddHostedService<PanelStaticFilesStartupService>();

        return services;
    }

    /// <summary>Applica gli header di sicurezza HTTP e la CSP a tutte le risposte.</summary>
    public static IApplicationBuilder UseUnderdomePanelSecurityHeaders(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<PanelSecurityHeadersMiddleware>();
    }

    /// <summary>Serve i file statici da <c>Panel:StaticRoot</c> (solo fuori dai prefissi riservati
    /// <c>/api</c>, <c>/hubs</c>, <c>/agent</c>, <c>/health</c>).</summary>
    public static IApplicationBuilder UseUnderdomePanelStaticFiles(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // Non risolviamo IOptions<PanelHostingOptions>.Value qui (prima di HostRunner.RunAsync):
        // in questo modo eventuali errori di configurazione vengono intercettati da ValidateOnStart (EventId 1002, codice 3).
        return app.Use(async (context, next) =>
        {
            if (!IsReservedPath(context.Request.Path))
            {
                var runtime = context.RequestServices.GetRequiredService<PanelStaticFilesRuntime>();
                var middleware = runtime.TryGetStaticFileMiddleware();
                if (middleware is not null)
                {
                    await middleware.Invoke(context).ConfigureAwait(false);
                    if (!context.Items.Remove(StaticFileMissedKey))
                    {
                        return;
                    }
                }
            }

            await next(context).ConfigureAwait(false);
        });
    }

    /// <summary>Fallback <c>index.html</c> solo per rotte client <c>GET</c>/<c>HEAD</c> (mai su <c>/api/*</c>,
    /// <c>/hubs/*</c>, <c>/agent/*</c>, <c>/health</c> o path con estensione file).</summary>
    public static IEndpointRouteBuilder MapUnderdomePanelSpaFallback(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapFallback(async context =>
        {
            if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var path = context.Request.Path;
            if (IsReservedPath(path) || HasFileExtension(path))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var runtime = context.RequestServices.GetRequiredService<PanelStaticFilesRuntime>();
            if (!runtime.TryGetIndexHtml(out var indexPath))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            context.Response.Headers.CacheControl = NoCacheControl;
            var result = Results.File(indexPath, contentType: "text/html; charset=utf-8");
            await result.ExecuteAsync(context).ConfigureAwait(false);
        });

        return endpoints;
    }

    internal static bool IsReservedPath(PathString path)
    {
        foreach (var prefix in ReservedPrefixes)
        {
            if (path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool HasFileExtension(PathString path)
    {
        var value = path.Value;
        if (string.IsNullOrEmpty(value) || value == "/")
        {
            return false;
        }

        var lastSlash = value.LastIndexOf('/');
        var lastSegment = lastSlash >= 0 ? value[(lastSlash + 1)..] : value;
        return lastSegment.Contains('.', StringComparison.Ordinal);
    }
}

/// <summary>Stato runtime della cartella statica del pannello, inizializzato dopo <c>ValidateOnStart</c>
/// e rilasciato allo spegnimento dell'host.</summary>
internal sealed class PanelStaticFilesRuntime : IDisposable
{
    private readonly IOptions<PanelHostingOptions> _options;
    private readonly IWebHostEnvironment _env;
    private readonly ILoggerFactory _loggerFactory;
    private readonly Lock _gate = new();
    private bool _initialized;
    private string? _resolvedRoot;
    private PhysicalFileProvider? _fileProvider;
    private StaticFileMiddleware? _middleware;

    public PanelStaticFilesRuntime(
        IOptions<PanelHostingOptions> options,
        IWebHostEnvironment env,
        ILoggerFactory loggerFactory)
    {
        _options = options;
        _env = env;
        _loggerFactory = loggerFactory;
    }

    public void InitializeAndLog(ILogger logger)
    {
        EnsureInitialized();
        var options = _options.Value;
        if (!options.ServeStaticPanel)
        {
            return;
        }

        if (_middleware is null)
        {
            PanelLog.StaticRootMissing(logger, _resolvedRoot ?? options.StaticRoot);
        }
        else
        {
            PanelLog.StaticRootReady(logger, _resolvedRoot!);
        }
    }

    public StaticFileMiddleware? TryGetStaticFileMiddleware()
    {
        EnsureInitialized();
        return _middleware;
    }

    public bool TryGetIndexHtml(out string indexPath)
    {
        EnsureInitialized();
        if (_resolvedRoot is not null && _middleware is not null)
        {
            var candidate = Path.Combine(_resolvedRoot, "index.html");
            if (File.Exists(candidate))
            {
                indexPath = candidate;
                return true;
            }
        }

        indexPath = string.Empty;
        return false;
    }

    private void EnsureInitialized()
    {
        if (_initialized)
        {
            return;
        }

        lock (_gate)
        {
            if (_initialized)
            {
                return;
            }

            var options = _options.Value;
            if (options.ServeStaticPanel)
            {
                var root = options.ResolveStaticRoot();
                _resolvedRoot = root;
                if (Directory.Exists(root))
                {
                    _fileProvider = new PhysicalFileProvider(root);
                    var staticOptions = Options.Create(new StaticFileOptions
                    {
                        FileProvider = _fileProvider,
                        OnPrepareResponse = static ctx =>
                        {
                            var requestPath = ctx.Context.Request.Path;
                            if (requestPath.StartsWithSegments("/assets", StringComparison.OrdinalIgnoreCase))
                            {
                                ctx.Context.Response.Headers.CacheControl = PanelStaticFilesExtensions.ImmutableAssetsCacheControl;
                            }
                            else if (string.Equals(ctx.File.Name, "index.html", StringComparison.OrdinalIgnoreCase))
                            {
                                ctx.Context.Response.Headers.CacheControl = PanelStaticFilesExtensions.NoCacheControl;
                            }
                            else
                            {
                                ctx.Context.Response.Headers.CacheControl = PanelStaticFilesExtensions.NoCacheControl;
                            }
                        },
                    });

                    // Il delegato next del middleware interno segna solo il miss su HttpContext.Items senza alterare StatusCode.
                    _middleware = new StaticFileMiddleware(
                        static context =>
                        {
                            context.Items[PanelStaticFilesExtensions.StaticFileMissedKey] = true;
                            return Task.CompletedTask;
                        },
                        _env,
                        staticOptions,
                        _loggerFactory);
                }
            }

            _initialized = true;
        }
    }

    public void Dispose()
    {
        _fileProvider?.Dispose();
    }
}

/// <summary>Servizio di avvio che registra nell'log lo stato di <c>Panel:StaticRoot</c> senza bloccare l'avvio se la cartella manca.</summary>
internal sealed class PanelStaticFilesStartupService : IHostedService
{
    private readonly PanelStaticFilesRuntime _runtime;
    private readonly ILogger<PanelStaticFilesStartupService> _logger;

    public PanelStaticFilesStartupService(
        PanelStaticFilesRuntime runtime,
        ILogger<PanelStaticFilesStartupService> logger)
    {
        _runtime = runtime;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _runtime.InitializeAndLog(_logger);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
