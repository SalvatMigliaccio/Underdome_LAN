using System.Text.Json;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Lifecycle;

/// <summary>
/// Dati ricevuti dal server e tenuti anche nel journal per funzionare offline al riavvio (piano 037, par. 5.4 e 5.7):
/// ultima <see cref="StationConfig"/>, ultimo <see cref="SessionView"/> (stima del 041) e catalogo da aggiornare (039).
/// </summary>
// Req: AG-02, TR-07, FE-09
internal sealed class ServerDataStore : IDisposable
{
    private readonly IAgentJournal _journal;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private volatile bool _loaded;
    private StationConfig? _config;
    private SessionView? _lastSession;

    public ServerDataStore(IAgentJournal journal)
    {
        _journal = journal;
    }

    public event EventHandler<StationConfig>? ConfigChanged;

    public event EventHandler<SessionView>? SessionUpdated;

    /// <summary>Il server ha una versione del catalogo diversa da quella locale (consumato dal piano 039).</summary>
    public event EventHandler<long>? CatalogOutdated;

    public StationConfig? Config => Volatile.Read(ref _config);

    public SessionView? LastSession => Volatile.Read(ref _lastSession);

    public async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        if (_loaded)
        {
            return;
        }

        await _loadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_loaded)
            {
                return;
            }

            var config = await _journal.GetMetaAsync(JournalMetaKeys.StationConfigJson, cancellationToken).ConfigureAwait(false);
            var session = await _journal.GetMetaAsync(JournalMetaKeys.LastSessionViewJson, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _config, Deserialize<StationConfig>(config));
            Volatile.Write(ref _lastSession, Deserialize<SessionView>(session));
            _loaded = true;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    public async Task SaveConfigAsync(StationConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        await _journal.SetMetaAsync(JournalMetaKeys.StationConfigJson, JsonSerializer.Serialize(config, AgentJson.Options), cancellationToken)
            .ConfigureAwait(false);
        Volatile.Write(ref _config, config);
        ConfigChanged?.Invoke(this, config);
    }

    public async Task SaveSessionAsync(SessionView session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        await _journal.SetMetaAsync(JournalMetaKeys.LastSessionViewJson, JsonSerializer.Serialize(session, AgentJson.Options), cancellationToken)
            .ConfigureAwait(false);
        Volatile.Write(ref _lastSession, session);
        SessionUpdated?.Invoke(this, session);
    }

    public void Dispose() => _loadGate.Dispose();

    public void NotifyCatalogOutdated(long serverVersion) => CatalogOutdated?.Invoke(this, serverVersion);

    private static T? Deserialize<T>(string? json)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(json, AgentJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
