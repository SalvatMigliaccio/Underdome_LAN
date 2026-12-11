using System.Net;
using System.Net.Sockets;

namespace Underdome.Server.Wake;

/// <summary>Invio UDP del magic packet (piano 014, par. 5.1): un <see cref="UdpClient"/> con
/// <c>EnableBroadcast = true</c> creato per ogni invio e chiuso subito, senza nessuna porta in ascolto.</summary>
// Req: WL-01, RT-04
public sealed class UdpWakePacketSender : IWakePacketSender
{
    public async Task SendAsync(ReadOnlyMemory<byte> packet, IPEndPoint target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        using var client = new UdpClient(target.AddressFamily);
        client.EnableBroadcast = true;
        await client.SendAsync(packet, target, cancellationToken).ConfigureAwait(false);
    }
}
