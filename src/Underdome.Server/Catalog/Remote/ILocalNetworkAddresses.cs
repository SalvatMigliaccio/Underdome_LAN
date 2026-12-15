using IPNetwork = System.Net.IPNetwork;

namespace Underdome.Server.Catalog.Remote;

/// <summary>Reti e indirizzi locali del server, IPv4 e IPv6 (piano 048, par. 5.4). Si rileggono a ogni importazione.</summary>
// Req: D-35, SC-13, SV-04
public interface ILocalNetworkAddresses
{
    /// <summary>Sottoreti attive delle schede <c>Up</c> e indirizzi del server come host <c>/32</c> e <c>/128</c>.</summary>
    IReadOnlyList<IPNetwork> GetLocalNetworks();

    /// <summary>Avvolge <c>NetworkInterface.GetIsNetworkAvailable()</c>.</summary>
    bool IsNetworkAvailable();
}
