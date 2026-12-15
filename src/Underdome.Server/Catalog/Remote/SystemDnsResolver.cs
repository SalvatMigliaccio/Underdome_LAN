using System.Net;
using System.Net.Sockets;

namespace Underdome.Server.Catalog.Remote;

/// <summary>Risolutore di sistema: solo IPv4 se <c>AllowIpv6 = false</c> (piano 048, par. 5.4, Q82).</summary>
// Req: D-35, SC-13
public sealed class SystemDnsResolver : IDnsResolver
{
    public Task<IPAddress[]> ResolveAsync(string host, bool allowIpv6, CancellationToken cancellationToken)
        => Dns.GetHostAddressesAsync(
            host,
            allowIpv6 ? AddressFamily.Unspecified : AddressFamily.InterNetwork,
            cancellationToken);
}
