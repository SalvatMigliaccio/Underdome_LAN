using Microsoft.Extensions.Logging;
using Underdome.Agent.Hosting;

namespace Underdome.Agent.Session;

/// <summary>Chiusura delle applicazioni del cliente a fine sessione (implementata nel piano 045, AG-10).</summary>
// Req: AG-10
internal interface IClientAppCloser
{
    Task CloseClientApplicationsAsync(CancellationToken cancellationToken);
}

/// <summary>Provvisorio fino al piano 045: non chiude nulla e lo registra.</summary>
internal sealed class ProvisionalClientAppCloser : IClientAppCloser
{
    private readonly ILogger<ProvisionalClientAppCloser> _logger;

    public ProvisionalClientAppCloser(ILogger<ProvisionalClientAppCloser> logger)
    {
        _logger = logger;
    }

    public Task CloseClientApplicationsAsync(CancellationToken cancellationToken)
    {
        AgentLog.ClientAppsCloseNotImplemented(_logger);
        return Task.CompletedTask;
    }
}
