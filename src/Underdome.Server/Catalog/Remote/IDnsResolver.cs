using System.Net;

namespace Underdome.Server.Catalog.Remote;

/// <summary>Risoluzione DNS dell'importazione remota (piano 048, par. 5.4); nei test si sostituisce con un finto.</summary>
// Req: D-35, SC-13
public interface IDnsResolver
{
    /// <param name="allowIpv6">Se falso si chiedono solo record A (IPv4).</param>
    Task<IPAddress[]> ResolveAsync(string host, bool allowIpv6, CancellationToken cancellationToken);
}
