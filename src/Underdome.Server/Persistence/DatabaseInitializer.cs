using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Underdome.Server.Hosting;
using Underdome.Server.Persistence.Seed;

namespace Underdome.Server.Persistence;

/// <summary>
/// Avvio del database (piano 009, par. 5.5), in <c>StartingAsync</c> dopo <c>DataDirectoryInitializer</c>
/// e prima che Kestrel apra la porta: cartella, copia <c>VACUUM INTO</c> se ci sono migrazioni da
/// applicare a un file esistente (Q19), migrazioni (mai <c>EnsureCreated</c>), WAL, seed su database vuoto (Q20).
/// Ogni errore ferma l'avvio (D-30): log Critical 1020, codice 3 in <see cref="HostExitState"/> e
/// <see cref="StartupAbortedException"/>; il server non parte con un database non aggiornato.
/// Il pool delle connessioni si svuota all'arresto, quando l'avvio fallisce qui e anche quando fallisce
/// dopo (porta occupata, ...): in quel caso <c>StoppedAsync</c> non viene chiamato, ma il contenitore
/// chiama <see cref="Dispose"/> quando <c>HostRunner</c> libera l'host.
/// </summary>
// Req: SV-02, NF-04, NF-09, D-30
internal sealed class DatabaseInitializer : IHostedLifecycleService, IDisposable
{
    private readonly IServiceScopeFactory _scopes;
    private readonly DatabaseLocation _location;
    private readonly TimeProvider _time;
    private readonly HostExitState _exitState;
    private readonly ILogger<DatabaseInitializer> _logger;

    public DatabaseInitializer(
        IServiceScopeFactory scopes,
        DatabaseLocation location,
        TimeProvider time,
        HostExitState exitState,
        ILogger<DatabaseInitializer> logger)
    {
        _scopes = scopes;
        _location = location;
        _time = time;
        _exitState = exitState;
        _logger = logger;
    }

    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        try
        {
            await InitializeAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PersistenceLog.DatabaseInitializationFailed(_logger, _location.DatabaseFile, ex);

            // L'host non partira': StoppedAsync non verra' chiamato, il file va liberato subito.
            ClearPool();

            // Req: D-30 - codice 3 impostato qui, con l'EventId 1020: HostRunner non scrive 1002.
            _exitState.Fail(HostExitCodes.InvalidConfiguration);
            throw new StartupAbortedException($"SV-02: database non inizializzato ({ex.GetType().Name})");
        }
    }

    private async Task InitializeAsync(CancellationToken cancellationToken)
    {
        // 1. cartella del database
        Directory.CreateDirectory(Path.GetDirectoryName(_location.DatabaseFile)!);
        var fileExisted = File.Exists(_location.DatabaseFile);

        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();

            // 2. copia di sicurezza se un file esistente sta per essere migrato
            var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToList();
            if (pending.Count > 0)
            {
                if (fileExisted)
                {
                    await BackupBeforeMigrationAsync(db, cancellationToken).ConfigureAwait(false);
                }

                PersistenceLog.MigrationsApplying(_logger, pending);

                // 3. solo migrazioni, mai EnsureCreated
                await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            }

            // 4. WAL, persistente nel file (synchronous=FULL lo imposta DurabilityConnectionInterceptor)
            var journalMode = await SetWalAsync(db, cancellationToken).ConfigureAwait(false);

            // 5. dati iniziali solo su database senza postazioni
            var seeded = await DatabaseSeeder.ApplyIfEmptyAsync(db, _location.SeedFile, _time, cancellationToken)
                .ConfigureAwait(false);
            if (seeded > 0)
            {
                PersistenceLog.SeedApplied(_logger, seeded);
            }

            PersistenceLog.DatabaseReady(_logger, _location.DatabaseFile, journalMode);
        }
    }

    // Req: SV-02, NF-04 - Q19: copia VACUUM INTO con percorso passato come parametro.
    private async Task BackupBeforeMigrationAsync(UnderdomeDbContext db, CancellationToken cancellationToken)
    {
        var applied = (await db.Database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToList();
        var last = applied.Count > 0 ? applied[^1] : "none";
        var stamp = _time.GetUtcNow().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);

        Directory.CreateDirectory(_location.BackupDirectory);
        var backupFile = Path.Combine(_location.BackupDirectory, $"pre-migration-{last}-{stamp}.db");

        var target = new SqliteParameter("@target", backupFile);
        await db.Database.ExecuteSqlRawAsync("VACUUM INTO @target", [target], cancellationToken).ConfigureAwait(false);
        PersistenceLog.PreMigrationBackupCreated(_logger, backupFile);
    }

    private static async Task<string> SetWalAsync(UnderdomeDbContext db, CancellationToken cancellationToken)
    {
        var mode = await db.Database.SqlQueryRaw<string>("PRAGMA journal_mode=WAL")
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var result = mode.Count > 0 ? mode[0] : string.Empty;
        return string.Equals(result, "wal", StringComparison.OrdinalIgnoreCase)
            ? result
            : throw new InvalidOperationException($"Modalita' WAL non attivata (journal_mode = '{result}').");
    }

    public Task StoppedAsync(CancellationToken cancellationToken)
    {
        ClearPool();
        return Task.CompletedTask;
    }

    /// <summary>Chiamato dal contenitore al Dispose dell'host, anche se l'avvio e' fallito dopo questo
    /// servizio (porta occupata, certificati): nessun file del database resta aperto.</summary>
    public void Dispose() => ClearPool();

    // Chiude le connessioni del pool: SQLite fa il checkpoint del WAL e il file resta libero.
    private void ClearPool()
    {
        using var connection = new SqliteConnection(_location.ConnectionString);
        SqliteConnection.ClearPool(connection);
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
