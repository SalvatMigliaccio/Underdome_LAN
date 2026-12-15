using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using IPNetwork = System.Net.IPNetwork;

namespace Underdome.Server.Catalog.Remote;

/// <summary>Legge le schede di rete del server (piano 048, par. 5.4). Non riusa <c>Wake.INetworkInterfaceProvider</c>,
/// che gestisce solo IPv4.</summary>
// Req: D-35, SC-13, SV-04
public sealed class SystemLocalNetworkAddresses : ILocalNetworkAddresses
{
    public IReadOnlyList<IPNetwork> GetLocalNetworks()
    {
        var networks = new List<IPNetwork>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                var address = EgressAddressPolicy.Normalize(unicast.Address);
                var maxPrefix = address.AddressFamily switch
                {
                    AddressFamily.InterNetwork => 32,
                    AddressFamily.InterNetworkV6 => 128,
                    _ => -1,
                };
                if (maxPrefix < 0)
                {
                    continue;
                }

                networks.Add(new IPNetwork(address, maxPrefix));
                var prefix = unicast.PrefixLength;
                if (prefix > 0 && prefix < maxPrefix)
                {
                    networks.Add(new IPNetwork(MaskAddress(address, prefix), prefix));
                }
            }
        }

        return networks;
    }

    public bool IsNetworkAvailable() => NetworkInterface.GetIsNetworkAvailable();

    /// <summary>Azzera i bit di host: <see cref="IPNetwork"/> accetta solo l'indirizzo di base della rete.</summary>
    public static IPAddress MaskAddress(IPAddress address, int prefixLength)
    {
        ArgumentNullException.ThrowIfNull(address);
        var bytes = address.GetAddressBytes();
        for (var i = 0; i < bytes.Length; i++)
        {
            var bitsInByte = Math.Clamp(prefixLength - (i * 8), 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - bitsInByte));
        }

        return new IPAddress(bytes);
    }
}
