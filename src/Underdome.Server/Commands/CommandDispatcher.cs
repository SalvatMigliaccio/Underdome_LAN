using Microsoft.AspNetCore.SignalR;
using Underdome.Contracts.Agents;
using Underdome.Server.Agents;

namespace Underdome.Server.Commands;

/// <summary>Consegna un comando alla postazione sulla connessione SignalR aperta (piano 011, par. 5.5).</summary>
// Req: AG-03, NF-02
public interface ICommandDispatcher
{
    /// <summary>Invia <paramref name="envelope"/> al gruppo della postazione; vero se l'invio termina senza eccezioni.</summary>
    Task<bool> TrySendAsync(Guid stationId, CommandEnvelope envelope, CancellationToken cancellationToken = default);
}

public sealed class CommandDispatcher : ICommandDispatcher
{
    private readonly IHubContext<AgentHub, IAgentClient> _hub;
    private readonly ILogger<CommandDispatcher> _logger;

    public CommandDispatcher(IHubContext<AgentHub, IAgentClient> hub, ILogger<CommandDispatcher> logger)
    {
        _hub = hub;
        _logger = logger;
    }

    public async Task<bool> TrySendAsync(Guid stationId, CommandEnvelope envelope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await _hub.Clients.Group("station:" + stationId).ExecuteCommand(envelope).ConfigureAwait(false);
            CommandsLog.CommandDelivered(_logger, stationId, envelope.CommandId, envelope.Type);
            return true;
        }
#pragma warning disable CA1031 // Errore di trasporto: il comando resta Pending e verra' riconsegnato al prossimo Hello.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            CommandsLog.CommandDispatchFailed(_logger, stationId, envelope.CommandId, envelope.Type, ex);
            return false;
        }
    }
}
