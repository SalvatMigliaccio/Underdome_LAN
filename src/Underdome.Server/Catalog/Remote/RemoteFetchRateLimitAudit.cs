using System.Collections.Concurrent;

namespace Underdome.Server.Catalog.Remote;

/// <summary>
/// Soppressione delle voci di registro per i rifiuti <c>rate-limited</c> (429) dell'importazione da indirizzo
/// (piano 050, par. 5.1, Q84 = A): al massimo una voce <c>MediaFetchFailed</c> per operatore per finestra.
/// </summary>
// Req: NF-06, PN-14, D-35
public interface IRemoteFetchRateLimitAudit
{
    /// <summary>Vero solo al primo rifiuto dell'operatore in una finestra di soppressione lunga <paramref name="window"/>,
    /// che parte dal rifiuto registrato; falso per i rifiuti successivi nella stessa finestra.</summary>
    bool TryReserve(Guid operatorId, DateTimeOffset now, TimeSpan window);
}

/// <summary>Singleton: stato per istanza (nessuno stato <c>static</c> mutabile), potato a ogni chiamata.</summary>
// Req: NF-06, PN-14, D-35
public sealed class RemoteFetchRateLimitAudit : IRemoteFetchRateLimitAudit
{
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _windowEnds = new();

    public bool TryReserve(Guid operatorId, DateTimeOffset now, TimeSpan window)
    {
        foreach (var entry in _windowEnds)
        {
            if (entry.Value <= now)
            {
                _windowEnds.TryRemove(entry);
            }
        }

        var newEnd = now + window;
        while (true)
        {
            if (_windowEnds.TryGetValue(operatorId, out var currentEnd))
            {
                if (currentEnd > now)
                {
                    return false;
                }

                if (_windowEnds.TryUpdate(operatorId, newEnd, currentEnd))
                {
                    return true;
                }

                continue;
            }

            if (_windowEnds.TryAdd(operatorId, newEnd))
            {
                return true;
            }
        }
    }
}
