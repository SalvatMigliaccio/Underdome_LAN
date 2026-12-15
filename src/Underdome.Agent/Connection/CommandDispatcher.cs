using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Underdome.Agent.Commands;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Connection;

/// <summary>
/// Comandi dal server (<c>ExecuteCommand</c> e <c>PendingCommands</c> di <c>Hello</c>) verso <see cref="ICommandProcessor"/>,
/// uno alla volta e solo a sequenza di avvio finita (piano 037, par. 5.4 punto 4 e 5.6); l'esito torna con
/// <c>CommandResult</c>.
/// </summary>
// Req: AG-03
internal sealed class CommandDispatcher : BackgroundService
{
    private readonly IServerLink _link;
    private readonly ICommandProcessor _processor;
    private readonly IBootState _boot;
    private readonly ILogger<CommandDispatcher> _logger;
    private readonly Channel<CommandEnvelope> _queue = Channel.CreateUnbounded<CommandEnvelope>(new UnboundedChannelOptions { SingleReader = true });

    public CommandDispatcher(IServerLink link, ICommandProcessor processor, IBootState boot, ILogger<CommandDispatcher> logger)
    {
        _link = link;
        _processor = processor;
        _boot = boot;
        _logger = logger;
        _link.CommandReceived += (_, command) => _queue.Writer.TryWrite(command);
        _link.HelloCompleted += (_, hello) =>
        {
            foreach (var command in hello.PendingCommands)
            {
                _queue.Writer.TryWrite(command);
            }
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _boot.Completion.WaitAsync(stoppingToken).ConfigureAwait(false);
            await foreach (var command in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                var execution = await _processor.ProcessAsync(command, stoppingToken).ConfigureAwait(false);
                try
                {
                    await _link.SendCommandResultAsync(execution.Result, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is ServerOfflineException or HubException or InvalidOperationException or IOException)
                {
                    // Il server riconsegna i comandi non chiusi al prossimo Hello.
                    AgentLog.ServerMessageIgnored(_logger, AgentProtocol.ServerMethods.CommandResult);
                }

                // Piano 038: il lavoro successivo (es. pulizia dopo BeginCleanup) parte dopo la risposta, anche se non e' arrivata.
                execution.AfterReply?.Invoke();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Arresto del servizio.
        }
    }
}
