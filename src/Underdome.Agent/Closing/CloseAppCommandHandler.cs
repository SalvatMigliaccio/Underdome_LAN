using Microsoft.Extensions.Logging;
using Underdome.Agent.Catalog;
using Underdome.Agent.Commands;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Closing;

/// <summary>
/// <c>CloseApp</c> dal gestore (piano 045, par. 5.2): stati <c>SessionOpen</c>, <c>InGame</c>, <c>Maintenance</c>; voce nota
/// all'agente; <c>CommandResult</c> alla fine della chiusura (<c>Succeeded</c> o <c>Failed/close-failed</c>).
/// </summary>
// Req: AG-10, AG-03
internal sealed class CloseAppCommandHandler : ICommandHandler
{
    private readonly ILocalStateStore _state;
    private readonly ICatalogStore _catalog;
    private readonly AppCloser _closer;
    private readonly ILogger<CloseAppCommandHandler> _logger;

    public CloseAppCommandHandler(ILocalStateStore state, ICatalogStore catalog, AppCloser closer, ILogger<CloseAppCommandHandler> logger)
    {
        _state = state;
        _catalog = catalog;
        _closer = closer;
        _logger = logger;
    }

    public IReadOnlyCollection<CommandType> Types { get; } = [CommandType.CloseApp];

    public async Task<CommandHandlerResult> HandleAsync(CommandEnvelope command, CommandOutcomeRecord succeeded, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var current = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
        if (current.State is not (StationState.SessionOpen or StationState.InGame or StationState.Maintenance))
        {
            AgentLog.CommandNotAllowedInState(_logger, command.Type, command.CommandId, current.State);
            return CommandHandlerResult.Rejected(CommandErrorCodes.NotAllowedInState);
        }

        var payload = (CloseAppPayload)command.Payload!;
        await _catalog.EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        if (_catalog.Find(payload.CatalogItemId) is not { } item)
        {
            return CommandHandlerResult.Rejected(CommandErrorCodes.UnknownItem);
        }

        var result = await _closer.CloseItemNowAsync(item, cancellationToken).ConfigureAwait(false);
        return result.Succeeded
            ? CommandHandlerResult.Succeeded()
            : new CommandHandlerResult(CommandOutcome.Failed, CommandErrorCodes.CloseFailed, null);
    }
}
