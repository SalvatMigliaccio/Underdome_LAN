using System.Net;

namespace Underdome.Server.Wake;

/// <summary>Invio di un magic packet Wake-on-LAN verso un endpoint UDP (piano 014, par. 5.1).</summary>
// Req: WL-01
public interface IWakePacketSender
{
    Task SendAsync(ReadOnlyMemory<byte> packet, IPEndPoint target, CancellationToken cancellationToken = default);
}
