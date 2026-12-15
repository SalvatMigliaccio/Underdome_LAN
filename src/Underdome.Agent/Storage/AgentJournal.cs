using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Storage;

/// <summary>
/// Journal SQLite senza EF Core (piano 036, par. 5.3): <c>journal_mode=WAL</c>, <c>synchronous=FULL</c>,
/// <c>foreign_keys=ON</c>. Un'operazione alla volta (semaforo) e una transazione per operazione.
/// </summary>
// Req: TR-04, NF-04, AG-02, AG-03
internal sealed class AgentJournal : IAgentJournal, IAsyncDisposable, IDisposable
{
    private readonly string _connectionString;
    private readonly int _commandRetention;
    private readonly TimeProvider _time;
    private readonly IJournalFaultInjector _faults;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AgentJournal(string databasePath, int executedCommandsRetention, TimeProvider time, IJournalFaultInjector? faults = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentOutOfRangeException.ThrowIfLessThan(executedCommandsRetention, 1);
        DatabasePath = databasePath;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
        }.ToString();
        _commandRetention = executedCommandsRetention;
        _time = time;
        _faults = faults ?? NoJournalFaults.Instance;
    }

    public event EventHandler? EventAppended;

    public string DatabasePath { get; }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                await ExecuteAsync(connection, null, "PRAGMA journal_mode=WAL;", cancellationToken).ConfigureAwait(false);
                await ExecuteAsync(connection, null, "CREATE TABLE IF NOT EXISTS Meta (Key TEXT NOT NULL PRIMARY KEY, Value TEXT NULL);", cancellationToken)
                    .ConfigureAwait(false);

                var versionText = await GetMetaCoreAsync(connection, null, JournalMetaKeys.SchemaVersion, cancellationToken).ConfigureAwait(false);
                var version = versionText is null ? 0 : int.Parse(versionText, CultureInfo.InvariantCulture);
                if (version > JournalSchema.CurrentVersion)
                {
                    throw new InvalidDataException(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Schema del journal {version} piu' recente di quello dell'agente ({JournalSchema.CurrentVersion})."));
                }

                for (var next = version + 1; next <= JournalSchema.CurrentVersion; next++)
                {
                    var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                    await using (transaction.ConfigureAwait(false))
                    {
                        await ExecuteAsync(connection, transaction, JournalSchema.Migrations[next - 1], cancellationToken).ConfigureAwait(false);
                        await SetMetaCoreAsync(connection, transaction, JournalMetaKeys.SchemaVersion, next.ToString(CultureInfo.InvariantCulture), cancellationToken)
                            .ConfigureAwait(false);
                        if (next == 1)
                        {
                            await SetMetaCoreAsync(connection, transaction, JournalMetaKeys.NextSequence, "1", cancellationToken).ConfigureAwait(false);
                            await SetMetaCoreAsync(connection, transaction, JournalMetaKeys.LastAckedSequence, "0", cancellationToken).ConfigureAwait(false);
                            await WriteStateAsync(connection, transaction, LocalStationState.Initial(_time.GetUtcNow()), cancellationToken).ConfigureAwait(false);
                        }

                        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AgentEvent> AppendEventAsync(AgentEventType type, AgentEventPayload? payload, DateTimeOffset occurredAt, CancellationToken cancellationToken)
    {
        AgentEvent appended;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    var sequence = await GetLongMetaAsync(connection, transaction, JournalMetaKeys.NextSequence, 1, cancellationToken).ConfigureAwait(false);
                    appended = new AgentEvent(Guid.NewGuid(), sequence, type, occurredAt, payload);
                    var payloadJson = payload is null ? null : JsonSerializer.Serialize(payload, AgentJson.Options);

                    await ExecuteAsync(
                        connection,
                        transaction,
                        "INSERT INTO Outbox (Sequence, EventId, Type, OccurredAt, PayloadJson, CreatedAt) VALUES ($seq, $id, $type, $at, $payload, $created);",
                        cancellationToken,
                        ("$seq", sequence),
                        ("$id", appended.EventId.ToString("D")),
                        ("$type", (int)type),
                        ("$at", Format(occurredAt)),
                        ("$payload", payloadJson),
                        ("$created", Format(_time.GetUtcNow()))).ConfigureAwait(false);

                    if (SessionIdOf(payload) is { } sessionId)
                    {
                        await ExecuteAsync(
                            connection,
                            transaction,
                            "INSERT INTO LocalSessionEvents (EventId, SessionId, Type, OccurredAt) VALUES ($id, $session, $type, $at);",
                            cancellationToken,
                            ("$id", appended.EventId.ToString("D")),
                            ("$session", sessionId.ToString("D")),
                            ("$type", (int)type),
                            ("$at", Format(occurredAt))).ConfigureAwait(false);
                    }

                    await SetMetaCoreAsync(connection, transaction, JournalMetaKeys.NextSequence, (sequence + 1).ToString(CultureInfo.InvariantCulture), cancellationToken)
                        .ConfigureAwait(false);
                    _faults.BeforeCommit(nameof(AppendEventAsync));
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        EventAppended?.Invoke(this, EventArgs.Empty);
        return appended;
    }

    public async Task<IReadOnlyList<AgentEvent>> GetPendingEventsAsync(long afterSequence, int max, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var command = connection.CreateCommand();
                await using (command.ConfigureAwait(false))
                {
                    command.CommandText = "SELECT Sequence, EventId, Type, OccurredAt, PayloadJson FROM Outbox WHERE Sequence > $after ORDER BY Sequence LIMIT $max;";
                    command.Parameters.AddWithValue("$after", afterSequence);
                    command.Parameters.AddWithValue("$max", max);
                    var events = new List<AgentEvent>();
                    var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    await using (reader.ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        {
                            var payload = reader.IsDBNull(4)
                                ? null
                                : JsonSerializer.Deserialize<AgentEventPayload>(reader.GetString(4), AgentJson.Options);
                            events.Add(new AgentEvent(
                                Guid.Parse(reader.GetString(1)),
                                reader.GetInt64(0),
                                (AgentEventType)reader.GetInt32(2),
                                Parse(reader.GetString(3)),
                                payload));
                        }
                    }

                    return events;
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task AcknowledgeAsync(long lastSequence, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    var lastAcked = await GetLongMetaAsync(connection, transaction, JournalMetaKeys.LastAckedSequence, 0, cancellationToken).ConfigureAwait(false);
                    if (lastSequence <= lastAcked)
                    {
                        return;
                    }

                    await ExecuteAsync(connection, transaction, "DELETE FROM Outbox WHERE Sequence <= $last;", cancellationToken, ("$last", lastSequence))
                        .ConfigureAwait(false);
                    await SetMetaCoreAsync(connection, transaction, JournalMetaKeys.LastAckedSequence, lastSequence.ToString(CultureInfo.InvariantCulture), cancellationToken)
                        .ConfigureAwait(false);

                    // Il server non deve mai vedere una sequenza gia' usata: se ha confermato oltre la nostra numerazione
                    // (journal ripristinato), i prossimi eventi partono dopo la sua.
                    var next = await GetLongMetaAsync(connection, transaction, JournalMetaKeys.NextSequence, 1, cancellationToken).ConfigureAwait(false);
                    if (next <= lastSequence)
                    {
                        await SetMetaCoreAsync(connection, transaction, JournalMetaKeys.NextSequence, (lastSequence + 1).ToString(CultureInfo.InvariantCulture), cancellationToken)
                            .ConfigureAwait(false);
                    }

                    _faults.BeforeCommit(nameof(AcknowledgeAsync));
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<JournalSequences> GetSequencesAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var next = await GetLongMetaAsync(connection, null, JournalMetaKeys.NextSequence, 1, cancellationToken).ConfigureAwait(false);
                var acked = await GetLongMetaAsync(connection, null, JournalMetaKeys.LastAckedSequence, 0, cancellationToken).ConfigureAwait(false);
                var pending = await ScalarLongAsync(connection, "SELECT COUNT(*) FROM Outbox;", cancellationToken).ConfigureAwait(false);
                return new JournalSequences(next, acked, (int)pending);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CommandOutcomeRecord?> TryGetCommandOutcomeAsync(Guid commandId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var command = connection.CreateCommand();
                await using (command.ConfigureAwait(false))
                {
                    command.CommandText = "SELECT Type, Outcome, ErrorCode, ExecutedAt FROM ExecutedCommands WHERE CommandId = $id;";
                    command.Parameters.AddWithValue("$id", commandId.ToString("D"));
                    var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    await using (reader.ConfigureAwait(false))
                    {
                        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        {
                            return null;
                        }

                        return new CommandOutcomeRecord(
                            commandId,
                            (CommandType)reader.GetInt32(0),
                            (CommandOutcome)reader.GetInt32(1),
                            reader.IsDBNull(2) ? null : reader.GetString(2),
                            Parse(reader.GetString(3)));
                    }
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RecordCommandOutcomeAsync(CommandOutcomeRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    await WriteCommandOutcomeAsync(connection, transaction, record, cancellationToken).ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Guid?> GetLastExecutedCommandIdAsync(CancellationToken cancellationToken)
    {
        var value = await GetMetaAsync(JournalMetaKeys.LastExecutedCommandId, cancellationToken).ConfigureAwait(false);
        return Guid.TryParse(value, out var id) ? id : null;
    }

    public async Task<LocalStationState> GetStateAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var command = connection.CreateCommand();
                await using (command.ConfigureAwait(false))
                {
                    command.CommandText =
                        "SELECT State, OpenSessionId, SessionOpenedAt, TimeStartedAt, IsPaused, CleanupPending, MaintenanceRequested, AccessRequestStatus, UpdatedAt FROM LocalState WHERE Id = 1;";
                    var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    await using (reader.ConfigureAwait(false))
                    {
                        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        {
                            return LocalStationState.Initial(_time.GetUtcNow());
                        }

                        return new LocalStationState(
                            (StationState)reader.GetInt32(0),
                            reader.IsDBNull(1) ? null : Guid.Parse(reader.GetString(1)),
                            reader.IsDBNull(2) ? null : Parse(reader.GetString(2)),
                            reader.IsDBNull(3) ? null : Parse(reader.GetString(3)),
                            reader.GetInt64(4) != 0,
                            reader.GetInt64(5) != 0,
                            reader.GetInt64(6) != 0,
                            (LocalAccessRequestStatus)reader.GetInt32(7),
                            Parse(reader.GetString(8)));
                    }
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task SaveStateAsync(LocalStationState state, CancellationToken cancellationToken) =>
        SaveStateAsync(state, null, cancellationToken);

    public async Task SaveStateAsync(LocalStationState state, CommandOutcomeRecord? outcome, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    await WriteStateAsync(connection, transaction, state, cancellationToken).ConfigureAwait(false);
                    if (outcome is not null)
                    {
                        await WriteCommandOutcomeAsync(connection, transaction, outcome, cancellationToken).ConfigureAwait(false);
                    }

                    _faults.BeforeCommit(nameof(SaveStateAsync));
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task AppendLocalSessionEventAsync(Guid sessionId, LocalSessionEventKind kind, DateTimeOffset occurredAt, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                await ExecuteAsync(
                    connection,
                    null,
                    "INSERT INTO LocalSessionEvents (EventId, SessionId, Type, OccurredAt) VALUES ($id, $session, $type, $at);",
                    cancellationToken,
                    ("$id", Guid.NewGuid().ToString("D")),
                    ("$session", sessionId.ToString("D")),
                    ("$type", (int)kind),
                    ("$at", Format(occurredAt))).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<LocalSessionEventRecord>> GetLocalSessionEventsAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var command = connection.CreateCommand();
                await using (command.ConfigureAwait(false))
                {
                    command.CommandText = "SELECT EventId, Type, OccurredAt FROM LocalSessionEvents WHERE SessionId = $session ORDER BY OccurredAt, rowid;";
                    command.Parameters.AddWithValue("$session", sessionId.ToString("D"));
                    var events = new List<LocalSessionEventRecord>();
                    var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    await using (reader.ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        {
                            events.Add(new LocalSessionEventRecord(Guid.Parse(reader.GetString(0)), sessionId, reader.GetInt32(1), Parse(reader.GetString(2))));
                        }
                    }

                    return events;
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task TouchAliveAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        SetMetaAsync(JournalMetaKeys.LastAliveAt, Format(now), cancellationToken);

    public Task MarkCleanShutdownAsync(CancellationToken cancellationToken) =>
        SetMetaAsync(JournalMetaKeys.CleanShutdown, "1", cancellationToken);

    public async Task ClearCleanShutdownAsync(DateTimeOffset bootedAt, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    await SetMetaCoreAsync(connection, transaction, JournalMetaKeys.CleanShutdown, "0", cancellationToken).ConfigureAwait(false);
                    await SetMetaCoreAsync(connection, transaction, JournalMetaKeys.BootedAt, Format(bootedAt), cancellationToken).ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<JournalBootInfo> GetBootInfoAsync(CancellationToken cancellationToken)
    {
        var clean = await GetMetaAsync(JournalMetaKeys.CleanShutdown, cancellationToken).ConfigureAwait(false);
        var alive = await GetMetaAsync(JournalMetaKeys.LastAliveAt, cancellationToken).ConfigureAwait(false);
        var booted = await GetMetaAsync(JournalMetaKeys.BootedAt, cancellationToken).ConfigureAwait(false);
        return new JournalBootInfo(
            clean == "1",
            alive is null ? null : Parse(alive),
            booted is null ? null : Parse(booted));
    }

    public async Task<string?> GetMetaAsync(string key, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                return await GetMetaCoreAsync(connection, null, key, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetMetaAsync(string key, string? value, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                await SetMetaCoreAsync(connection, null, key, value, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<byte[]?> GetProtectedTokenAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var command = connection.CreateCommand();
                await using (command.ConfigureAwait(false))
                {
                    command.CommandText = "SELECT TokenProtected FROM Credentials WHERE Id = 1;";
                    var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                    return value as byte[];
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ResetForEnrollmentAsync(Guid stationId, int stationNumber, byte[] protectedToken, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(protectedToken);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    await ExecuteAsync(
                        connection,
                        transaction,
                        "DELETE FROM Outbox; DELETE FROM ExecutedCommands; DELETE FROM LocalSessionEvents; DELETE FROM CatalogItems;",
                        cancellationToken)
                        .ConfigureAwait(false);
                    await ExecuteAsync(
                        connection,
                        transaction,
                        "INSERT OR REPLACE INTO Credentials (Id, TokenProtected, IssuedAt) VALUES (1, $token, $at);",
                        cancellationToken,
                        ("$token", protectedToken),
                        ("$at", Format(now))).ConfigureAwait(false);
                    foreach (var (key, value) in new (string Key, string? Value)[]
                    {
                        (JournalMetaKeys.StationId, stationId.ToString("D")),
                        (JournalMetaKeys.StationNumber, stationNumber.ToString(CultureInfo.InvariantCulture)),
                        (JournalMetaKeys.NextSequence, "1"),
                        (JournalMetaKeys.LastAckedSequence, "0"),
                        (JournalMetaKeys.LastExecutedCommandId, null),
                        (JournalMetaKeys.CatalogVersion, "0"),
                        (JournalMetaKeys.StationConfigJson, null),
                        (JournalMetaKeys.LastSessionViewJson, null),
                    })
                    {
                        await SetMetaCoreAsync(connection, transaction, key, value, cancellationToken).ConfigureAwait(false);
                    }

                    await WriteStateAsync(connection, transaction, LocalStationState.Initial(now), cancellationToken).ConfigureAwait(false);
                    _faults.BeforeCommit(nameof(ResetForEnrollmentAsync));
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ReplaceCatalogAsync(long catalogVersion, IReadOnlyList<CatalogCacheRow> items, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    var keep = new HashSet<string>(items.Select(i => i.Id.ToString("D")), StringComparer.Ordinal);
                    var existing = new List<string>();
                    var select = connection.CreateCommand();
                    await using (select.ConfigureAwait(false))
                    {
                        select.Transaction = transaction;
                        select.CommandText = "SELECT Id FROM CatalogItems;";
                        var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                        await using (reader.ConfigureAwait(false))
                        {
                            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                            {
                                existing.Add(reader.GetString(0));
                            }
                        }
                    }

                    foreach (var id in existing.Where(id => !keep.Contains(id)))
                    {
                        await ExecuteAsync(connection, transaction, "DELETE FROM CatalogItems WHERE Id = $id;", cancellationToken, ("$id", id))
                            .ConfigureAwait(false);
                    }

                    foreach (var item in items)
                    {
                        await ExecuteAsync(
                            connection,
                            transaction,
                            """
                            INSERT INTO CatalogItems (Id, Json, Row, SortOrder, IsInstalled, CheckedAt) VALUES ($id, $json, $row, $sort, NULL, NULL)
                            ON CONFLICT(Id) DO UPDATE SET Json = excluded.Json, Row = excluded.Row, SortOrder = excluded.SortOrder;
                            """,
                            cancellationToken,
                            ("$id", item.Id.ToString("D")),
                            ("$json", item.Json),
                            ("$row", item.Row),
                            ("$sort", item.SortOrder)).ConfigureAwait(false);
                    }

                    await SetMetaCoreAsync(connection, transaction, JournalMetaKeys.CatalogVersion, catalogVersion.ToString(CultureInfo.InvariantCulture), cancellationToken)
                        .ConfigureAwait(false);
                    _faults.BeforeCommit(nameof(ReplaceCatalogAsync));
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CatalogCacheSnapshot> GetCatalogAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var version = await GetLongMetaAsync(connection, null, JournalMetaKeys.CatalogVersion, 0, cancellationToken).ConfigureAwait(false);
                var command = connection.CreateCommand();
                await using (command.ConfigureAwait(false))
                {
                    command.CommandText = "SELECT Id, Json, IsInstalled, CheckedAt FROM CatalogItems ORDER BY SortOrder, Id;";
                    var items = new List<CatalogCacheRecord>();
                    var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    await using (reader.ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        {
                            items.Add(new CatalogCacheRecord(
                                Guid.Parse(reader.GetString(0)),
                                reader.GetString(1),
                                reader.IsDBNull(2) ? null : reader.GetInt64(2) != 0,
                                reader.IsDBNull(3) ? null : Parse(reader.GetString(3))));
                        }
                    }

                    return new CatalogCacheSnapshot(version, items);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveInstalledAsync(IReadOnlyList<InstalledItem> items, DateTimeOffset checkedAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    foreach (var item in items)
                    {
                        await ExecuteAsync(
                            connection,
                            transaction,
                            "UPDATE CatalogItems SET IsInstalled = $installed, CheckedAt = $at WHERE Id = $id;",
                            cancellationToken,
                            ("$installed", item.IsInstalled ? 1 : 0),
                            ("$at", Format(checkedAt)),
                            ("$id", item.CatalogItemId.ToString("D"))).ConfigureAwait(false);
                    }

                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        // Chiude le connessioni del pool: il file non resta aperto (test con cartelle temporanee, enroll).
        using (var connection = new SqliteConnection(_connectionString))
        {
            SqliteConnection.ClearPool(connection);
        }

        _gate.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    internal static string Format(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    internal static DateTimeOffset Parse(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static Guid? SessionIdOf(AgentEventPayload? payload) => payload switch
    {
        SessionRefPayload p => p.SessionId,
        GamePayload p => p.SessionId,
        GapPayload p => p.SessionId,
        _ => null,
    };

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(connection, null, "PRAGMA foreign_keys=ON; PRAGMA synchronous=FULL;", cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task WriteCommandOutcomeAsync(SqliteConnection connection, SqliteTransaction transaction, CommandOutcomeRecord record, CancellationToken cancellationToken)
    {
        await ExecuteAsync(
            connection,
            transaction,
            "INSERT OR IGNORE INTO ExecutedCommands (CommandId, Type, Outcome, ErrorCode, ExecutedAt) VALUES ($id, $type, $outcome, $error, $at);",
            cancellationToken,
            ("$id", record.CommandId.ToString("D")),
            ("$type", (int)record.Type),
            ("$outcome", (int)record.Outcome),
            ("$error", record.ErrorCode),
            ("$at", Format(record.ExecutedAt))).ConfigureAwait(false);
        await ExecuteAsync(
            connection,
            transaction,
            "DELETE FROM ExecutedCommands WHERE rowid NOT IN (SELECT rowid FROM ExecutedCommands ORDER BY rowid DESC LIMIT $keep);",
            cancellationToken,
            ("$keep", _commandRetention)).ConfigureAwait(false);
        await SetMetaCoreAsync(connection, transaction, JournalMetaKeys.LastExecutedCommandId, record.CommandId.ToString("D"), cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task WriteStateAsync(SqliteConnection connection, SqliteTransaction? transaction, LocalStationState state, CancellationToken cancellationToken) =>
        await ExecuteAsync(
            connection,
            transaction,
            """
            INSERT OR REPLACE INTO LocalState
                (Id, State, OpenSessionId, SessionOpenedAt, TimeStartedAt, IsPaused, CleanupPending, MaintenanceRequested, AccessRequestStatus, UpdatedAt)
            VALUES (1, $state, $session, $opened, $started, $paused, $cleanup, $maintenance, $access, $updated);
            """,
            cancellationToken,
            ("$state", (int)state.State),
            ("$session", state.OpenSessionId?.ToString("D")),
            ("$opened", state.SessionOpenedAt is { } opened ? Format(opened) : null),
            ("$started", state.TimeStartedAt is { } started ? Format(started) : null),
            ("$paused", state.IsPaused ? 1 : 0),
            ("$cleanup", state.CleanupPending ? 1 : 0),
            ("$maintenance", state.MaintenanceRequested ? 1 : 0),
            ("$access", (int)state.AccessRequestStatus),
            ("$updated", Format(state.UpdatedAt))).ConfigureAwait(false);

    private static async Task<string?> GetMetaCoreAsync(SqliteConnection connection, SqliteTransaction? transaction, string key, CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT Value FROM Meta WHERE Key = $key;";
            command.Parameters.AddWithValue("$key", key);
            var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return value as string;
        }
    }

    private static async Task<long> GetLongMetaAsync(SqliteConnection connection, SqliteTransaction? transaction, string key, long fallback, CancellationToken cancellationToken)
    {
        var text = await GetMetaCoreAsync(connection, transaction, key, cancellationToken).ConfigureAwait(false);
        return text is null ? fallback : long.Parse(text, CultureInfo.InvariantCulture);
    }

    private static Task SetMetaCoreAsync(SqliteConnection connection, SqliteTransaction? transaction, string key, string? value, CancellationToken cancellationToken) =>
        ExecuteAsync(
            connection,
            transaction,
            "INSERT INTO Meta (Key, Value) VALUES ($key, $value) ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;",
            cancellationToken,
            ("$key", key),
            ("$value", value));

    private static async Task<long> ScalarLongAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = sql;
            var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }
    }

    private static async Task ExecuteAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.Transaction = transaction;
            command.CommandText = sql;
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
