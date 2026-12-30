using Microsoft.Extensions.Options;
using Underdome.Agent.Catalog;
using Underdome.Agent.Configuration;
using Underdome.Agent.Connection;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Session;
using Underdome.Agent.Shell;
using Underdome.Contracts.Shell;

namespace Underdome.Agent.Pipes;

/// <summary>
/// Fotografia completa per la shell (piano 041, par. 5.5): postazione, stato, connettività, stima della sessione, tariffa e
/// minimo (congelati se la sessione è aperta), richiesta di accesso, catalogo per la shell (039), messaggio in attesa e
/// dispositivi di input esclusi del profilo (piano 058, FE-07; dalla configurazione salvata nel journal, quindi anche offline).
/// Mai comandi, argomenti o matcher (AG-07).
/// </summary>
// Req: AG-07, FE-09, FE-10, TR-07, CV-03, FE-07
internal sealed class SnapshotBuilder
{
    private readonly ILocalStateStore _state;
    private readonly ServerDataStore _serverData;
    private readonly IServerLink _link;
    private readonly ICatalogStore _catalog;
    private readonly IShellCatalogBuilder _shellCatalog;
    private readonly SessionTickProducer _ticks;
    private readonly PendingMessageStore _pending;
    private readonly AgentOptions _options;

    public SnapshotBuilder(
        ILocalStateStore state,
        ServerDataStore serverData,
        IServerLink link,
        ICatalogStore catalog,
        IShellCatalogBuilder shellCatalog,
        SessionTickProducer ticks,
        PendingMessageStore pending,
        IOptions<AgentOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _state = state;
        _serverData = serverData;
        _link = link;
        _catalog = catalog;
        _shellCatalog = shellCatalog;
        _ticks = ticks;
        _pending = pending;
        _options = options.Value;
    }

    public async Task<StationSnapshot> BuildAsync(CancellationToken cancellationToken)
    {
        var state = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
        var tick = await _ticks.ComputeAsync(cancellationToken).ConfigureAwait(false);
        var (rate, minimum) = _ticks.Rates(tick is null ? null : state.OpenSessionId);
        var config = _serverData.Config;
        return new StationSnapshot(
            config?.StationNumber ?? _options.Server.StationNumber,
            config?.DisplayName ?? string.Empty,
            state.State,
            _link.IsOnline,
            tick,
            rate,
            minimum,
            ShellStateBridge.ToShell(state.AccessRequestStatus),
            _catalog.Version,
            _shellCatalog.Build(),
            _pending.Peek(),
            config?.ExcludedInputDevices ?? []);
    }
}
