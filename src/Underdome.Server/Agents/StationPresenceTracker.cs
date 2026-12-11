using System.Collections.Concurrent;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;

namespace Underdome.Server.Agents;

/// <summary>Presenza di una postazione: connettivita', ultimo messaggio, ultimo stato dichiarato e finestra Wake-on-LAN.</summary>
public sealed record StationPresence(
    ConnectivityState Connectivity,
    DateTimeOffset? LastMessageAt,
    StationStatus? LastStatus,
    DateTimeOffset? LastSeenPersistedAt,
    DateTimeOffset? WakeStartedAt = null,
    DateTimeOffset? WakeExpiresAt = null)
{
    public static StationPresence Offline { get; } = new(ConnectivityState.Offline, null, null, null);
}

/// <summary>
/// Connettivita' delle postazioni in memoria (piano 010, par. 5.7; piano 014, par. 5.2): singleton, nessuno stato statico.
/// All'avvio del server sono tutte <c>Offline</c> (par. 3): una postazione assente dal dizionario e' Offline.
/// </summary>
// Req: AG-02, PN-05, WL-03
public sealed class StationPresenceTracker
{
    private readonly ConcurrentDictionary<Guid, StationPresence> _stations = new();

    public StationPresence Get(Guid stationId)
        => _stations.TryGetValue(stationId, out var presence) ? presence : StationPresence.Offline;

    public IReadOnlyList<KeyValuePair<Guid, StationPresence>> Snapshot() => [.. _stations];

    /// <summary><c>Online</c> dopo un <c>Hello</c> valido. Se la postazione era in <c>WakingUp</c>, restituisce
    /// il tempo trascorso dall'invio del magic packet (WL-03); altrimenti <c>null</c>.</summary>
    public TimeSpan? MarkOnline(Guid stationId, DateTimeOffset now)
    {
        while (true)
        {
            if (!_stations.TryGetValue(stationId, out var current))
            {
                var added = new StationPresence(ConnectivityState.Online, now, null, now);
                if (_stations.TryAdd(stationId, added))
                {
                    return null;
                }

                continue;
            }

            TimeSpan? wakeDuration = current.Connectivity == ConnectivityState.WakingUp && current.WakeStartedAt is { } started
                ? (now >= started ? now - started : TimeSpan.Zero)
                : null;

            var updated = current with
            {
                Connectivity = ConnectivityState.Online,
                LastMessageAt = now,
                LastSeenPersistedAt = now,
                WakeStartedAt = null,
                WakeExpiresAt = null,
            };

            if (_stations.TryUpdate(stationId, updated, current))
            {
                return wakeDuration;
            }
        }
    }

    /// <summary>Imposta <c>WakingUp</c> con finestra di scadenza; restituisce <c>false</c> se la postazione e' gia' <c>Online</c>.</summary>
    public bool MarkWakingUp(Guid stationId, DateTimeOffset startedAt, DateTimeOffset expiresAt)
    {
        while (true)
        {
            if (!_stations.TryGetValue(stationId, out var current))
            {
                var added = new StationPresence(ConnectivityState.WakingUp, null, null, null, startedAt, expiresAt);
                if (_stations.TryAdd(stationId, added))
                {
                    return true;
                }

                continue;
            }

            if (current.Connectivity == ConnectivityState.Online)
            {
                return false;
            }

            var updated = current with
            {
                Connectivity = ConnectivityState.WakingUp,
                WakeStartedAt = startedAt,
                WakeExpiresAt = expiresAt,
            };

            if (_stations.TryUpdate(stationId, updated, current))
            {
                return true;
            }
        }
    }

    /// <summary>Transizione atomica <c>WakingUp -&gt; Offline</c> se la finestra e' scaduta (<c>WakeExpiresAt &lt;= now</c>).</summary>
    public bool TryExpireWake(Guid stationId, DateTimeOffset now, out DateTimeOffset? wakeStartedAt)
    {
        wakeStartedAt = null;
        while (_stations.TryGetValue(stationId, out var current))
        {
            if (current.Connectivity != ConnectivityState.WakingUp
                || current.WakeExpiresAt is not { } expiresAt
                || expiresAt > now)
            {
                return false;
            }

            var updated = current with
            {
                Connectivity = ConnectivityState.Offline,
                WakeStartedAt = null,
                WakeExpiresAt = null,
            };

            if (_stations.TryUpdate(stationId, updated, current))
            {
                wakeStartedAt = current.WakeStartedAt;
                return true;
            }
        }

        return false;
    }

    /// <summary>Messaggio ricevuto (heartbeat): aggiorna l'ora e lo stato dichiarato.</summary>
    public void Touch(Guid stationId, DateTimeOffset now, StationStatus status)
        => _stations.AddOrUpdate(
            stationId,
            _ => new StationPresence(ConnectivityState.Online, now, status, null),
            (_, p) => p with
            {
                Connectivity = ConnectivityState.Online,
                LastMessageAt = now,
                LastStatus = status,
                WakeStartedAt = null,
                WakeExpiresAt = null,
            });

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
