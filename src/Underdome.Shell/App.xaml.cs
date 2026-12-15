using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;
using Microsoft.Extensions.Options;
using Underdome.Shell.Configuration;
using Underdome.Shell.Hosting;

namespace Underdome.Shell;

/// <summary>
/// Avvio della shell (piano 042, par. 5.1): istanza singola per sessione (mutex <c>Local\Underdome.Shell</c>, la seconda esce
/// con codice 0), configurazione da <c>appsettings.json</c> accanto all'eseguibile, log nel registro eventi (sorgente
/// <c>Underdome.Shell</c>). Gira come utente standard, senza manifest di elevazione (SC-01).
/// </summary>
// Req: AG-06, AG-08, SC-01, NF-09
public sealed partial class App : Application, IDisposable
{
    /// <summary>Mutex per sessione (<c>Local\</c>): una shell per utente collegato.</summary>
    private const string InstanceMutexName = @"Local\Underdome.Shell";

    /// <summary>Configurazione non valida: la shell non parte.</summary>
    private const int InvalidConfigurationExitCode = 3;

    private Mutex? _instanceMutex;
    private IHost? _host;
    private ILogger? _logger;

    protected override void OnStartup(StartupEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnStartup(e);

        _host = BuildHost(e.Args);
        _logger = _host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Underdome.Shell");
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        _instanceMutex = new Mutex(initiallyOwned: true, InstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            ShellLog.SecondInstance(_logger);
            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown(0);
            return;
        }

        ShellOptions options;
        try
        {
            options = _host.Services.GetRequiredService<IOptions<ShellOptions>>().Value;
        }
        catch (OptionsValidationException ex)
        {
            ShellLog.InvalidConfiguration(_logger, ex.Failures);
            Shutdown(InvalidConfigurationExitCode);
            return;
        }

        var environment = _host.Services.GetRequiredService<IHostEnvironment>();
        var window = new MainWindow(options, environment.IsDevelopment(), _host.Services.GetRequiredService<ILoggerFactory>());
        MainWindow = window;
        window.Show();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Fine della sessione di Windows: l'unica chiusura normale della shell (AG-08).
        if (MainWindow is MainWindow window)
        {
            window.AllowClose = true;
        }

        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Dispose();
        base.OnExit(e);
    }

    /// <summary>Rilascia il mutex di istanza e l'host.</summary>
    public void Dispose()
    {
        if (_instanceMutex is { } mutex)
        {
            _instanceMutex = null;
            mutex.ReleaseMutex();
            mutex.Dispose();
        }

        _host?.Dispose();
        _host = null;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (_logger is { } logger)
        {
            ShellLog.ShellCrashed(logger, e.Exception);
        }

        e.Handled = true;
        if (MainWindow is MainWindow window)
        {
            window.AllowClose = true;
        }

        // L'agente riavvia la shell (piano 040, AG-08).
        Shutdown(1);
    }

    private static IHost BuildHost(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory,
        });

        builder.Logging.ClearProviders();
        builder.Logging.AddConfiguration(builder.Configuration.GetSection("Logging"));
        // Sorgente registrata dall'installazione (piano 046): se manca, i log si perdono senza errori.
        builder.Logging.AddEventLog(new EventLogSettings
        {
            SourceName = builder.Configuration["Logging:EventLog:SourceName"] ?? "Underdome.Shell",
            LogName = builder.Configuration["Logging:EventLog:LogName"] ?? "Application",
        });
        if (builder.Environment.IsDevelopment())
        {
            builder.Logging.AddDebug();
        }

        builder.Services.AddSingleton<IValidateOptions<ShellOptions>, ShellOptionsValidator>();
        builder.Services.AddOptions<ShellOptions>().Bind(builder.Configuration.GetSection(ShellOptions.SectionName));
        return builder.Build();
    }
}
