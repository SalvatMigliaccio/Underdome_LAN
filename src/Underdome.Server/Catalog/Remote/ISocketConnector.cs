using System.Net;
using System.Net.Sockets;

namespace Underdome.Server.Catalog.Remote;

/// <summary>Apertura del socket verso un indirizzo gia' validato (piano 048, par. 5.4). I test la sostituiscono per
/// verificare che con un indirizzo vietato non si tenti alcuna connessione.</summary>
// Req: D-35, SC-13
public interface ISocketConnector
{
    ValueTask<Stream> ConnectAsync(IPEndPoint endpoint, CancellationToken cancellationToken);
}

/// <summary>Connessione TCP reale con <c>Socket.ConnectAsync(IPEndPoint)</c>: nessuna nuova risoluzione DNS.</summary>
// Req: D-35, SC-13
public sealed class SystemSocketConnector : ISocketConnector
{
    public async ValueTask<Stream> ConnectAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
