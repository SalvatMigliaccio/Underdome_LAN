namespace Underdome.Server.Catalog.Remote;

/// <summary>Errore dell'importazione con il suo codice; lanciata anche dentro <see cref="GuardedConnectCallback"/>.</summary>
// Req: D-35, SC-13
public sealed class RemoteFetchException : Exception
{
    public RemoteFetchException(RemoteFetchError error, int? upstreamStatus = null)
        : base("Importazione remota rifiutata: " + RemoteFetchErrors.Code(error))
    {
        Error = error;
        UpstreamStatus = upstreamStatus;
    }

    public RemoteFetchException()
        : this(RemoteFetchError.ConnectionFailed)
    {
    }

    public RemoteFetchException(string message)
        : base(message)
    {
        Error = RemoteFetchError.ConnectionFailed;
    }

    public RemoteFetchException(string message, Exception innerException)
        : base(message, innerException)
    {
        Error = RemoteFetchError.ConnectionFailed;
    }

    public RemoteFetchError Error { get; }

    public int? UpstreamStatus { get; }
}
