using Underdome.Contracts.Agents;

namespace Underdome.Agent.Connection;

/// <summary>
/// Collegamento all'hub <c>/hubs/agent</c> visto dagli altri componenti (piano 037, par. 5.2). Un solo collegamento
/// alla volta; i metodi di invio lanciano <see cref="ServerOfflineException"/> se il server non c'e'.
/// </summary>
// Req: AG-02, AG-04, SC-13
internal interface IServerLink
{
    /// <summary>Vero dopo un <c>Hello</c> riuscito e finche' il collegamento resta aperto.</summary>
    bool IsOnline { get; }

    /// <summary>Ultima risposta a <c>Hello</c> (anche se ora offline).</summary>
    HelloResponse? LastHello { get; }

    event EventHandler? ConnectivityChanged;

    /// <summary>Dopo ogni <c>Hello</c> riuscito (primo collegamento o ripreso), a riconciliazione fatta.</summary>
    event EventHandler<HelloResponse>? HelloCompleted;

    /// <summary>Comando ricevuto con <c>ExecuteCommand</c>.</summary>
    event EventHandler<CommandEnvelope>? CommandReceived;

    /// <summary>Il primo <c>Hello</c> dall'avvio, o <see langword="null"/> se non arriva entro <paramref name="timeout"/>.</summary>
    Task<HelloResponse?> WaitForFirstHelloAsync(TimeSpan timeout, CancellationToken cancellationToken);

    Task<EventAck> ReportEventsAsync(EventBatch batch, CancellationToken cancellationToken);

    Task SendHeartbeatAsync(StationStatus status, CancellationToken cancellationToken);

    Task SendAlertAsync(AgentAlert alert, CancellationToken cancellationToken);

    Task SendCommandResultAsync(CommandResultMessage result, CancellationToken cancellationToken);

    /// <summary>Voci del catalogo installate (piano 039, par. 5.3; FE-10, AG-04).</summary>
    Task ReportInstalledAsync(InstalledItems items, CancellationToken cancellationToken);
}

/// <summary>Il server non e' collegato.</summary>
internal sealed class ServerOfflineException : Exception
{
    public ServerOfflineException()
        : base("Server non collegato.")
    {
    }

    public ServerOfflineException(string message)
        : base(message)
    {
    }

    public ServerOfflineException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
