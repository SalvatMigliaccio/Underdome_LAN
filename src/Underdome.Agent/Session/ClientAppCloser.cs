namespace Underdome.Agent.Session;

/// <summary>Chiusura delle applicazioni del cliente a fine sessione (implementata da <c>Closing.AppCloser</c>, piano 045, AG-10).</summary>
// Req: AG-10
internal interface IClientAppCloser
{
    Task CloseClientApplicationsAsync(CancellationToken cancellationToken);
}
