using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Underdome.Server.Panel.Auth;

namespace Underdome.Server.Panel.Hubs;

/// <summary>
/// Hub SignalR <c>/hubs/panel</c> per le notifiche in tempo reale dal server al pannello gestore
/// (piano 017, par. 5.1). Solo notifiche server -&gt; client: nessun metodo mutativo e' esposto sull'hub,
/// tutti i comandi passano da REST + CSRF (<c>docs/04-progettazione-tecnica.md</c> par. 6).
/// </summary>
// Req: PN-01, PN-02, PN-03, PN-05, NF-02, SC-14
[Authorize(AuthenticationSchemes = PanelAuthentication.Scheme, Policy = PanelAuthentication.OperatorPolicy)]
public sealed class PanelHub : Hub<IPanelClient>
{
    public const string HubPath = "/hubs/panel";

    private readonly IPanelConnectionRegistry _connections;
    private readonly TimeProvider _time;
    private readonly ILogger<PanelHub> _logger;

    public PanelHub(
        IPanelConnectionRegistry connections,
        TimeProvider time,
        ILogger<PanelHub> logger)
    {
        _connections = connections;
        _time = time;
        _logger = logger;
    }

    public override async Task OnConnectedAsync()
    {
        var operatorId = PanelAuthentication.GetOperatorId(Context.User);
        if (!PanelAuthentication.TryGetSessionId(Context.User, out var sessionId))
        {
            // Piano 029: senza sessione registrata la connessione non e' ammessa.
            PanelLog.ConnectionRevoked(_logger, operatorId, Context.ConnectionId, "session-missing");
            Context.Abort();
            return;
        }

        var stamp = Context.User?.FindFirst(PanelAuthentication.SecurityStampClaim)?.Value ?? string.Empty;
        var now = _time.GetUtcNow();

        var registered = _connections.Register(new PanelConnection(
            ConnectionId: Context.ConnectionId,
            OperatorId: operatorId,
            SessionId: sessionId,
            SecurityStamp: stamp,
            Context: Context,
            ConnectedAt: now));
        if (!registered)
        {
            PanelLog.ConnectionRevoked(_logger, operatorId, Context.ConnectionId, "session-revoked");
            return;
        }

        PanelLog.PanelConnected(_logger, operatorId, Context.ConnectionId);
        await base.OnConnectedAsync().ConfigureAwait(false);
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var removed = _connections.Remove(Context.ConnectionId);
        if (removed is not null)
        {
            PanelLog.PanelDisconnected(_logger, removed.OperatorId, Context.ConnectionId);
        }

        await base.OnDisconnectedAsync(exception).ConfigureAwait(false);
    }
}
