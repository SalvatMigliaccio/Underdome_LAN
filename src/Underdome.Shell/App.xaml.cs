using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Shell.Configuration;
using Underdome.Shell.Hosting;

namespace Underdome.Shell;

/// <summary>
/// Avvio della shell (piano 042, par. 5.1): istanza singola per sessione (mutex <c>Local\Underdome.Shell</c>, la seconda esce
/// con codice 0, anche se il mutex non e' apribile per la DACL ristretta, piano 077), configurazione da <c>appsettings.json</c> accanto all'eseguibile (in Release l'unica fonte, piano 051),
/// log nel registro eventi (sorgente <c>Underdome.Shell</c>). Gira come utente standard, senza manifest di elevazione (SC-01).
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

        _host = ShellHostFactory.Create(e.Args, ShellBuild.IsDevelopmentBuild);
        _logger = _host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Underdome.Shell");
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        // Piano 077, par. 5.3: mutex gia' creato o non apribile (DACL predefinita ristretta) = istanza gia' presente.
        _instanceMutex = InstanceMutex.TryAcquire(CreateInstanceMutex);
        if (_instanceMutex is null)
        {
            ShellLog.SecondInstance(_logger);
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

    private static (Mutex Mutex, bool CreatedNew) CreateInstanceMutex()
    {
        var mutex = new Mutex(initiallyOwned: true, InstanceMutexName, out var createdNew);
        return (mutex, createdNew);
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
}

/// <summary>
/// Mutex d'istanza della shell (piano 042, par. 5.1; piano 077, par. 5.3). Con la DACL predefinita ristretta del token (I-1) il
/// mutex creato da una shell concede al cliente solo <c>SYNCHRONIZE</c>: una seconda copia riceve
/// <see cref="UnauthorizedAccessException"/> invece di <c>createdNew = false</c>, e la si tratta come "istanza gia' presente".
/// </summary>
// Req: AG-06
internal static class InstanceMutex
{
    /// <summary>
    /// Mutex posseduto se questa e' la prima istanza; <see langword="null"/> se un'altra istanza esiste gia' (mutex gia' creato o
    /// non apribile per la sua DACL). <paramref name="create"/> restituisce il mutex e se e' stato creato ora.
    /// </summary>
    public static Mutex? TryAcquire(Func<(Mutex Mutex, bool CreatedNew)> create)
    {
        ArgumentNullException.ThrowIfNull(create);
        (Mutex Mutex, bool CreatedNew) result;
        try
        {
            result = create();
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        if (!result.CreatedNew)
        {
            result.Mutex.Dispose();
            return null;
        }

        return result.Mutex;
    }
}
