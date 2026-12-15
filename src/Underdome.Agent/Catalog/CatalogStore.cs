using System.Text.Json;
using System.Text.Json.Serialization;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;
using Underdome.Domain.Catalog;

namespace Underdome.Agent.Catalog;

/// <summary>
/// Voce del catalogo in cache (piano 039): la voce validata (con i soli matcher validi), i matcher interpretati e lo stato
/// installato. Comando, argomenti e matcher restano nell'agente: alla shell va solo <c>ShellCatalogItem</c> (AG-07).
/// </summary>
// Req: FE-09, FE-10, AG-07, AG-09
internal sealed record CachedCatalogItem(
    AgentCatalogItem Item,
    IReadOnlyList<ExecutableMatcher> Matchers,
    bool IsInstalled,
    DateTimeOffset? CheckedAt);

/// <summary>Perché il catalogo in memoria è cambiato.</summary>
internal enum CatalogChangeKind
{
    /// <summary>Nuovo catalogo scaricato dal server.</summary>
    Synced,

    /// <summary>È cambiato lo stato installato di almeno una voce.</summary>
    InstalledChanged,
}

/// <summary>Opzioni JSON del catalogo: come il protocollo, enum accettati sia come numero sia come nome.</summary>
internal static class CatalogJson
{
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}

/// <summary>
/// Catalogo in cache visto dagli altri componenti (piano 039; usato da pipe 041 e processi 044): copia in memoria del journal,
/// sostituita in blocco dopo ogni sincronizzazione. Il journal resta la fonte al riavvio, anche col server spento (FE-09).
/// </summary>
// Req: FE-09, FE-10
internal interface ICatalogStore
{
    /// <summary>Versione del catalogo in cache (0 = mai scaricato).</summary>
    long Version { get; }

    /// <summary>Voci in cache, nell'ordine del journal.</summary>
    IReadOnlyList<CachedCatalogItem> Items { get; }

    /// <summary>Catalogo sostituito o stato installato cambiato (piano 039, par. 5.1 "CatalogUpdated").</summary>
    event EventHandler<CatalogChangeKind>? CatalogUpdated;

    Task EnsureLoadedAsync(CancellationToken cancellationToken);

    /// <summary>Voce per id, o <see langword="null"/>.</summary>
    CachedCatalogItem? Find(Guid id);

    /// <summary>Salva nel journal e pubblica il nuovo catalogo (voci già validate).</summary>
    Task ReplaceAsync(long version, IReadOnlyList<CachedCatalogItem> items, CancellationToken cancellationToken);

    /// <summary>Aggiorna lo stato installato; vero se almeno una voce è cambiata (o non era mai stata controllata).</summary>
    Task<bool> SetInstalledAsync(IReadOnlyDictionary<Guid, bool> installed, DateTimeOffset checkedAt, CancellationToken cancellationToken);
}

/// <inheritdoc cref="ICatalogStore"/>
internal sealed class CatalogStore : ICatalogStore, IDisposable
{
    private readonly IAgentJournal _journal;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Snapshot _snapshot = new(0, [], new Dictionary<Guid, CachedCatalogItem>(), new HashSet<Guid>());
    private volatile bool _loaded;

    public CatalogStore(IAgentJournal journal)
    {
        _journal = journal;
    }

    public event EventHandler<CatalogChangeKind>? CatalogUpdated;

    public long Version => _snapshot.Version;

    public IReadOnlyList<CachedCatalogItem> Items => _snapshot.Items;

    public CachedCatalogItem? Find(Guid id) => _snapshot.ById.GetValueOrDefault(id);

    public async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        if (_loaded)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_loaded)
            {
                return;
            }

            var cached = await _journal.GetCatalogAsync(cancellationToken).ConfigureAwait(false);
            var items = new List<CachedCatalogItem>(cached.Items.Count);
            var neverChecked = new HashSet<Guid>();
            foreach (var record in cached.Items)
            {
                if (Deserialize(record.Json) is { } item)
                {
                    items.Add(new CachedCatalogItem(item, ParseMatchers(item.ExecutableMatchers), record.IsInstalled ?? false, record.CheckedAt));
                    if (record.IsInstalled is null)
                    {
                        neverChecked.Add(item.Id);
                    }
                }
            }

            _snapshot = Snapshot.Create(cached.CatalogVersion, items, neverChecked);
            _loaded = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ReplaceAsync(long version, IReadOnlyList<CachedCatalogItem> items, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var rows = items
                .Select(i => new CatalogCacheRow(i.Item.Id, JsonSerializer.Serialize(i.Item, CatalogJson.Options), i.Item.Row, i.Item.SortOrder))
                .ToList();
            await _journal.ReplaceCatalogAsync(version, rows, cancellationToken).ConfigureAwait(false);

            // Le voci che restano conservano l'ultimo stato installato (come nel journal) finché il rilevamento non gira.
            var previous = _snapshot;
            var merged = new List<CachedCatalogItem>(items.Count);
            var neverChecked = new HashSet<Guid>();
            foreach (var item in items)
            {
                if (previous.ById.TryGetValue(item.Item.Id, out var old) && !previous.NeverChecked.Contains(old.Item.Id))
                {
                    merged.Add(item with { IsInstalled = old.IsInstalled, CheckedAt = old.CheckedAt });
                }
                else
                {
                    merged.Add(item with { IsInstalled = false, CheckedAt = null });
                    neverChecked.Add(item.Item.Id);
                }
            }

            _snapshot = Snapshot.Create(version, Ordered(merged), neverChecked);
        }
        finally
        {
            _gate.Release();
        }

        CatalogUpdated?.Invoke(this, CatalogChangeKind.Synced);
    }

    public async Task<bool> SetInstalledAsync(IReadOnlyDictionary<Guid, bool> installed, DateTimeOffset checkedAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(installed);
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        bool changed;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previous = _snapshot;
            var updates = new List<InstalledItem>();
            var items = new List<CachedCatalogItem>(previous.Items.Count);
            changed = false;
            foreach (var item in previous.Items)
            {
                if (installed.TryGetValue(item.Item.Id, out var value))
                {
                    changed |= value != item.IsInstalled || previous.NeverChecked.Contains(item.Item.Id);
                    updates.Add(new InstalledItem(item.Item.Id, value));
                    items.Add(item with { IsInstalled = value, CheckedAt = checkedAt });
                }
                else
                {
                    items.Add(item);
                }
            }

            await _journal.SaveInstalledAsync(updates, checkedAt, cancellationToken).ConfigureAwait(false);
            var neverChecked = new HashSet<Guid>(previous.NeverChecked.Where(id => !installed.ContainsKey(id)));
            _snapshot = Snapshot.Create(previous.Version, items, neverChecked);
        }
        finally
        {
            _gate.Release();
        }

        if (changed)
        {
            CatalogUpdated?.Invoke(this, CatalogChangeKind.InstalledChanged);
        }

        return changed;
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>Matcher validi di una voce (quelli non validi sono già stati scartati alla sincronizzazione).</summary>
    internal static IReadOnlyList<ExecutableMatcher> ParseMatchers(IReadOnlyList<string>? raw)
    {
        var matchers = new List<ExecutableMatcher>();
        foreach (var value in raw ?? [])
        {
            if (ExecutableMatcher.TryParse(value, out var matcher, out _))
            {
                matchers.Add(matcher);
            }
        }

        return matchers;
    }

    private static List<CachedCatalogItem> Ordered(IEnumerable<CachedCatalogItem> items) =>
        [.. items.OrderBy(i => i.Item.SortOrder).ThenBy(i => i.Item.Id)];

    private static AgentCatalogItem? Deserialize(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<AgentCatalogItem>(json, CatalogJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record Snapshot(
        long Version,
        IReadOnlyList<CachedCatalogItem> Items,
        IReadOnlyDictionary<Guid, CachedCatalogItem> ById,
        IReadOnlySet<Guid> NeverChecked)
    {
        public static Snapshot Create(long version, IReadOnlyList<CachedCatalogItem> items, IReadOnlySet<Guid> neverChecked) =>
            new(version, items, items.ToDictionary(i => i.Item.Id), neverChecked);
    }
}
