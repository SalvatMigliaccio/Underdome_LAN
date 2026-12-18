using System.Net;
using System.Net.Sockets;
using IPNetwork = System.Net.IPNetwork;

namespace Underdome.Server.Catalog.Remote;

/// <summary>
/// Politica degli indirizzi di destinazione dell'importazione remota (piano 048, par. 5.3). Codice puro.
/// Gli intervalli costanti sono una misura di sicurezza e non si disattivano da configurazione: non esiste un'opzione
/// per ammettere reti private o loopback. In aggiunta sono vietate le reti di <c>BlockedNetworks</c> e le sottoreti e
/// gli indirizzi delle schede del server.
/// </summary>
// Req: D-35, SC-13, SV-04, NF-09
public sealed class EgressAddressPolicy
{
    private static readonly IPNetwork[] BlockedIpv4 =
    [
        IPNetwork.Parse("0.0.0.0/8"),
        IPNetwork.Parse("10.0.0.0/8"),
        IPNetwork.Parse("100.64.0.0/10"),
        IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("169.254.0.0/16"),
        IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.0.0.0/24"),
        IPNetwork.Parse("192.0.2.0/24"),
        IPNetwork.Parse("192.88.99.0/24"),
        IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("198.18.0.0/15"),
        IPNetwork.Parse("198.51.100.0/24"),
        IPNetwork.Parse("203.0.113.0/24"),
        IPNetwork.Parse("224.0.0.0/4"),
        IPNetwork.Parse("240.0.0.0/4"),
        IPNetwork.Parse("255.255.255.255/32"),
    ];

    private static readonly IPNetwork[] BlockedIpv6 =
    [
        IPNetwork.Parse("::/128"),
        IPNetwork.Parse("::1/128"),
        // Piano 050, par. 5.2: IPv4-compatibili (deprecati; comprende ::/128 e ::1/128) e IPv4 tradotti (SIIT, RFC 2765).
        IPNetwork.Parse("::/96"),
        IPNetwork.Parse("::ffff:0:0/96"),
        IPNetwork.Parse("::ffff:0:0:0/96"),
        IPNetwork.Parse("64:ff9b::/96"),
        IPNetwork.Parse("64:ff9b:1::/48"),
        IPNetwork.Parse("100::/64"),
        IPNetwork.Parse("2001::/32"),
        IPNetwork.Parse("2001:db8::/32"),
        IPNetwork.Parse("2002::/16"),
        IPNetwork.Parse("fc00::/7"),
        IPNetwork.Parse("fe80::/10"),
        IPNetwork.Parse("fec0::/10"),
        IPNetwork.Parse("ff00::/8"),
    ];

    private readonly bool _allowIpv6;
    private readonly IPNetwork[] _extraBlocked;

    /// <param name="options">Configurazione: <c>AllowIpv6</c> e <c>BlockedNetworks</c>.</param>
    /// <param name="localNetworks">Sottoreti attive e indirizzi del server (<see cref="ILocalNetworkAddresses"/>).</param>
    public EgressAddressPolicy(RemoteFetchOptions options, IReadOnlyList<IPNetwork> localNetworks)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(localNetworks);
        _allowIpv6 = options.AllowIpv6;

        var extra = new List<IPNetwork>(localNetworks);
        foreach (var cidr in options.BlockedNetworks ?? [])
        {
            // Il validatore all'avvio rifiuta voci non interpretabili; qui si ignorano solo per robustezza.
            if (!string.IsNullOrWhiteSpace(cidr) && IPNetwork.TryParse(cidr.Trim(), out var network))
            {
                extra.Add(network);
            }
        }

        _extraBlocked = [.. extra];
    }

    /// <summary>Vero solo se l'indirizzo e' pubblico e non appartiene a nessuna rete vietata.</summary>
    public bool IsAllowed(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var candidate = Normalize(address);

        if (candidate.AddressFamily == AddressFamily.InterNetwork)
        {
            if (BlockedIpv4.Any(n => n.Contains(candidate)))
            {
                return false;
            }
        }
        else if (candidate.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (!_allowIpv6 || BlockedIpv6.Any(n => n.Contains(candidate)))
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        return !_extraBlocked.Any(n => n.Contains(candidate));
    }

    /// <summary>Gli IPv4 mappati in IPv6 (<c>::ffff:a.b.c.d</c>) si convertono in IPv4 e si controllano come tali;
    /// l'id di ambito IPv6 si scarta.</summary>
    public static IPAddress Normalize(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            return address.MapToIPv4();
        }

        return address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0
            ? new IPAddress(address.GetAddressBytes())
            : address;
    }
}
