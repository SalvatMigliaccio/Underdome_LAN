using Microsoft.Extensions.Options;

namespace Underdome.Server.Hosting;

/// <summary>
/// Cartella radice dei dati del server e risoluzione dei percorsi relativi delle altre sezioni
/// (database, media, certificati, backup locali) rispetto ad essa (piano 007, par. 5.4).
/// Contiene anche la politica delle ACL (D-31): fuori da Development una cartella dei dati o dei
/// certificati leggibile da gruppi ampi blocca l'avvio; in Development e' solo un Warning.
/// </summary>
// Req: NF-09 - nessun percorso nel codice. Req: SC-13, D-31.
public sealed class DataPaths
{
    private readonly ILogger<DataPaths> _logger;

    public DataPaths(IOptions<StorageOptions> options, IHostEnvironment environment, ILogger<DataPaths> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);
        _logger = logger;
        var storage = options.Value;
        Root = Path.GetFullPath(storage.ExpandedDataDirectory);
        RestrictAcl = storage.RestrictAcl && OperatingSystem.IsWindows();
        EnforceAcl = !environment.IsDevelopment() && OperatingSystem.IsWindows();
    }

    public string Root { get; }

    /// <summary>Vero se le cartelle create dal server ricevono l'ACL ristretta (<c>Storage:RestrictAcl</c>, solo Windows).</summary>
    public bool RestrictAcl { get; }

    /// <summary>Vero fuori da Development (solo Windows): un'ACL leggibile da gruppi ampi blocca l'avvio (D-31).</summary>
    public bool EnforceAcl { get; }

    /// <summary>Un percorso assoluto resta com'e'; uno relativo si risolve rispetto a <see cref="Root"/>.
    /// Le variabili d'ambiente vengono espanse.</summary>
    public string Resolve(string relativeOrAbsolute)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativeOrAbsolute);
        var expanded = Environment.ExpandEnvironmentVariables(relativeOrAbsolute);
        return Path.IsPathFullyQualified(expanded)
            ? Path.GetFullPath(expanded)
            : Path.GetFullPath(Path.Combine(Root, expanded));
    }

    /// <summary>Crea la cartella se manca (con ACL ristretta se richiesto). Se esiste e l'ACL e'
    /// troppo aperta non la modifica: in Development registra un Warning (1011), altrimenti registra
    /// un Critical (1012) e lancia <see cref="DataDirectoryAclException"/> (D-31).</summary>
    // Req: SC-13, D-31
    public void EnsureCreated()
    {
        if (!Directory.Exists(Root))
        {
            if (RestrictAcl && OperatingSystem.IsWindows())
            {
                DataDirectoryAcl.CreateRestricted(Root);
            }
            else
            {
                Directory.CreateDirectory(Root);
            }

            HostingLog.DataDirectoryCreated(_logger, Root, RestrictAcl);
            return;
        }

        if (OperatingSystem.IsWindows() && DataDirectoryAcl.GrantsReadToBroadGroups(Root))
        {
            if (EnforceAcl)
            {
                HostingLog.DataDirectoryAclRejected(_logger, Root);
                throw new DataDirectoryAclException($"SC-13: la cartella dei dati {Root} e' leggibile da gruppi ampi (D-31)");
            }

            HostingLog.DataDirectoryAclTooOpen(_logger, Root);
        }
    }
}

/// <summary>La cartella dei dati esiste con un'ACL leggibile da gruppi ampi fuori da Development (D-31).</summary>
public sealed class DataDirectoryAclException : Exception
{
    public DataDirectoryAclException()
    {
    }

    public DataDirectoryAclException(string message)
        : base(message)
    {
    }

    public DataDirectoryAclException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Chiama <see cref="DataPaths.EnsureCreated"/> all'avvio dell'host: dopo la validazione
/// delle opzioni e prima che Kestrel apra la porta, cosi' gli errori finiscono nei codici di uscita.</summary>
internal sealed class DataDirectoryInitializer : IHostedLifecycleService
{
    private readonly DataPaths _paths;
    private readonly HostExitState _exitState;

    public DataDirectoryInitializer(DataPaths paths, HostExitState exitState)
    {
        _paths = paths;
        _exitState = exitState;
    }

    public Task StartingAsync(CancellationToken cancellationToken)
    {
        try
        {
            _paths.EnsureCreated();
        }
        catch (DataDirectoryAclException ex)
        {
            // Req: D-30 - codice 3 con l'EventId 1012 gia' registrato da DataPaths, non 1002.
            _exitState.Fail(HostExitCodes.InvalidConfiguration);
            throw new StartupAbortedException(ex.Message);
        }

        return Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
