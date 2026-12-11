using System.Net;

namespace Underdome.Server.Wake;

/// <summary>Indirizzo IPv4 e maschera di una scheda di rete attiva del server (piano 014, par. 5.1).</summary>
// Req: WL-01, RT-04
public sealed record NetworkInterfaceSubnet(IPAddress Address, IPAddress Mask);

/// <summary>Elenco delle sottoreti IPv4 attive della macchina; falsificabile nei test (piano 014, par. 5.1).</summary>
// Req: WL-01, RT-04
public interface INetworkInterfaceProvider
{
    IReadOnlyList<NetworkInterfaceSubnet> GetActiveIpv4Subnets();
}
