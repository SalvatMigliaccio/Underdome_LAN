using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Commands;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Time;

namespace Underdome.Server.Wake;

/// <summary>
/// Ogni <c>Wake:ScheduleCheckSeconds</c> valuta le sveglie abilitate in <c>WakeSchedules</c> secondo il fuso
/// orario della sala (<see cref="ServerTimeZone"/>, Q31, WL-02, D-21). Attende <c>ApplicationStarted</c>.
/// </summary>
// Req: WL-02, D-21, NF-06, NF-09
public sealed class WakeScheduleService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly StationPresenceTracker _presence;
    private readonly ServerTimeZone _timeZone;
    private readonly IOptions<WakeOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<WakeScheduleService> _logger;

    public WakeScheduleService(
        IServiceScopeFactory scopes,
        IHostApplicationLifetime lifetime,
        StationPresenceTracker presence,
        ServerTimeZone timeZone,
        IOptions<WakeOptions> options,
        TimeProvider time,
        ILogger<WakeScheduleService> logger)
    {
        _scopes = scopes;
        _lifetime = lifetime;
        _presence = presence;
        _timeZone = timeZone;
        _options = options;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await WaitForApplicationStartedAsync(stoppingToken).ConfigureAwait(false);

            var interval = TimeSpan.FromSeconds(_options.Value.ScheduleCheckSeconds);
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
                    WakeLog.ScheduleCheckFailed(_logger, ex);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // arresto del servizio
        }
    }

    /// <summary>Calcola l'ultima occorrenza UTC prevista minore o uguale a <paramref name="nowUtc"/>
    /// per una sveglia (Q31: ora legale gestita tramite <see cref="ServerTimeZone.ToUtc(DateTime)"/>).</summary>
    public static DateTimeOffset? GetLastScheduledOccurrenceUtc(
        TimeOnly localTime,
        int daysOfWeekMask,
        DateTimeOffset nowUtc,
        ServerTimeZone timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        if ((daysOfWeekMask & (int)WakeDaysOfWeek.All) == 0)
        {
            return null;
        }

        var nowLocal = timeZone.ToLocal(nowUtc);
        var today = DateOnly.FromDateTime(nowLocal.DateTime);

        // 8 giorni (oggi fino a 7 giorni fa) coprono sempre l'ultima occorrenza della settimana.
        for (var offset = 0; offset <= 7; offset++)
        {
            var date = today.AddDays(-offset);
            if (!WakeDaysOfWeekExtensions.Includes(daysOfWeekMask, date.DayOfWeek))
            {
                continue;
            }

            var occurrenceUtc = timeZone.ToUtc(date.ToDateTime(localTime));
            if (occurrenceUtc <= nowUtc)
            {
                return occurrenceUtc;
            }
        }

        return null;
    }

    /// <summary>Un giro di verifica delle sveglie abilitate; restituisce il numero di sveglie eseguite.</summary>
    public async Task<int> CheckOnceAsync(CancellationToken cancellationToken = default)
    {
        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var wakeService = scope.ServiceProvider.GetRequiredService<IWakeService>();
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();

            var schedules = await db.WakeSchedules
                .Where(w => w.IsEnabled)
                .OrderBy(w => w.Id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            if (schedules.Count == 0)
            {
                return 0;
            }

            var graceMinutes = _options.Value.ScheduleGraceMinutes;
            var grace = TimeSpan.FromMinutes(graceMinutes);
            var delay = TimeSpan.FromMilliseconds(_options.Value.RepeatDelayMilliseconds);
            var firedCount = 0;

            foreach (var schedule in schedules)
            {
                var now = _time.GetUtcNow();
                var occurrence = GetLastScheduledOccurrenceUtc(schedule.LocalTime, schedule.DaysOfWeek, now, _timeZone);
                if (occurrence is not { } occurrenceUtc)
                {
                    continue;
                }

                if (schedule.LastFiredAt is { } lastFired && lastFired >= occurrenceUtc)
                {
                    continue;
                }

                var age = now - occurrenceUtc;
                if (age > grace)
                {
                    schedule.LastFiredAt = now;
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    var delayMinutes = (int)Math.Floor(age.TotalMinutes);
                    WakeLog.ScheduleSkipped(_logger, schedule.Id, occurrenceUtc, delayMinutes, graceMinutes);
                    continue;
                }

                if (!TryParseStationIds(schedule.StationIdsJson, out var requestedIds))
                {
                    WakeLog.ScheduleInvalidStations(_logger, schedule.Id);
                    schedule.LastFiredAt = now;
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }

                await ExecuteScheduleAsync(
                    db,
                    wakeService,
                    commands,
                    schedule,
                    occurrenceUtc,
                    requestedIds,
                    delay,
                    cancellationToken).ConfigureAwait(false);
                firedCount++;
            }

            return firedCount;
        }
    }

    private async Task ExecuteScheduleAsync(
        UnderdomeDbContext db,
        IWakeService wakeService,
        ICommandService commands,
        WakeSchedule schedule,
        DateTimeOffset occurrenceUtc,
        IReadOnlyList<Guid>? requestedIds,
        TimeSpan interStationDelay,
        CancellationToken cancellationToken)
    {
        var query = db.Stations.AsNoTracking().Where(s => s.IsEnabled);
        if (requestedIds is { Count: > 0 })
        {
            query = query.Where(s => requestedIds.Contains(s.Id));
        }

        var stations = await query
            .OrderBy(s => s.Number)
            .Select(s => new { s.Id, s.Number, s.CurrentState })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var openSessionStationIds = await db.Sessions.AsNoTracking()
            .Where(s => s.Status == SessionStatus.Open)
            .Select(s => s.StationId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var hasOpenSession = openSessionStationIds.ToHashSet();

        var wokenStationIds = new List<Guid>();
        var maintenanceTargetIds = new List<(Guid StationId, bool DispatchImmediately)>();
        var sentAtLeastOne = false;

        foreach (var station in stations)
        {
            var isOnline = _presence.Get(station.Id).Connectivity == ConnectivityState.Online;
            var sessionActive = hasOpenSession.Contains(station.Id) || IsSessionActiveState(station.CurrentState);

            if (schedule.ThenMaintenance)
            {
                // Q31: con una sessione aperta non si fa nulla (il cliente non viene interrotto).
                if (sessionActive)
                {
                    continue;
                }

                if (isOnline)
                {
                    // Q31: gia' Online e Ready -> solo EnterMaintenance (nessun WoL).
                    if (station.CurrentState == StationState.Ready)
                    {
                        maintenanceTargetIds.Add((station.Id, DispatchImmediately: true));
                    }

                    continue;
                }

                if (sentAtLeastOne && interStationDelay > TimeSpan.Zero)
                {
                    await Task.Delay(interStationDelay, _time, cancellationToken).ConfigureAwait(false);
                }

                var wakeResult = await wakeService.WakeAsync(station.Id, Actor.System, cancellationToken).ConfigureAwait(false);
                if (wakeResult.IsSent)
                {
                    sentAtLeastOne = true;
                    wokenStationIds.Add(station.Id);
                    maintenanceTargetIds.Add((station.Id, DispatchImmediately: false));
                }
            }
            else
            {
                if (isOnline)
                {
                    continue;
                }

                if (sentAtLeastOne && interStationDelay > TimeSpan.Zero)
                {
                    await Task.Delay(interStationDelay, _time, cancellationToken).ConfigureAwait(false);
                }

                var wakeResult = await wakeService.WakeAsync(station.Id, Actor.System, cancellationToken).ConfigureAwait(false);
                if (wakeResult.IsSent)
                {
                    sentAtLeastOne = true;
                    wokenStationIds.Add(station.Id);
                }
            }
        }

        // LastFiredAt, eventuali comandi EnterMaintenance e AuditEntry WakeScheduleFired nella stessa transazione (par. 5.3).
        var firedAt = _time.GetUtcNow();
        var issuedMaintenanceCommands = new List<(Guid CommandId, bool DispatchImmediately)>();

        await using (var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            foreach (var (stationId, dispatchImmediately) in maintenanceTargetIds)
            {
                var issued = await commands.IssueAsync(
                    stationId,
                    CommandType.EnterMaintenance,
                    payload: null,
                    Actor.System,
                    cancellationToken).ConfigureAwait(false);
                if (issued.IsIssued && issued.CommandId is { } commandId)
                {
                    issuedMaintenanceCommands.Add((commandId, dispatchImmediately));
                }
            }

            schedule.LastFiredAt = firedAt;
            db.AuditEntries.Add(new AuditEntry
            {
                Id = Guid.CreateVersion7(firedAt),
                OccurredAt = firedAt,
                ActorType = ActorType.System,
                ActorId = null,
                Action = AuditActions.WakeScheduleFired,
                TargetType = "WakeSchedule",
                TargetId = schedule.Id.ToString(),
                DetailsJson = JsonDefaults.Serialize(new
                {
                    scheduleId = schedule.Id,
                    occurrenceUtc,
                    thenMaintenance = schedule.ThenMaintenance,
                    wokenStationIds,
                    maintenanceCommandIds = issuedMaintenanceCommands.Select(static c => c.CommandId).ToArray(),
                }),
            });

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (var (commandId, dispatchImmediately) in issuedMaintenanceCommands)
        {
            if (dispatchImmediately)
            {
                await commands.TryDispatchAsync(commandId, cancellationToken).ConfigureAwait(false);
            }
        }

        WakeLog.ScheduleFired(_logger, schedule.Id, occurrenceUtc, wokenStationIds.Count, issuedMaintenanceCommands.Count, schedule.ThenMaintenance);
    }

    private static bool IsSessionActiveState(StationState state) => state is
        StationState.SessionOpen
        or StationState.InGame
        or StationState.Closing;

    private static bool TryParseStationIds(string? json, out IReadOnlyList<Guid>? ids)
    {
        ids = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            return true;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<List<Guid>>(json, JsonDefaults.Options);
            ids = parsed is { Count: > 0 } ? parsed : null;
            return true;
        }
        catch (JsonException)
        {
            return false;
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
