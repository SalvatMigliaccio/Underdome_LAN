using Underdome.Contracts.Agents;

namespace Underdome.Agent.Storage;

/// <summary>
/// Journal locale dell'agente (piano 036, par. 5.3; docs/04 par. 3 "Riconciliazione"): stato, coda degli eventi
/// numerati non ancora confermati, comandi eseguiti, sessione locale e token protetto. Ogni operazione e' una
/// transazione: un crash non lascia mai dati a meta' (NF-04).
/// </summary>
// Req: TR-04, NF-04, AG-02, AG-03
internal interface IAgentJournal
{
    /// <summary>Segnalato dopo il commit di ogni nuovo evento (sveglia la coda di invio, piano 037).</summary>
    event EventHandler? EventAppended;

    /// <summary>Crea o aggiorna lo schema. Lancia se il file non e' un journal valido o ha uno schema piu' recente.</summary>
    Task InitializeAsync(CancellationToken cancellationToken);

    /// <summary>Accoda un evento con la sequenza successiva; un evento di sessione va anche in
    /// <c>LocalSessionEvents</c>, nella stessa transazione.</summary>
    Task<AgentEvent> AppendEventAsync(AgentEventType type, AgentEventPayload? payload, DateTimeOffset occurredAt, CancellationToken cancellationToken);

    /// <summary>Eventi non confermati con sequenza maggiore di <paramref name="afterSequence"/>, in ordine.</summary>
    Task<IReadOnlyList<AgentEvent>> GetPendingEventsAsync(long afterSequence, int max, CancellationToken cancellationToken);

    /// <summary>Conferma fino a <paramref name="lastSequence"/>: cancella dalla coda; <c>LastAckedSequence</c> non torna mai indietro.</summary>
    Task AcknowledgeAsync(long lastSequence, CancellationToken cancellationToken);

    Task<JournalSequences> GetSequencesAsync(CancellationToken cancellationToken);

    Task<CommandOutcomeRecord?> TryGetCommandOutcomeAsync(Guid commandId, CancellationToken cancellationToken);

    /// <summary>Ricorda l'esito (il primo vince) e pota oltre il limite configurato.</summary>
    Task RecordCommandOutcomeAsync(CommandOutcomeRecord record, CancellationToken cancellationToken);

    Task<Guid?> GetLastExecutedCommandIdAsync(CancellationToken cancellationToken);

    Task<LocalStationState> GetStateAsync(CancellationToken cancellationToken);

    Task SaveStateAsync(LocalStationState state, CancellationToken cancellationToken);

    /// <summary>Salva lo stato e, se c'e', l'esito del comando che lo ha cambiato nella stessa transazione (piano 038,
    /// par. 5.1 punto 6): un crash non lascia uno stato cambiato senza esito, ne' il contrario.</summary>
    Task SaveStateAsync(LocalStationState state, CommandOutcomeRecord? outcome, CancellationToken cancellationToken);

    /// <summary>Evento di sessione solo locale (pausa e ripresa, TR-05): non entra nella coda verso il server.</summary>
    Task AppendLocalSessionEventAsync(Guid sessionId, LocalSessionEventKind kind, DateTimeOffset occurredAt, CancellationToken cancellationToken);

    /// <summary>Eventi di sessione locali della sessione, in ordine di orario (stima offline, piani 038 e 041).</summary>
    Task<IReadOnlyList<LocalSessionEventRecord>> GetLocalSessionEventsAsync(Guid sessionId, CancellationToken cancellationToken);

    /// <summary>Aggiorna <c>LastAliveAt</c> (ogni <c>Agent:Journal:LastAliveIntervalSeconds</c>).</summary>
    Task TouchAliveAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Scritto solo dallo spegnimento ordinato (piano 045).</summary>
    Task MarkCleanShutdownAsync(CancellationToken cancellationToken);

    /// <summary>All'avvio: azzera <c>CleanShutdown</c> e salva <c>BootedAt</c>.</summary>
    Task ClearCleanShutdownAsync(DateTimeOffset bootedAt, CancellationToken cancellationToken);

    Task<JournalBootInfo> GetBootInfoAsync(CancellationToken cancellationToken);

    Task<string?> GetMetaAsync(string key, CancellationToken cancellationToken);

    Task SetMetaAsync(string key, string? value, CancellationToken cancellationToken);

    Task<byte[]?> GetProtectedTokenAsync(CancellationToken cancellationToken);

    /// <summary>Sostituisce in una transazione le voci del catalogo in cache e <c>Meta.CatalogVersion</c> (piano 039, par. 5.1).
    /// Le voci che restano conservano l'ultimo stato installato.</summary>
    Task ReplaceCatalogAsync(long catalogVersion, IReadOnlyList<CatalogCacheRow> items, CancellationToken cancellationToken);

    /// <summary>Catalogo in cache con lo stato installato salvato (piano 039).</summary>
    Task<CatalogCacheSnapshot> GetCatalogAsync(CancellationToken cancellationToken);

    /// <summary>Salva lo stato installato delle voci indicate (piano 039, par. 5.3).</summary>
    Task SaveInstalledAsync(IReadOnlyList<InstalledItem> items, DateTimeOffset checkedAt, CancellationToken cancellationToken);

    /// <summary>Registrazione riuscita: salva il token protetto e azzera coda, comandi, eventi di sessione e sequenze
    /// (il server azzera <c>LastAgentSequence</c>, piano 010); stato locale <c>Off</c>. Una sola transazione.</summary>
    Task ResetForEnrollmentAsync(Guid stationId, int stationNumber, byte[] protectedToken, DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>Solo per i test: eccezione simulata prima del commit (piano 036, caso di test NF-04).</summary>
internal interface IJournalFaultInjector
{
    void BeforeCommit(string operation);
}

/// <summary>Nessun guasto simulato (produzione).</summary>
internal sealed class NoJournalFaults : IJournalFaultInjector
{
    public static NoJournalFaults Instance { get; } = new();

    public void BeforeCommit(string operation)
    {
    }
}

/// <summary>Voce da salvare nella tabella <c>CatalogItems</c> (piano 039): JSON della voce validata, riga e ordine.</summary>
internal sealed record CatalogCacheRow(Guid Id, string Json, string Row, int SortOrder);

/// <summary>Voce letta da <c>CatalogItems</c>; <paramref name="IsInstalled"/> null se mai controllata.</summary>
internal sealed record CatalogCacheRecord(Guid Id, string Json, bool? IsInstalled, DateTimeOffset? CheckedAt);

/// <summary>Catalogo in cache: versione e voci.</summary>
internal sealed record CatalogCacheSnapshot(long CatalogVersion, IReadOnlyList<CatalogCacheRecord> Items);
