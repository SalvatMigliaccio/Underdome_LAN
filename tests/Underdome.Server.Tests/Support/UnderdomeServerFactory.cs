using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace Underdome.Server.Tests.Support;

/// <summary>
/// Fabbrica di test del server (piano 007, par. 5.8): ambiente scelto (predefinito Development),
/// cartella dei dati temporanea per istanza in %TEMP% (cancellata in DisposeAsync), ACL ristretta fuori da
/// Development (D-31: <c>Storage:RestrictAcl=false</c> e' ammesso solo li'), log solo in memoria (niente Event
/// Log sul PC di sviluppo), SAN e vincoli TLS di prova (piani 008, D-32) e impostazioni aggiuntive.
/// I piani successivi la estendono.
/// </summary>
public sealed class UnderdomeServerFactory : WebApplicationFactory<Program>
{
    private readonly string _environment;
    private readonly Dictionary<string, string?> _settings = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Action<IServiceCollection>> _services = [];

    /// <param name="environment">Ambiente dell'host; predefinito <c>Development</c>.</param>
    public UnderdomeServerFactory(string? environment = null)
    {
        _environment = environment ?? Environments.Development;
        DataDirectory = Path.Combine(Path.GetTempPath(), "underdome-tests", "server-" + Guid.NewGuid().ToString("N"));
    }

    /// <summary>Cartella dei dati dell'istanza; non esiste finche' l'host non parte.</summary>
    public string DataDirectory { get; }

    /// <summary>Tutti i log dell'host, a ogni livello abilitato dalla configurazione.</summary>
    public FakeLogCollector Logs { get; } = new();

    /// <summary>Aggiunge o sovrascrive impostazioni; un valore vuoto cancella di fatto una chiave dei file.</summary>
    public UnderdomeServerFactory WithSettings(IDictionary<string, string?> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        foreach (var (key, value) in settings)
        {
            _settings[key] = value;
        }

        return this;
    }

    /// <summary>Sostituisce servizi dell'host (per esempio <see cref="TimeProvider"/>, piano 010).</summary>
    public UnderdomeServerFactory WithServices(Action<IServiceCollection> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _services.Add(configure);
        return this;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environment);
        builder.ConfigureTestServices(services =>
        {
            foreach (var configure in _services)
            {
                configure(services);
            }
        });
        builder.ConfigureAppConfiguration((_, config) =>
        {
            var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Storage:DataDirectory"] = DataDirectory,
                ["Storage:RestrictAcl"] = _environment == Environments.Development ? "false" : "true",

                // Piano 008: in SelfSigned (ogni ambiente tranne Development) i SAN sono obbligatori;
                // i certificati si generano nella cartella temporanea dell'istanza (certs\).
                ["Tls:SubjectAlternativeNames:0"] = "127.0.0.1",
                ["Tls:SubjectAlternativeNames:1"] = "localhost",

                // D-32: fuori da Development la CA ha i vincoli di nome; quelli di prova coprono i SAN di prova.
                ["Tls:PermittedSubnets:0"] = "127.0.0.0/8",
                ["Tls:PermittedDnsNames:0"] = "localhost",
            };
            foreach (var (key, value) in _settings)
            {
                settings[key] = value;
            }

            config.AddInMemoryCollection(settings);
        });
        builder.ConfigureLogging(logging =>
        {
            logging.ClearProviders();
            logging.AddProvider(new FakeLoggerProvider(Logs));
        });
    }

    /// <summary>
    /// <c>HostRunner</c> traduce gli errori di avvio in codici di uscita senza rilanciarli, quindi
    /// WebApplicationFactory non li vedrebbe: qui un log Critical di avvio diventa un'eccezione.
    /// </summary>
    /// <remarks>Se <c>HostRunner</c> ha gia' fatto il Dispose dell'host quando la fabbrica lo avvia,
    /// WebApplicationFactory lancia <see cref="ObjectDisposedException"/>: anche quella, con un log
    /// Critical presente, diventa <see cref="HostStartupFailedException"/>.</remarks>
    protected override IHost CreateHost(IHostBuilder builder)
    {
        IHost host;
        try
        {
            host = base.CreateHost(builder);
        }
        catch (ObjectDisposedException) when (StartupCriticalLogs().Count > 0)
        {
            throw new HostStartupFailedException(StartupCriticalLogs());
        }

        var critical = StartupCriticalLogs();
        if (critical.Count > 0)
        {
            throw new HostStartupFailedException(critical);
        }

        return host;
    }

    // D-30: chi interrompe l'avvio (database, certificati, ACL) scrive il proprio Critical e HostRunner aggiunge
    // l'Error 1004 con il codice; per la configurazione non valida resta il Critical 1002 di HostRunner.
    private List<FakeLogRecord> StartupCriticalLogs()
    {
        var records = Logs.GetSnapshot();
        var aborted = records.Any(r => r.Category == HostRunnerCategory && r.Level >= LogLevel.Error);
        return aborted
            ? records.Where(r => r.Level == LogLevel.Critical
                    || (r.Category == HostRunnerCategory && r.Level >= LogLevel.Error))
                .ToList()
            : [];
    }

    private const string HostRunnerCategory = "Underdome.Server.Hosting.HostRunner";

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (Directory.Exists(DataDirectory))
        {
            Directory.Delete(DataDirectory, recursive: true);
        }
    }
}

/// <summary>L'host del server non e' partito: contiene i log Critical di <c>HostRunner</c>.</summary>
public sealed class HostStartupFailedException : Exception
{
    public HostStartupFailedException(IReadOnlyList<FakeLogRecord> records)
        : base("Avvio dell'host fallito: " + string.Join(" | ", records.Select(r => $"[{r.Id.Id} {r.Id.Name}] {r.Message}")))
    {
        Records = records;
    }

    public IReadOnlyList<FakeLogRecord> Records { get; }
}
