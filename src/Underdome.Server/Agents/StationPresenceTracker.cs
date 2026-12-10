using System.Collections.Concurrent;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;

namespace Underdome.Server.Agents;

/// <summary>Presenza di una postazione: connettivita', ultimo messaggio, ultimo stato dichiarato.</summary>
public sealed record StationPresence(
    ConnectivityState Connectivity,
    DateTimeOffset? LastMessageAt,
    StationStatus? LastStatus,
    DateTimeOffset? LastSeenPersistedAt)
{
    public static StationPresence Offline { get; } = new(ConnectivityState.Offline, null, null, null);
}

/// <summary>
/// Connettivita' delle postazioni in memoria (piano 010, par. 5.7): singleton, nessuno stato statico.
/// All'avvio del server sono tutte <c>Offline</c> (par. 3): una postazione assente dal dizionario e' Offline.
/// </summary>
// Req: AG-02, PN-05
public sealed class StationPresenceTracker
{
    private readonly ConcurrentDictionary<Guid, StationPresence> _stations = new();

    public StationPresence Get(Guid stationId)
        => _stations.TryGetValue(stationId, out var presence) ? presence : StationPresence.Offline;

    public IReadOnlyList<KeyValuePair<Guid, StationPresence>> Snapshot() => [.. _stations];

    /// <summary><c>Online</c> dopo un <c>Hello</c> valido.</summary>
    public void MarkOnline(Guid stationId, DateTimeOffset now)
        => _stations.AddOrUpdate(
            stationId,
            _ => new StationPresence(ConnectivityState.Online, now, null, now),
            (_, p) => p with { Connectivity = ConnectivityState.Online, LastMessageAt = now, LastSeenPersistedAt = now });

    /// <summary>Messaggio ricevuto (heartbeat): aggiorna l'ora e lo stato dichiarato.</summary>
    public void Touch(Guid stationId, DateTimeOffset now, StationStatus status)
        => _stations.AddOrUpdate(
            stationId,
            _ => new StationPresence(ConnectivityState.Online, now, status, null),
            (_, p) => p with { Connectivity = ConnectivityState.Online, LastMessageAt = now, LastStatus = status });

    /// <summary>Vero se <c>LastSeenAt</c> va scritto nel database (al piu' una volta per intervallo); se si',
    /// segna la scrittura.</summary>
    public bool TryReservePersist(Guid stationId, DateTimeOffset now, TimeSpan interval)
    {
        while (_stations.TryGetValue(stationId, out var current))
        {
            if (current.LastSeenPersistedAt is { } last && now - last < interval)
            {
                return false;
            }

            if (_stations.TryUpdate(stationId, current with { LastSeenPersistedAt = now }, current))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Porta la postazione a <c>Offline</c>; vero solo se prima era <c>Online</c> (un solo avviso per passaggio).</summary>
    public bool MarkOffline(Guid stationId)
    {
        while (_stations.TryGetValue(stationId, out var current))
        {
            if (current.Connectivity != ConnectivityState.Online)
            {
                return false;
            }

            if (_stations.TryUpdate(stationId, current with { Connectivity = ConnectivityState.Offline }, current))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Verifica scadenza e passaggio <c>Online -> Offline</c> in un solo passo atomico:
    /// se nel frattempo e' arrivato un <c>Hello</c> o un heartbeat (<c>LastMessageAt &gt;= cutoff</c>),
    /// restituisce <c>false</c> senza toccare la presenza.</summary>
    public bool TryMarkOfflineIfStale(Guid stationId, DateTimeOffset cutoff)
    {
        while (_stations.TryGetValue(stationId, out var current))
        {
            if (current.Connectivity != ConnectivityState.Online
                || current.LastMessageAt is not { } last
                || last >= cutoff)
            {
                return false;
            }

            if (_stations.TryUpdate(stationId, current with { Connectivity = ConnectivityState.Offline }, current))
            {
                return true;
            }
        }

        return false;
    }
}
