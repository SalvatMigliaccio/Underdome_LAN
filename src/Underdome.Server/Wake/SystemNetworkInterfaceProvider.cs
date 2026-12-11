using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Underdome.Server.Wake;

/// <summary>Legge le interfacce di rete attive (<see cref="OperationalStatus.Up"/>, non loopback)
/// con indirizzo IPv4 e maschera valida tramite <see cref="NetworkInterface.GetAllNetworkInterfaces"/>.</summary>
// Req: WL-01, RT-04
public sealed class SystemNetworkInterfaceProvider : INetworkInterfaceProvider
{
    public IReadOnlyList<NetworkInterfaceSubnet> GetActiveIpv4Subnets()
    {
        var result = new List<NetworkInterfaceSubnet>();
        NetworkInterface[] interfaces;
        try
        {
            interfaces = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException)
        {
            return result;
        }

        foreach (var nic in interfaces)
        {
            if (nic.OperationalStatus != OperationalStatus.Up
                || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            IPInterfaceProperties props;
            try
            {
                props = nic.GetIPProperties();
            }
            catch (NetworkInformationException)
            {
                continue;
            }

            foreach (var unicast in props.UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                {
                    continue;
                }

                var mask = unicast.IPv4Mask;
                if (mask is null
                    || mask.AddressFamily != AddressFamily.InterNetwork
                    || mask.Equals(IPAddress.Any))
                {
                    continue;
                }

                result.Add(new NetworkInterfaceSubnet(unicast.Address, mask));
            }
        }

        return result;
    }
}
