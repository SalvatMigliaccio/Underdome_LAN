using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Stations;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Agents;

/// <summary>Passaggio <c>Online -> Offline</c> (piano 010, par. 5.7): con la postazione non <c>Off</c> crea
/// l'avviso <c>StationOffline</c> (Q25); dopo uno spegnimento ordinato nessun avviso. In M2 l'avviso e' solo salvato.</summary>
// Req: PN-05, AG-02
public sealed class StationPresenceService
{
    private readonly StationPresenceTracker _tracker;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<StationPresenceService> _logger;

    public StationPresenceService(StationPresenceTracker tracker, IServiceScopeFactory scopes, ILogger<StationPresenceService> logger)
    {
        _tracker = tracker;
        _scopes = scopes;
        _logger = logger;
    }

    /// <summary>Segna la postazione <c>Offline</c>; restituisce vero se e' stato creato un avviso.</summary>
    public async Task<bool> GoOfflineAsync(Guid stationId, string reason, CancellationToken cancellationToken = default)
    {
        if (!_tracker.MarkOffline(stationId))
        {
            return false;
        }

        return await RecordOfflineAsync(stationId, reason, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Porta a <c>Offline</c> solo se ancora <c>Online</c> e scaduta oltre <paramref name="cutoff"/>;
    /// restituisce vero se la transizione <c>Online -> Offline</c> e' avvenuta (indipendentemente dall'avviso).</summary>
    public async Task<bool> TryGoOfflineIfStaleAsync(Guid stationId, DateTimeOffset cutoff, string reason, CancellationToken cancellationToken = default)
    {
        if (!_tracker.TryMarkOfflineIfStale(stationId, cutoff))
        {
            return false;
        }

        await RecordOfflineAsync(stationId, reason, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> RecordOfflineAsync(Guid stationId, string reason, CancellationToken cancellationToken)
    {
        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var station = await db.Stations.AsNoTracking()
                .Where(s => s.Id == stationId)
                .Select(s => new { s.Number, s.CurrentState })
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (station is null)
            {
                return false;
            }

            var raise = station.CurrentState != StationState.Off;
            if (raise)
            {
                var alerts = scope.ServiceProvider.GetRequiredService<IAlertWriter>();
                await alerts.RaiseAsync(AlertType.StationOffline, stationId, details: new { reason, state = station.CurrentState.ToString() },
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var notifier = scope.ServiceProvider.GetService<IPanelNotifier>();
                if (notifier is not null)
                {
                    await notifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
                }
            }

            AgentsLog.StationOffline(_logger, station.Number, reason, raise);
            return raise;
        }
    }
}
