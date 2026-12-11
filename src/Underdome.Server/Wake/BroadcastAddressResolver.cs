using System.Net;
using System.Net.Sockets;
using System.Numerics;
using Microsoft.Extensions.Options;

namespace Underdome.Server.Wake;

/// <summary>
/// Risoluzione dell'indirizzo di broadcast per il magic packet (piano 014, par. 5.1; Q30):
/// se <c>LastIp</c> sta nella stessa sottorete di una scheda IPv4 attiva del server, usa il broadcast
/// diretto (<c>ip | ~mask</c>); altrimenti usa <c>Wake:BroadcastAddresses</c>; se vuota, <c>255.255.255.255</c>.
/// </summary>
// Req: WL-01, RT-04, NF-09
public sealed class BroadcastAddressResolver
{
    private readonly INetworkInterfaceProvider _interfaces;
    private readonly IOptions<WakeOptions> _options;

    public BroadcastAddressResolver(INetworkInterfaceProvider interfaces, IOptions<WakeOptions> options)
    {
        ArgumentNullException.ThrowIfNull(interfaces);
        ArgumentNullException.ThrowIfNull(options);
        _interfaces = interfaces;
        _options = options;
    }

    public IReadOnlyList<IPAddress> Resolve(string? lastIp)
    {
        if (string.IsNullOrWhiteSpace(lastIp) || !IPAddress.TryParse(lastIp.Trim(), out var parsed))
        {
            return Resolve((IPAddress?)null);
        }

        return Resolve(parsed);
    }

    public IReadOnlyList<IPAddress> Resolve(IPAddress? lastIp)
    {
        var ipv4 = NormalizeIpv4(lastIp);
        if (ipv4 is not null)
        {
            var matched = FindDirectedBroadcast(ipv4);
            if (matched is not null)
            {
                return [matched];
            }
        }

        var configured = ResolveConfiguredAddresses();
        if (configured.Count > 0)
        {
            return configured;
        }

        return [IPAddress.Broadcast];
    }

    private IPAddress? FindDirectedBroadcast(IPAddress stationIp)
    {
        var stationBytes = stationIp.GetAddressBytes();
        IPAddress? bestBroadcast = null;
        var bestPrefixBits = -1;

        foreach (var subnet in _interfaces.GetActiveIpv4Subnets())
        {
            if (subnet.Address.AddressFamily != AddressFamily.InterNetwork
                || subnet.Mask.AddressFamily != AddressFamily.InterNetwork)
            {
                continue;
            }

            var addrBytes = subnet.Address.GetAddressBytes();
            var maskBytes = subnet.Mask.GetAddressBytes();
            var prefixBits = CountMaskBits(maskBytes);
            if (prefixBits is 0 or 32)
            {
                continue;
            }

            if (!IsSameSubnet(stationBytes, addrBytes, maskBytes))
            {
                continue;
            }

            if (prefixBits > bestPrefixBits)
            {
                bestPrefixBits = prefixBits;
                bestBroadcast = ComputeDirectedBroadcast(addrBytes, maskBytes);
            }
        }

        return bestBroadcast;
    }

    private List<IPAddress> ResolveConfiguredAddresses()
    {
        var result = new List<IPAddress>();
        var configured = _options.Value.BroadcastAddresses;
        if (configured is null || configured.Count == 0)
        {
            return result;
        }

        foreach (var entry in configured)
        {
            if (WakeOptionsValidator.TryParseValidBroadcastIpv4(entry, out var ip) && !result.Contains(ip))
            {
                result.Add(ip);
            }
        }

        return result;
    }

    private static IPAddress? NormalizeIpv4(IPAddress? ip)
    {
        if (ip is null)
        {
            return null;
        }

        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        return ip.AddressFamily == AddressFamily.InterNetwork ? ip : null;
    }

    private static bool IsSameSubnet(byte[] a, byte[] b, byte[] mask)
    {
        for (var i = 0; i < 4; i++)
        {
            if ((a[i] & mask[i]) != (b[i] & mask[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static IPAddress ComputeDirectedBroadcast(byte[] address, byte[] mask)
    {
        var broadcast = new byte[4];
        for (var i = 0; i < 4; i++)
        {
            broadcast[i] = (byte)(address[i] | ~mask[i]);
        }

        return new IPAddress(broadcast);
    }

    private static int CountMaskBits(byte[] mask)
    {
        var total = 0;
        foreach (var b in mask)
        {
            total += BitOperations.PopCount(b);
        }

        return total;
    }
}
