using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Domain.Stations;
using Underdome.Server.Hosting;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Time;
using Underdome.Server.Tls;

namespace Underdome.Server.Backup;

/// <summary>
/// Un backup (piano 015, par. 5.3): <c>VACUUM INTO</c> su una connessione dedicata verso un <c>.tmp</c>
/// nella copia locale, verifica (<c>integrity_check</c>, conteggi, SHA-256), rinomina; poi copia verificata
/// sulla destinazione esterna se e' quella giusta (percorso ed etichetta, Q34), <c>media\</c> incrementale,
/// rotazione, esito nel registro e avvisi. <c>certs\</c> non si copia mai (Q17).
/// Le connessioni aperte qui sono senza pool e chiuse sempre, anche in caso di errore.
/// </summary>
// Req: SV-03, NF-04, NF-06, NF-09
public sealed class BackupRunner : IBackupRunner, IDisposable
{
    private const string PhaseVacuum = "vacuum";
    private const string PhaseVerify = "verify";
    private const string PhasePublishLocal = "publish-local";
    private const string PhaseDestinationSpace = "destination-space";
    private const string PhaseDestinationCopy = "destination-copy";
    private const string PhaseDestinationVerify = "destination-verify";
    private const string PhaseDestinationPublish = "destination-publish";
    private const string PhaseMedia = "media";
    private const string MediaFolderName = "media";

    private static readonly string[] SqliteSidecarSuffixes = ["-journal", "-wal", "-shm"];

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly DatabaseLocation _location;
    private readonly DataPaths _paths;
    private readonly IOptions<BackupOptions> _options;
    private readonly IOptions<TlsOptions> _tls;
    private readonly IOptions<PanelAuthOptions>? _panelAuth;
    private readonly ServerTimeZone _zone;
    private readonly TimeProvider _time;
    private readonly IFileSystem _fs;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<BackupRunner> _logger;

    public BackupRunner(
        DatabaseLocation location,
        DataPaths paths,
        IOptions<BackupOptions> options,
        IOptions<TlsOptions> tls,
        ServerTimeZone zone,
        TimeProvider time,
        IFileSystem fileSystem,
        IServiceScopeFactory scopes,
        ILogger<BackupRunner> logger,
        IOptions<PanelAuthOptions>? panelAuth = null)
    {
        _location = location;
        _paths = paths;
        _options = options;
        _tls = tls;
        _panelAuth = panelAuth;
        _zone = zone;
        _time = time;
        _fs = fileSystem;
        _scopes = scopes;
        _logger = logger;
    }

    public async Task<BackupOutcome> RunAsync(BackupTrigger trigger, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await RunCoreAsync(trigger, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DateTimeOffset?> GetLastSucceededAtAsync(CancellationToken cancellationToken)
    {
        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var last = await db.AuditEntries.AsNoTracking()
                .Where(a => a.Action == AuditActions.BackupSucceeded)
                .OrderByDescending(a => a.OccurredAt)
                .Select(a => a.OccurredAt)
                .Take(1)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            return last.Count > 0 ? last[0] : null;
        }
    }

    public void Dispose() => _gate.Dispose();

    private async Task<BackupOutcome> RunCoreAsync(BackupTrigger trigger, CancellationToken cancellationToken)
    {
        var options = _options.Value;
        var started = _time.GetTimestamp();
        var fileName = BackupFileNames.Daily(_zone.ToLocal(_time.GetUtcNow()));
        var localDirectory = _location.BackupDirectory;

        // 1-4. copia locale verificata
        LocalBackup local;
        try
        {
            local = await CreateLocalCopyAsync(localDirectory, fileName, cancellationToken).ConfigureAwait(false);
        }
        catch (BackupPhaseException ex)
        {
            var failed = new BackupOutcome(false, fileName, false, 0, BackupDestinationStatus.NotAttempted, ex.Phase, 0);
            await ReportAsync(trigger, failed, ex.InnerException!, durationMs: 0, cancellationToken).ConfigureAwait(false);
            return failed;
        }

        // 5-7. destinazione esterna e media
        var destination = await CopyToDestinationAsync(options, local, cancellationToken).ConfigureAwait(false);

        // 5.4 rotazione: separata per copia locale e destinazione, solo dove il backup e' riuscito.
        ApplyRetention(localDirectory, options.LocalRetentionDays, includePreMigration: true, options);
        if (destination.Status == BackupDestinationStatus.Copied)
        {
            ApplyRetention(destination.Directory!, options.RetentionDays, includePreMigration: false, options);
        }

        var outcome = new BackupOutcome(
            destination.Failure is null,
            fileName,
            true,
            local.SizeBytes,
            destination.Status,
            destination.Failure?.Phase,
            destination.MediaFilesCopied);
        var durationMs = (long)_time.GetElapsedTime(started).TotalMilliseconds;
        await ReportAsync(trigger, outcome, destination.Failure?.InnerException, durationMs, cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    // ---------------------------------------------------------------- copia locale

    private async Task<LocalBackup> CreateLocalCopyAsync(string directory, string fileName, CancellationToken cancellationToken)
    {
        var phase = PhaseVacuum;
        var finalPath = Path.Combine(directory, fileName);
        var temporaryPath = finalPath + BackupFileNames.TemporarySuffix;
        var hashPath = finalPath + BackupFileNames.HashSuffix;
        try
        {
            _fs.CreateDirectory(directory);
            RemoveStaleTemporaries(directory);

            if (_fs.FileExists(finalPath))
            {
                throw new IOException($"Il backup {fileName} esiste gia'.");
            }

            var (before, after) = await VacuumIntoAsync(temporaryPath, cancellationToken).ConfigureAwait(false);

            phase = PhaseVerify;
            await VerifyAsync(temporaryPath, before, after, cancellationToken).ConfigureAwait(false);
            DeleteSidecars(temporaryPath);
            var hash = await HashAsync(temporaryPath, cancellationToken).ConfigureAwait(false);
            var size = _fs.GetFileLength(temporaryPath);

            phase = PhasePublishLocal;
            await _fs.WriteAllTextAsync(hashPath, hash, cancellationToken).ConfigureAwait(false);
            _fs.MoveFile(temporaryPath, finalPath);
            return new LocalBackup(finalPath, hashPath, fileName, size, hash);
        }
        catch (Exception ex)
        {
            // Nessun .tmp lasciato da un tentativo fallito (anche se annullato).
            TryDelete(temporaryPath);
            DeleteSidecars(temporaryPath);
            if (!_fs.FileExists(finalPath))
            {
                TryDelete(hashPath);
            }

            if (ex is OperationCanceledException)
            {
                throw;
            }

            throw new BackupPhaseException(phase, ex);
        }
    }

    // Req: NF-04 - VACUUM INTO produce una copia consistente anche con scritture concorrenti (WAL):
    // legge un'istantanea e non blocca chi scrive. Percorso passato come parametro, mai concatenato.
    private async Task<(RowCounts Before, RowCounts After)> VacuumIntoAsync(string temporaryPath, CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(WithoutPool(_location.ConnectionString));
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var before = await CountRowsAsync(connection, cancellationToken).ConfigureAwait(false);

            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = "VACUUM INTO @target";
                command.Parameters.AddWithValue("@target", temporaryPath);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            var after = await CountRowsAsync(connection, cancellationToken).ConfigureAwait(false);
            return (before, after);
        }
    }

    // Req: SV-03, NF-04 - copia aperta in sola lettura: integrity_check = ok e conteggi coerenti.
    // VACUUM INTO non si puo' eseguire dentro una transazione (SQLite: "cannot VACUUM from within a
    // transaction"): i conteggi della copia devono stare fra quelli letti subito prima e subito dopo
    // (uguali se nessuno ha scritto nel frattempo). Sessions e SessionEvents non perdono mai righe.
    private static async Task VerifyAsync(string temporaryPath, RowCounts before, RowCounts after, CancellationToken cancellationToken)
    {
        var builder = new SqliteConnectionStringBuilder(DatabaseLocation.BuildConnectionString(temporaryPath))
        {
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        };
        var connection = new SqliteConnection(builder.ToString());
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            var integrity = new List<string>();
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = "PRAGMA integrity_check";
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        integrity.Add(reader.GetString(0));
                    }
                }
            }

            if (integrity is not ["ok"])
            {
                throw new InvalidDataException($"integrity_check della copia: {string.Join("; ", integrity.Take(5))}.");
            }

            var copy = await CountRowsAsync(connection, cancellationToken).ConfigureAwait(false);
            if (!copy.IsBetween(before, after))
            {
                throw new InvalidDataException(
                    $"Conteggi della copia non coerenti: Sessions {copy.Sessions} (atteso {before.Sessions}..{after.Sessions}), " +
                    $"SessionEvents {copy.SessionEvents} (atteso {before.SessionEvents}..{after.SessionEvents}).");
            }
        }
    }

    private static async Task<RowCounts> CountRowsAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            // Una sola istruzione: i due conteggi vengono dalla stessa istantanea.
            command.CommandText = "SELECT (SELECT COUNT(*) FROM \"Sessions\"), (SELECT COUNT(*) FROM \"SessionEvents\")";
            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                return new RowCounts(reader.GetInt64(0), reader.GetInt64(1));
            }
        }
    }

    // ---------------------------------------------------------------- destinazione esterna

    private async Task<DestinationResult> CopyToDestinationAsync(BackupOptions options, LocalBackup local, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Destination))
        {
            return DestinationResult.Unavailable(BackupDestinationStatus.NotConfigured);
        }

        var directory = Path.GetFullPath(Environment.ExpandEnvironmentVariables(options.Destination));

        // Q34: percorso ed etichetta; se non corrispondono nessun file viene scritto fuori dalla copia locale.
        if (!_fs.DirectoryExists(directory))
        {
            return DestinationResult.Unavailable(BackupDestinationStatus.NotFound);
        }

        if (!string.IsNullOrWhiteSpace(options.ExpectedVolumeLabel)
            && !string.Equals(_fs.GetVolumeLabel(directory), options.ExpectedVolumeLabel.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return DestinationResult.Unavailable(BackupDestinationStatus.LabelMismatch);
        }

        if (_fs.GetAvailableFreeSpace(directory) is { } free && free < 2 * local.SizeBytes)
        {
            return DestinationResult.Failed(
                BackupDestinationStatus.InsufficientSpace,
                directory,
                new BackupPhaseException(PhaseDestinationSpace, new IOException(
                    $"Spazio libero insufficiente sulla destinazione: {free} byte, servono {2 * local.SizeBytes}.")));
        }

        var phase = PhaseDestinationCopy;
        var finalPath = Path.Combine(directory, local.FileName);
        var temporaryPath = finalPath + BackupFileNames.TemporarySuffix;
        var hashPath = finalPath + BackupFileNames.HashSuffix;
        try
        {
            RemoveStaleTemporaries(directory);
            if (_fs.FileExists(finalPath))
            {
                throw new IOException($"Il backup {local.FileName} esiste gia' sulla destinazione.");
            }

            await _fs.CopyFileAsync(local.Path, temporaryPath, cancellationToken).ConfigureAwait(false);

            phase = PhaseDestinationVerify;
            var hash = await HashAsync(temporaryPath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(hash, local.Sha256, StringComparison.Ordinal))
            {
                throw new InvalidDataException("SHA-256 della copia sulla destinazione diverso da quello locale.");
            }

            phase = PhaseDestinationPublish;
            _fs.MoveFile(temporaryPath, finalPath);
            _fs.DeleteFile(hashPath);
            await _fs.CopyFileAsync(local.HashPath, hashPath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            TryDelete(temporaryPath);
            if (!_fs.FileExists(finalPath))
            {
                TryDelete(hashPath);
            }

            if (ex is OperationCanceledException)
            {
                throw;
            }

            return DestinationResult.Failed(BackupDestinationStatus.CopyFailed, directory, new BackupPhaseException(phase, ex));
        }

        // 6. media incrementale (il backup del database sulla destinazione e' gia' completo).
        var copied = 0;
        try
        {
            copied = await CopyMediaAsync(options, directory, cancellationToken).ConfigureAwait(false);
        }
        catch (BackupPhaseException ex)
        {
            return new DestinationResult(BackupDestinationStatus.Copied, directory, ex.MediaFilesCopied, ex);
        }

        return new DestinationResult(BackupDestinationStatus.Copied, directory, copied, null);
    }

    // Req: SV-03 - i nomi dei media sono SHA-256: un file gia' presente non si ricopia; nella destinazione
    // non si cancella nulla. Q17: la cartella dei certificati non si copia mai.
    private async Task<int> CopyMediaAsync(BackupOptions options, string destinationDirectory, CancellationToken cancellationToken)
    {
        if (!options.IncludeMedia)
        {
            return 0;
        }

        var mediaDirectory = _paths.Resolve(options.MediaDirectory);
        if (!_fs.DirectoryExists(mediaDirectory))
        {
            return 0;
        }

        var certificates = _paths.Resolve(_tls.Value.CertificateDirectory);
        if (Overlaps(mediaDirectory, certificates))
        {
            throw new BackupPhaseException(PhaseMedia, new InvalidOperationException(
                "Q17: Backup:MediaDirectory coincide con la cartella dei certificati o la contiene: media non copiati."), 0);
        }

        // Q42: anche la cartella keys\ (chiavi Data Protection + pepper PIN DPAPI) non va mai nei backup.
        var keysDirectory = _panelAuth?.Value.KeysDirectory;
        if (!string.IsNullOrWhiteSpace(keysDirectory))
        {
            var keys = _paths.Resolve(keysDirectory);
            if (Overlaps(mediaDirectory, keys))
            {
                throw new BackupPhaseException(PhaseMedia, new InvalidOperationException(
                    "Q42: Backup:MediaDirectory coincide con la cartella delle chiavi o la contiene: media non copiati."), 0);
            }
        }

        var target = Path.Combine(destinationDirectory, MediaFolderName);
        var copied = 0;
        var temporary = string.Empty;
        try
        {
            foreach (var source in _fs.GetFiles(mediaDirectory, recursive: true))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(mediaDirectory, source);
                var destination = Path.Combine(target, relative);
                if (_fs.FileExists(destination))
                {
                    continue;
                }

                _fs.CreateDirectory(Path.GetDirectoryName(destination)!);
                temporary = destination + BackupFileNames.TemporarySuffix;
                _fs.DeleteFile(temporary);
                await _fs.CopyFileAsync(source, temporary, cancellationToken).ConfigureAwait(false);
                _fs.MoveFile(temporary, destination);
                temporary = string.Empty;
                copied++;
            }
        }
        catch (Exception ex)
        {
            if (temporary.Length > 0)
            {
                TryDelete(temporary);
            }

            if (ex is OperationCanceledException)
            {
                throw;
            }

            throw new BackupPhaseException(PhaseMedia, ex, copied);
        }

        return copied;
    }

    private static bool Overlaps(string first, string second)
    {
        static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar;
        var a = Normalize(first);
        var b = Normalize(second);
        return a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- rotazione

    private void ApplyRetention(string directory, int retentionDays, bool includePreMigration, BackupOptions options)
    {
        IReadOnlyList<string> names;
        try
        {
            names = _fs.GetFiles(directory, recursive: false).Select(Path.GetFileName).OfType<string>().ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            BackupLog.RotationFailed(_logger, "*", directory, ex);
            return;
        }

        var now = _time.GetUtcNow();
        foreach (var name in BackupRetention.SelectDailyForDeletion(names, now, retentionDays, retentionDays, _zone.Zone))
        {
            Delete(directory, name, withHash: true);
        }

        if (includePreMigration)
        {
            foreach (var name in BackupRetention.SelectPreMigrationForDeletion(names, now, options.PreMigrationRetentionDays))
            {
                Delete(directory, name, withHash: false);
            }
        }
    }

    private void Delete(string directory, string name, bool withHash)
    {
        try
        {
            _fs.DeleteFile(Path.Combine(directory, name));
            if (withHash)
            {
                _fs.DeleteFile(Path.Combine(directory, name + BackupFileNames.HashSuffix));
            }

            BackupLog.Rotated(_logger, name, directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            BackupLog.RotationFailed(_logger, name, directory, ex);
        }
    }

    // ---------------------------------------------------------------- esito

    // Req: NF-06 - ogni esito nel registro; avvisi BackupFailed e BackupDestinationMissing al piu' uno al giorno.
    private async Task ReportAsync(BackupTrigger trigger, BackupOutcome outcome, Exception? error, long durationMs, CancellationToken cancellationToken)
    {
        if (error is not null)
        {
            BackupLog.BackupFailed(_logger, outcome.FileName, outcome.FailedPhase!, outcome.LocalCopyCreated, error);
        }
        else
        {
            BackupLog.BackupSucceeded(_logger, outcome.FileName, outcome.SizeBytes, durationMs, outcome.Destination, outcome.MediaFilesCopied);
        }

        var destinationMissing = outcome.Destination is BackupDestinationStatus.NotConfigured
            or BackupDestinationStatus.NotFound
            or BackupDestinationStatus.LabelMismatch;
        if (destinationMissing)
        {
            BackupLog.DestinationUnavailable(_logger, outcome.Destination);
        }

        try
        {
            var scope = _scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var services = scope.ServiceProvider;
                var audit = services.GetRequiredService<IAuditWriter>();
                if (error is null)
                {
                    await audit.WriteAsync(Actor.System, AuditActions.BackupSucceeded, "Backup", outcome.FileName, new
                    {
                        outcome.FileName,
                        outcome.SizeBytes,
                        DurationMs = durationMs,
                        Trigger = trigger.ToString(),
                        CopiedToDestination = outcome.Destination == BackupDestinationStatus.Copied,
                        Destination = outcome.Destination.ToString(),
                        outcome.MediaFilesCopied,
                    }, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await audit.WriteAsync(Actor.System, AuditActions.BackupFailed, "Backup", outcome.FileName, new
                    {
                        outcome.FileName,
                        Trigger = trigger.ToString(),
                        Phase = outcome.FailedPhase,
                        Error = $"{error.GetType().Name}: {error.Message}",
                        outcome.LocalCopyCreated,
                        Destination = outcome.Destination.ToString(),
                    }, cancellationToken).ConfigureAwait(false);
                    await RaiseOncePerDayAsync(services, AlertType.BackupFailed, new { outcome.FileName, Phase = outcome.FailedPhase }, cancellationToken)
                        .ConfigureAwait(false);
                }

                if (destinationMissing)
                {
                    await RaiseOncePerDayAsync(services, AlertType.BackupDestinationMissing, new { Reason = outcome.Destination.ToString() }, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Il registro e' nel database stesso: se non si puo' scrivere resta il log.
            BackupLog.ReportFailed(_logger, outcome.FileName, ex);
        }
    }

    private async Task RaiseOncePerDayAsync(IServiceProvider services, AlertType type, object details, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(_zone.ToLocal(_time.GetUtcNow()).DateTime);
        var startOfDay = _zone.ToUtc(today.ToDateTime(TimeOnly.MinValue));
        var db = services.GetRequiredService<UnderdomeDbContext>();
        var already = await db.Alerts.AsNoTracking()
            .AnyAsync(a => a.Type == type && a.CreatedAt >= startOfDay, cancellationToken)
            .ConfigureAwait(false);
        if (!already)
        {
            await services.GetRequiredService<IAlertWriter>().RaiseAsync(type, details: details, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
    }

    // ---------------------------------------------------------------- utilita'

    private async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        var stream = _fs.OpenRead(path);
        await using (stream.ConfigureAwait(false))
        {
            return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        }
    }

    private void RemoveStaleTemporaries(string directory)
    {
        foreach (var file in _fs.GetFiles(directory, recursive: false))
        {
            if (BackupFileNames.IsStaleTemporary(Path.GetFileName(file)))
            {
                TryDelete(file);
            }
        }
    }

    private void DeleteSidecars(string databasePath)
    {
        foreach (var suffix in SqliteSidecarSuffixes)
        {
            TryDelete(databasePath + suffix);
        }
    }

    private void TryDelete(string path)
    {
        try
        {
            _fs.DeleteFile(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            BackupLog.RotationFailed(_logger, Path.GetFileName(path), Path.GetDirectoryName(path) ?? string.Empty, ex);
        }
    }

    private static string WithoutPool(string connectionString)
        => new SqliteConnectionStringBuilder(connectionString) { Pooling = false }.ToString();

    private sealed record LocalBackup(string Path, string HashPath, string FileName, long SizeBytes, string Sha256);

    private sealed record DestinationResult(
        BackupDestinationStatus Status,
        string? Directory,
        int MediaFilesCopied,
        BackupPhaseException? Failure)
    {
        public static DestinationResult Unavailable(BackupDestinationStatus status) => new(status, null, 0, null);

        public static DestinationResult Failed(BackupDestinationStatus status, string directory, BackupPhaseException failure)
            => new(status, directory, 0, failure);
    }

    private readonly record struct RowCounts(long Sessions, long SessionEvents)
    {
        public bool IsBetween(RowCounts low, RowCounts high)
            => Sessions >= low.Sessions && Sessions <= high.Sessions
            && SessionEvents >= low.SessionEvents && SessionEvents <= high.SessionEvents;
    }
}

/// <summary>Errore di una fase del backup: la fase finisce nel registro (<c>BackupFailed</c>).</summary>
#pragma warning disable CA1032 // Eccezione interna al backup: servono solo i costruttori usati.
internal sealed class BackupPhaseException : Exception
#pragma warning restore CA1032
{
    public BackupPhaseException(string phase, Exception inner, int mediaFilesCopied = 0)
        : base($"Backup fallito nella fase {phase}: {inner?.Message}", inner)
    {
        Phase = phase;
        MediaFilesCopied = mediaFilesCopied;
    }

    public string Phase { get; }

    public int MediaFilesCopied { get; }
}
