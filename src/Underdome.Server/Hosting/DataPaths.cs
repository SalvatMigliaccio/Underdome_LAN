using Microsoft.Extensions.Options;

namespace Underdome.Server.Hosting;

/// <summary>
/// Cartella radice dei dati del server e risoluzione dei percorsi relativi delle altre sezioni
/// (database, media, certificati, backup locali) rispetto ad essa (piano 007, par. 5.4).
/// </summary>
// Req: NF-09 - nessun percorso nel codice.
public sealed class DataPaths
{
    private readonly ILogger<DataPaths> _logger;
    private readonly bool _restrictAcl;

    public DataPaths(IOptions<StorageOptions> options, ILogger<DataPaths> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _logger = logger;
        var storage = options.Value;
        Root = Path.GetFullPath(storage.ExpandedDataDirectory);
        _restrictAcl = storage.RestrictAcl;
    }

    public string Root { get; }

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

    /// <summary>Crea la cartella se manca (con ACL ristretta se richiesto); se esiste e l'ACL e'
    /// troppo aperta registra un Warning senza modificarla.</summary>
    // Req: SC-13
    public void EnsureCreated()
    {
        if (!Directory.Exists(Root))
        {
            if (_restrictAcl && OperatingSystem.IsWindows())
            {
                DataDirectoryAcl.CreateRestricted(Root);
            }
            else
            {
                Directory.CreateDirectory(Root);
            }

            var restricted = _restrictAcl && OperatingSystem.IsWindows();
            HostingLog.DataDirectoryCreated(_logger, Root, restricted);
            return;
        }

        if (_restrictAcl && OperatingSystem.IsWindows() && DataDirectoryAcl.GrantsReadToBroadGroups(Root))
        {
            HostingLog.DataDirectoryAclTooOpen(_logger, Root);
        }
    }
}

/// <summary>Chiama <see cref="DataPaths.EnsureCreated"/> all'avvio dell'host: dopo la validazione
/// delle opzioni e prima che Kestrel apra la porta, cosi' gli errori finiscono nei codici di uscita.</summary>
internal sealed class DataDirectoryInitializer : IHostedLifecycleService
{
    private readonly DataPaths _paths;

    public DataDirectoryInitializer(DataPaths paths)
    {
        _paths = paths;
    }

    public Task StartingAsync(CancellationToken cancellationToken)
    {
        _paths.EnsureCreated();
        return Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
