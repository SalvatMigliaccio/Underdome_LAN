using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Underdome.Server.Panel.Auth;

/// <summary>Chiave del contatore dei tentativi falliti: operatore + IP di provenienza normalizzato (piano 031).</summary>
public readonly record struct LoginSourceKey(Guid OperatorId, string RemoteIp)
{
    /// <summary>Valore usato quando l'IP remoto non e' disponibile.</summary>
    public const string UnknownIp = "unknown";

    /// <summary>Lunghezza del prefisso IPv6 usato come sorgente: un dispositivo puo' ruotare gli indirizzi nel suo /64.</summary>
    public const int Ipv6SourcePrefixLength = 64;

    /// <summary>Crea la chiave da un IP gia' normalizzato con <c>NetworkFormats.NormalizeIp</c> (IPv4 mappato in IPv6 → IPv4).
    /// Un IPv6 diventa il suo prefisso /64 (es. <c>2001:db8:1:2::/64</c>); IPv4 e IPv4 mappati restano l'indirizzo IPv4.</summary>
    public static LoginSourceKey Create(Guid operatorId, string? normalizedRemoteIp)
        => new(operatorId, NormalizeSource(normalizedRemoteIp));

    /// <summary>Sorgente normalizzata: <see cref="UnknownIp"/> se assente, IPv4 invariato, IPv6 ridotto al prefisso /64.</summary>
    // Req: SC-14, NF-04
    public static string NormalizeSource(string? remoteIp)
    {
        if (string.IsNullOrWhiteSpace(remoteIp))
        {
            return UnknownIp;
        }

        if (!IPAddress.TryParse(remoteIp, out var address))
        {
            return remoteIp;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            return address.MapToIPv4().ToString();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        // Azzera i 64 bit di interfaccia (e l'eventuale scope id) e tiene il prefisso di rete.
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, Ipv6SourcePrefixLength / 8, bytes.Length - (Ipv6SourcePrefixLength / 8));
        return string.Create(CultureInfo.InvariantCulture, $"{new IPAddress(bytes)}/{Ipv6SourcePrefixLength}");
    }
}

/// <summary>
/// Contatore in memoria dei PIN errati per coppia operatore + IP (piano 031, par. 5.2; Q57 = B): dopo
/// <see cref="PanelAuthOptions.MaxFailedAttempts"/> errori si blocca solo quella sorgente, con i passi
/// <see cref="PanelAuthOptions.LockoutMinutesSteps"/>. Il blocco globale dell'operatore resta nel database.
/// Stato solo in memoria (un riavvio lo azzera), al massimo <see cref="PanelAuthOptions.SourceTrackerMaxEntries"/>
/// voci; nessuno stato statico. Singleton.
/// </summary>
// Req: SC-14, NF-04
public sealed class LoginSourceTracker
{
    /// <summary>Dopo 24 ore senza errori il contatore di una coppia non bloccata si azzera (piano 031, par. 5.2).</summary>
    private static readonly TimeSpan FailureMemory = TimeSpan.FromHours(24);

    private readonly ConcurrentDictionary<LoginSourceKey, SourceEntry> _entries = new();
    private readonly Lock _structureLock = new();

    /// <summary>Ultimo <c>SecurityStamp</c> visto per operatore (piano 031, Q57 criterio 4, opzione A): un cambio di timbro
    /// fatto anche fuori processo (<c>admin reset-pin</c>) azzera le coppie al login successivo.</summary>
    private readonly ConcurrentDictionary<Guid, string> _stamps = new();

    /// <summary>Numero di coppie tenute in memoria.</summary>
    public int Count => _entries.Count;

    /// <summary>Secondi di attesa se la coppia e' bloccata, altrimenti <c>null</c>.</summary>
    public int? TryGetLock(LoginSourceKey key, DateTimeOffset now)
    {
        if (!_entries.TryGetValue(key, out var entry))
        {
            return null;
        }

        lock (entry)
        {
            if (entry.LockedUntil is { } until && until > now)
            {
                return Math.Max(1, (int)Math.Ceiling((until - now).TotalSeconds));
            }

            return null;
        }
    }

    /// <summary>Errori registrati per la coppia (0 se non tracciata).</summary>
    public int GetFailures(LoginSourceKey key)
    {
        if (!_entries.TryGetValue(key, out var entry))
        {
            return 0;
        }

        lock (entry)
        {
            return entry.Failures;
        }
    }

    /// <summary>Registra un PIN errato dalla coppia; restituisce la durata in minuti del blocco appena applicato,
    /// oppure <c>null</c> se la coppia non viene bloccata.</summary>
    public int? RegisterFailure(LoginSourceKey key, DateTimeOffset now, PanelAuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var entry = GetOrAddEntry(key, now, options.SourceTrackerMaxEntries);
        if (entry is null)
        {
            // Memoria piena di coppie bloccate: la sorgente non si traccia, resta il blocco globale (NF-04).
            return null;
        }

        lock (entry)
        {
            if (entry.LockedUntil is not { } until || until <= now)
            {
                if (now - entry.LastFailureAt >= FailureMemory)
                {
                    entry.Failures = 0;
                }
            }

            entry.Failures++;
            entry.LastFailureAt = now;

            if (entry.Failures < options.MaxFailedAttempts || options.LockoutMinutesSteps.Count == 0)
            {
                return null;
            }

            var stepIndex = Math.Min(entry.Failures - options.MaxFailedAttempts, options.LockoutMinutesSteps.Count - 1);
            var minutes = options.LockoutMinutesSteps[stepIndex];
            entry.LockedUntil = now.AddMinutes(minutes);
            return minutes;
        }
    }

    /// <summary>Azzera la coppia (login riuscito da quella sorgente).</summary>
    public void Reset(LoginSourceKey key) => _entries.TryRemove(key, out _);

    /// <summary>Azzera tutte le coppie dell'operatore (sblocco Admin o <c>reset-pin</c>).</summary>
    public void ResetOperator(Guid operatorId)
    {
        foreach (var key in _entries.Keys)
        {
            if (key.OperatorId == operatorId)
            {
                _entries.TryRemove(key, out _);
            }
        }
    }

    /// <summary>Confronta il timbro corrente dell'operatore (letto dal database) con l'ultimo visto: se e' cambiato
    /// (reset-pin da CLI, cambio PIN o ruolo, disabilitazione) azzera tutte le coppie dell'operatore e restituisce
    /// <c>true</c>. Chiamato a ogni tentativo di login, dentro il lock per operatore.</summary>
    public bool ObserveSecurityStamp(Guid operatorId, string securityStamp)
    {
        ArgumentException.ThrowIfNullOrEmpty(securityStamp);
        var previous = _stamps.GetValueOrDefault(operatorId);
        _stamps[operatorId] = securityStamp;
        if (previous is null || string.Equals(previous, securityStamp, StringComparison.Ordinal))
        {
            return false;
        }

        ResetOperator(operatorId);
        return true;
    }

    private SourceEntry? GetOrAddEntry(LoginSourceKey key, DateTimeOffset now, int maxEntries)
    {
        if (_entries.TryGetValue(key, out var existing))
        {
            return existing;
        }

        lock (_structureLock)
        {
            if (_entries.TryGetValue(key, out existing))
            {
                return existing;
            }

            if (_entries.Count >= maxEntries && !EvictOldestUnlocked(now, _entries.Count - maxEntries + 1))
            {
                return null;
            }

            var created = new SourceEntry(now);
            _entries[key] = created;
            return created;
        }
    }

    /// <summary>Scarta le voci non bloccate con l'ultimo errore piu' vecchio; vero se ha liberato abbastanza posto.
    /// Prima di rimuovere ricontrolla il blocco sotto <c>lock(entry)</c> e rimuove solo la voce attesa: una coppia
    /// bloccata nel frattempo da un altro thread non viene mai scartata (NF-04).</summary>
    private bool EvictOldestUnlocked(DateTimeOffset now, int needed)
    {
        var candidates = new List<(LoginSourceKey Key, SourceEntry Entry, DateTimeOffset LastFailureAt)>();
        foreach (var (key, entry) in _entries)
        {
            lock (entry)
            {
                if (!IsLocked(entry, now))
                {
                    candidates.Add((key, entry, entry.LastFailureAt));
                }
            }
        }

        var removed = 0;
        foreach (var candidate in candidates.OrderBy(c => c.LastFailureAt))
        {
            if (removed >= needed)
            {
                break;
            }

            lock (candidate.Entry)
            {
                if (!IsLocked(candidate.Entry, now)
                    && _entries.TryRemove(new KeyValuePair<LoginSourceKey, SourceEntry>(candidate.Key, candidate.Entry)))
                {
                    removed++;
                }
            }
        }

        return removed >= needed;
    }

    private static bool IsLocked(SourceEntry entry, DateTimeOffset now)
        => entry.LockedUntil is { } until && until > now;

    private sealed class SourceEntry(DateTimeOffset lastFailureAt)
    {
        public int Failures { get; set; }

        public DateTimeOffset? LockedUntil { get; set; }

        public DateTimeOffset LastFailureAt { get; set; } = lastFailureAt;
    }
}
