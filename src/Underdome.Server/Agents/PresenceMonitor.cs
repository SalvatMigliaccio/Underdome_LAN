using Microsoft.Extensions.Options;
using Underdome.Contracts.Stations;

namespace Underdome.Server.Agents;

/// <summary>
/// Ogni <c>Agents:PresenceCheckSeconds</c> porta a <c>Offline</c> le postazioni <c>Online</c> senza messaggi da
/// piu' di <c>Agents:OfflineAfterSeconds</c> e chiude la loro connessione (piano 010, par. 5.7).
/// </summary>
// Req: AG-02, PN-05
public sealed class PresenceMonitor : BackgroundService
{
    private readonly StationPresenceTracker _presence;
    private readonly StationPresenceService _presenceService;
    private readonly IAgentConnectionRegistry _connections;
    private readonly AgentOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<PresenceMonitor> _logger;

    public PresenceMonitor(
        StationPresenceTracker presence,
        StationPresenceService presenceService,
        IAgentConnectionRegistry connections,
        IOptions<AgentOptions> options,
        TimeProvider time,
        ILogger<PresenceMonitor> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _presence = presence;
        _presenceService = presenceService;
        _connections = connections;
        _options = options.Value;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_options.PresenceCheckSeconds), _time);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await CheckAsync(stoppingToken).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Il controllo periodico non deve fermare il servizio: errore registrato, si riprova al giro dopo.
            catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
            {
                AgentsLog.PresenceMonitorFailed(_logger, ex);
            }
        }
    }

    /// <summary>Un giro di controllo; restituisce il numero di postazioni passate a <c>Offline</c>.</summary>
    public async Task<int> CheckAsync(CancellationToken cancellationToken = default)
    {
        var cutoff = _time.GetUtcNow() - TimeSpan.FromSeconds(_options.OfflineAfterSeconds);
        var count = 0;
        foreach (var (stationId, presence) in _presence.Snapshot())
        {
            if (presence.Connectivity != ConnectivityState.Online
                || presence.LastMessageAt is not { } last
                || last >= cutoff)
            {
                continue;
            }

            if (!await _presenceService.TryGoOfflineIfStaleAsync(stationId, cutoff, "timeout", cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            _connections.Close(stationId);
            count++;
        }

        return count;
    }
}
