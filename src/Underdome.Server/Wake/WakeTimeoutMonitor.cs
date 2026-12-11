using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Wake;

/// <summary>
/// Ogni <c>Wake:MonitorIntervalSeconds</c> verifica le postazioni in <c>WakingUp</c> oltre la scadenza
/// (<c>Wake.TimeoutSeconds</c>): le riporta a <c>Offline</c>, crea l'avviso <c>WakeFailed</c> (WL-03)
/// e registra <c>WakeFailed</c> nel registro (NF-06). Attende <c>ApplicationStarted</c>.
/// </summary>
// Req: WL-03, NF-06, NF-09
public sealed class WakeTimeoutMonitor : BackgroundService
{
    private readonly StationPresenceTracker _presence;
    private readonly IServiceScopeFactory _scopes;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly IOptions<WakeOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<WakeTimeoutMonitor> _logger;

    public WakeTimeoutMonitor(
        StationPresenceTracker presence,
        IServiceScopeFactory scopes,
        IHostApplicationLifetime lifetime,
        IOptions<WakeOptions> options,
        TimeProvider time,
        ILogger<WakeTimeoutMonitor> logger)
    {
        _presence = presence;
        _scopes = scopes;
        _lifetime = lifetime;
        _options = options;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await WaitForApplicationStartedAsync(stoppingToken).ConfigureAwait(false);

            var interval = TimeSpan.FromSeconds(_options.Value.MonitorIntervalSeconds);
            using var timer = new PeriodicTimer(interval, _time);
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await CheckOnceAsync(stoppingToken).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // Il controllo periodico non deve fermare il servizio: errore registrato, si riprova al giro dopo.
                catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    WakeLog.TimeoutMonitorFailed(_logger, ex);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // arresto del servizio
        }
    }

    /// <summary>Un giro di verifica delle accensioni scadute; restituisce il numero di postazioni passate a <c>Offline</c>.</summary>
    public async Task<int> CheckOnceAsync(CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow();
        var expiredCount = 0;

        foreach (var (stationId, presence) in _presence.Snapshot())
        {
            if (presence.Connectivity != ConnectivityState.WakingUp
                || presence.WakeExpiresAt is not { } expiresAt
                || expiresAt > now)
            {
                continue;
            }

            if (!_presence.TryExpireWake(stationId, now, out var startedAt))
            {
                continue;
            }

            await RecordWakeFailedAsync(stationId, startedAt, now, cancellationToken).ConfigureAwait(false);
            expiredCount++;
        }

        return expiredCount;
    }

    private async Task RecordWakeFailedAsync(
        Guid stationId,
        DateTimeOffset? startedAt,
        DateTimeOffset expiredAt,
        CancellationToken cancellationToken)
    {
        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var station = await db.Stations.AsNoTracking()
                .Where(s => s.Id == stationId)
                .Select(s => new { s.Number })
                .SingleOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (station is null)
            {
                return;
            }

            var alerts = scope.ServiceProvider.GetRequiredService<IAlertWriter>();
            var audit = scope.ServiceProvider.GetRequiredService<IAuditWriter>();

            var details = new
            {
                stationNumber = station.Number,
                wakeStartedAt = startedAt,
                expiredAt,
                reason = "timeout",
            };

            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var alertId = await alerts.RaiseAsync(AlertType.WakeFailed, stationId, details: details, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            await audit.WriteAsync(Actor.System, AuditActions.WakeFailed, "Station", stationId.ToString(), details, cancellationToken)
                .ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            var notifier = scope.ServiceProvider.GetService<IPanelNotifier>();
            if (notifier is not null)
            {
                var alert = await db.Alerts.AsNoTracking()
                    .SingleOrDefaultAsync(a => a.Id == alertId, cancellationToken)
                    .ConfigureAwait(false);
                if (alert is not null)
                {
                    await notifier.NotifyAlertRaisedAsync(
                        new AlertView(alert.Id, alert.Type, alert.StationId, station.Number, alert.SessionId, alert.CreatedAt, null, null, alert.DetailsJson),
                        cancellationToken).ConfigureAwait(false);
                }

                await notifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
            }

            WakeLog.WakeTimedOut(_logger, station.Number);
        }
    }

    private async Task WaitForApplicationStartedAsync(CancellationToken cancellationToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (_lifetime.ApplicationStarted.Register(() => started.TrySetResult()))
        using (cancellationToken.Register(() => started.TrySetCanceled(cancellationToken)))
        {
            await started.Task.ConfigureAwait(false);
        }
    }
}
