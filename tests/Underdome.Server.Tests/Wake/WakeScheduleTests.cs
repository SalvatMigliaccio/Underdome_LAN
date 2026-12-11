using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;
using Underdome.Server.Wake;

namespace Underdome.Server.Tests.Wake;

// Req: WL-02, D-21, NF-06 - sveglie programmate: giorni della settimana, recupero entro ScheduleGraceMinutes,
// salto oltre la finestra con aggiornamento LastFiredAt, ora legale (29/03/2026 e 25/10/2026),
// ThenMaintenance (Offline, Online/Ready, Online/InGame) e consegna PendingCommands al Hello (criteri 6, 7, 9).
public sealed class WakeScheduleTests
{
    [Fact]
    [Trait("Req", "WL-02")]
    [Trait("Req", "NF-06")]
    public async Task Schedule_MondayToSaturday1400_FiresOnceOnMondaySkipsDuplicateAndDoesNotFireOnSunday()
    {
        var ct = TestContext.Current.CancellationToken;
        // Lunedi' 7 dicembre 2026, 14:00:10 ora di Roma (CET +01:00 -> 13:00:10 UTC).
        var monday140010 = new DateTimeOffset(2026, 12, 7, 13, 0, 10, TimeSpan.Zero);
        var time = new TimerTimeProvider(monday140010);
        var sender = new FakeWakePacketSender(time);
        await using var factory = WakeTestHost.Create(
            time,
            sender,
            settings: new Dictionary<string, string?> { ["Wake:ScheduleCheckSeconds"] = "3600" });
        _ = factory.Server;

        var stationId = await ConfigureSingleStationAsync(factory, 1, "AA-BB-CC-DD-EE-01", "192.168.1.21", StationState.Off, ct);
        var scheduleId = await InsertScheduleAsync(
            factory,
            new TimeOnly(14, 0),
            WakeDaysOfWeek.MondayToSaturday,
            thenMaintenance: false,
            stationIdsJson: $"[\"{stationId}\"]",
            ct);

        var scheduler = factory.Services.GetRequiredService<WakeScheduleService>();

        // Primo controllo: scatta una volta.
        Assert.Equal(1, await scheduler.CheckOnceAsync(ct));
        Assert.Equal(3, sender.Sent.Count);

        var firedRow = await factory.WithDbAsync(db => db.WakeSchedules.AsNoTracking().SingleAsync(w => w.Id == scheduleId, ct));
        Assert.Equal(monday140010, firedRow.LastFiredAt);

        var scheduleAudits = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.WakeScheduleFired && a.TargetId == scheduleId.ToString())
            .ToListAsync(ct));
        Assert.Single(scheduleAudits);

        // Secondo controllo 30 s dopo: non riscatta.
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(0, await scheduler.CheckOnceAsync(ct));
        Assert.Equal(3, sender.Sent.Count);
    }

    [Fact]
    [Trait("Req", "WL-02")]
    public async Task Schedule_MondayToSaturday1400_DoesNotFireOnSunday()
    {
        var ct = TestContext.Current.CancellationToken;
        // Domenica 6 dicembre 2026, 14:00:10 ora di Roma (CET +01:00 -> 13:00:10 UTC).
        // L'ultima occorrenza lun-sab e' sabato 5 dicembre alle 14:00 -> gia' oltre la finestra di 10 min.
        // Impostiamo LastFiredAt a sabato 14:01 cosi' domenica non ha nessuna nuova occorrenza da eseguire ne' saltare.
        var sunday140010 = new DateTimeOffset(2026, 12, 6, 13, 0, 10, TimeSpan.Zero);
        var saturdayFired = new DateTimeOffset(2026, 12, 5, 13, 1, 0, TimeSpan.Zero);
        var time = new TimerTimeProvider(sunday140010);
        var sender = new FakeWakePacketSender(time);
        await using var factory = WakeTestHost.Create(
            time,
            sender,
            settings: new Dictionary<string, string?> { ["Wake:ScheduleCheckSeconds"] = "3600" });
        _ = factory.Server;

        var stationId = await ConfigureSingleStationAsync(factory, 1, "AA-BB-CC-DD-EE-01", "192.168.1.21", StationState.Off, ct);
        await InsertScheduleAsync(
            factory,
            new TimeOnly(14, 0),
            WakeDaysOfWeek.MondayToSaturday,
            thenMaintenance: false,
            stationIdsJson: $"[\"{stationId}\"]",
            ct,
            lastFiredAt: saturdayFired);

        var scheduler = factory.Services.GetRequiredService<WakeScheduleService>();

        Assert.Equal(0, await scheduler.CheckOnceAsync(ct));
        Assert.Empty(sender.Sent);
    }

    [Fact]
    [Trait("Req", "WL-02")]
    public async Task Schedule_MissedByMoreThanGraceMinutes_IsSkippedAndUpdatesLastFiredAt()
    {
        var ct = TestContext.Current.CancellationToken;
        // Lunedi' 7 dicembre 2026, 14:15:00 ora di Roma (+15 min oltre 14:00, grace = 10 min).
        var monday1415 = new DateTimeOffset(2026, 12, 7, 13, 15, 0, TimeSpan.Zero);
        var time = new TimerTimeProvider(monday1415);
        var sender = new FakeWakePacketSender(time);
        await using var factory = WakeTestHost.Create(
            time,
            sender,
            settings: new Dictionary<string, string?> { ["Wake:ScheduleCheckSeconds"] = "3600" });
        _ = factory.Server;

        var stationId = await ConfigureSingleStationAsync(factory, 1, "AA-BB-CC-DD-EE-01", "192.168.1.21", StationState.Off, ct);
        var scheduleId = await InsertScheduleAsync(
            factory,
            new TimeOnly(14, 0),
            WakeDaysOfWeek.MondayToSaturday,
            thenMaintenance: false,
            stationIdsJson: $"[\"{stationId}\"]",
            ct);

        var scheduler = factory.Services.GetRequiredService<WakeScheduleService>();

        Assert.Equal(0, await scheduler.CheckOnceAsync(ct));
        Assert.Empty(sender.Sent);

        var updated = await factory.WithDbAsync(db => db.WakeSchedules.AsNoTracking().SingleAsync(w => w.Id == scheduleId, ct));
        Assert.Equal(monday1415, updated.LastFiredAt);
        Assert.Contains(factory.Logs.GetSnapshot(), r => r.Level == LogLevel.Information && r.Id.Id == 1306);

        var firedAudits = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.WakeScheduleFired)
            .ToListAsync(ct));
        Assert.Empty(firedAudits);
    }

    [Fact]
    [Trait("Req", "WL-02")]
    public async Task Schedule_MissedWithinGraceMinutes_RecoversAndFires()
    {
        var ct = TestContext.Current.CancellationToken;
        // Lunedi' 7 dicembre 2026, 14:09:00 ora di Roma (+9 min <= 10 min).
        var monday1409 = new DateTimeOffset(2026, 12, 7, 13, 9, 0, TimeSpan.Zero);
        var time = new TimerTimeProvider(monday1409);
        var sender = new FakeWakePacketSender(time);
        await using var factory = WakeTestHost.Create(
            time,
            sender,
            settings: new Dictionary<string, string?> { ["Wake:ScheduleCheckSeconds"] = "3600" });
        _ = factory.Server;

        var stationId = await ConfigureSingleStationAsync(factory, 1, "AA-BB-CC-DD-EE-01", "192.168.1.21", StationState.Off, ct);
        await InsertScheduleAsync(
            factory,
            new TimeOnly(14, 0),
            WakeDaysOfWeek.MondayToSaturday,
            thenMaintenance: false,
            stationIdsJson: $"[\"{stationId}\"]",
            ct);

        var scheduler = factory.Services.GetRequiredService<WakeScheduleService>();

        Assert.Equal(1, await scheduler.CheckOnceAsync(ct));
        Assert.Equal(3, sender.Sent.Count);
    }

    [Fact]
    [Trait("Req", "WL-02")]
    public async Task Schedule_DstSpringForward29March2026_NonExistent0230FiresAt0300()
    {
        var ct = TestContext.Current.CancellationToken;
        // 29/03/2026 in Europe/Rome: alle 02:00 CET (+01:00) si salta alle 03:00 CEST (+02:00).
        // 01:59:30 CET = 00:59:30 UTC; 03:00:05 CEST = 01:00:05 UTC.
        var beforeJump = new DateTimeOffset(2026, 3, 29, 0, 59, 30, TimeSpan.Zero);
        var previousDayFired = new DateTimeOffset(2026, 3, 28, 1, 30, 10, TimeSpan.Zero); // 28/03 02:30:10 CET
        var time = new TimerTimeProvider(beforeJump);
        var sender = new FakeWakePacketSender(time);
        await using var factory = WakeTestHost.Create(
            time,
            sender,
            settings: new Dictionary<string, string?> { ["Wake:ScheduleCheckSeconds"] = "3600" });
        _ = factory.Server;

        var stationId = await ConfigureSingleStationAsync(factory, 1, "AA-BB-CC-DD-EE-01", "192.168.1.21", StationState.Off, ct);
        await InsertScheduleAsync(
            factory,
            new TimeOnly(2, 30),
            WakeDaysOfWeek.All,
            thenMaintenance: false,
            stationIdsJson: $"[\"{stationId}\"]",
            ct,
            lastFiredAt: previousDayFired);

        var scheduler = factory.Services.GetRequiredService<WakeScheduleService>();

        // 01:59:30 CET: non e' ancora scattata.
        Assert.Equal(0, await scheduler.CheckOnceAsync(ct));
        Assert.Empty(sender.Sent);

        // +35 s -> 03:00:05 CEST (01:00:05 UTC): primo minuto valido successivo (03:00) -> scatta!
        time.Advance(TimeSpan.FromSeconds(35));
        Assert.Equal(1, await scheduler.CheckOnceAsync(ct));
        Assert.Equal(3, sender.Sent.Count);

        // Un altro controllo 30 s dopo: non riscatta.
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(0, await scheduler.CheckOnceAsync(ct));
        Assert.Equal(3, sender.Sent.Count);
    }

    [Fact]
    [Trait("Req", "WL-02")]
    public async Task Schedule_DstFallBack25October2026_Ambiguous0230FiresOnlyOnceOnFirstOccurrence()
    {
        var ct = TestContext.Current.CancellationToken;
        // 25/10/2026 in Europe/Rome: 02:30 esiste due volte:
        // 1a occorrenza: 02:30:10 CEST (+02:00) = 00:30:10 UTC
        // 2a occorrenza: 02:30:10 CET  (+01:00) = 01:30:10 UTC
        var firstOccurrence = new DateTimeOffset(2026, 10, 25, 0, 30, 10, TimeSpan.Zero);
        var previousDayFired = new DateTimeOffset(2026, 10, 24, 0, 30, 10, TimeSpan.Zero);
        var time = new TimerTimeProvider(firstOccurrence);
        var sender = new FakeWakePacketSender(time);
        await using var factory = WakeTestHost.Create(
            time,
            sender,
            settings: new Dictionary<string, string?> { ["Wake:ScheduleCheckSeconds"] = "3600" });
        _ = factory.Server;

        var stationId = await ConfigureSingleStationAsync(factory, 1, "AA-BB-CC-DD-EE-01", "192.168.1.21", StationState.Off, ct);
        await InsertScheduleAsync(
            factory,
            new TimeOnly(2, 30),
            WakeDaysOfWeek.All,
            thenMaintenance: false,
            stationIdsJson: $"[\"{stationId}\"]",
            ct,
            lastFiredAt: previousDayFired);

        var scheduler = factory.Services.GetRequiredService<WakeScheduleService>();

        // Prima occorrenza (02:30:10 +02:00): scatta una volta.
        Assert.Equal(1, await scheduler.CheckOnceAsync(ct));
        Assert.Equal(3, sender.Sent.Count);

        // +1 ora -> seconda occorrenza (02:30:10 +01:00): NON deve scattare di nuovo.
        time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await scheduler.CheckOnceAsync(ct));
        Assert.Equal(3, sender.Sent.Count);
    }

    [Fact]
    [Trait("Req", "D-21")]
    [Trait("Req", "WL-02")]
    [Trait("Req", "NF-06")]
    public async Task Schedule_WithThenMaintenance_IssuesEnterMaintenanceForOfflineAndReadySkipsInGameAndDeliversOnHello()
    {
        var ct = TestContext.Current.CancellationToken;
        // Lunedi' 7 dicembre 2026, 14:00:10 ora di Roma (13:00:10 UTC).
        var monday140010 = new DateTimeOffset(2026, 12, 7, 13, 0, 10, TimeSpan.Zero);
        var time = new TimerTimeProvider(monday140010);
        var sender = new FakeWakePacketSender(time);
        await using var factory = WakeTestHost.Create(
            time,
            sender,
            settings: new Dictionary<string, string?> { ["Wake:ScheduleCheckSeconds"] = "3600" });

        // Postazione 1: Offline/Off arruolata (cosi' FakeAgent puo' fare Hello dopo la sveglia).
        var enrolled1 = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01", "192.168.1.21");
        // Postazione 2: Offline/Off con MAC.
        var station2Id = await ConfigureSingleStationAsync(factory, 2, "AA-BB-CC-DD-EE-02", "192.168.1.22", StationState.Off, ct);
        // Postazione 3: Online e Ready con agente reale collegato -> solo EnterMaintenance (nessun WoL).
        var enrolled3 = await FakeAgent.EnrollAsync(factory, 3, "AA-BB-CC-DD-EE-03", "192.168.1.23");
        // Postazione 4: Online e InGame -> niente WoL e niente EnterMaintenance (Q31).
        var station4Id = await ConfigureSingleStationAsync(factory, 4, "AA-BB-CC-DD-EE-04", "192.168.1.24", StationState.InGame, ct);

        await factory.WithDbAsync(async db =>
        {
            var s1 = await db.Stations.SingleAsync(s => s.Id == enrolled1.StationId, ct);
            s1.CurrentState = StationState.Off;
            var s3 = await db.Stations.SingleAsync(s => s.Id == enrolled3.StationId, ct);
            s3.CurrentState = StationState.Ready;
            await db.SaveChangesAsync(ct);
            return 0;
        });

        await using var agent3 = await FakeAgent.ConnectAsync(factory, enrolled3.Token, "192.168.1.23");
        await agent3.HelloAsync("AA-BB-CC-DD-EE-03", localState: StationState.Ready);

        var tracker = factory.Services.GetRequiredService<StationPresenceTracker>();
        tracker.MarkOnline(station4Id, monday140010);

        await InsertScheduleAsync(
            factory,
            new TimeOnly(14, 0),
            WakeDaysOfWeek.MondayToSaturday,
            thenMaintenance: true,
            stationIdsJson: $"[\"{enrolled1.StationId}\",\"{station2Id}\",\"{enrolled3.StationId}\",\"{station4Id}\"]",
            ct);

        var scheduler = factory.Services.GetRequiredService<WakeScheduleService>();

        Assert.Equal(1, await scheduler.CheckOnceAsync(ct));

        // WoL inviato solo per postazioni 1 e 2 (2 x 3 = 6 pacchetti).
        Assert.Equal(6, sender.Sent.Count);
        Assert.Equal(ConnectivityState.WakingUp, tracker.Get(enrolled1.StationId).Connectivity);
        Assert.Equal(ConnectivityState.WakingUp, tracker.Get(station2Id).Connectivity);

        // EnterMaintenance Pending per le offline (1, 2), consegnato subito a quella Online/Ready (3), niente per InGame (4).
        var commands = await factory.WithDbAsync(db => db.Commands.AsNoTracking()
            .Where(c => c.Type == CommandType.EnterMaintenance)
            .ToListAsync(ct));
        Assert.Equal(3, commands.Count);
        Assert.Equal(CommandStatus.Pending, Assert.Single(commands, c => c.StationId == enrolled1.StationId).Status);
        Assert.Equal(CommandStatus.Pending, Assert.Single(commands, c => c.StationId == station2Id).Status);
        Assert.Equal(CommandStatus.Delivered, Assert.Single(commands, c => c.StationId == enrolled3.StationId).Status);
        Assert.DoesNotContain(commands, c => c.StationId == station4Id);

        await TimerTimeProvider.WaitUntilAsync(() => !agent3.Commands.IsEmpty, "agente 3 riceve EnterMaintenance");
        Assert.True(agent3.Commands.TryDequeue(out var cmd3));
        Assert.Equal(CommandType.EnterMaintenance, cmd3.Type);

        // L'agente della postazione 1 si accende e invia Hello: riceve EnterMaintenance in PendingCommands e registra WakeSucceeded.
        time.Advance(TimeSpan.FromSeconds(45));
        await using var agent1 = await FakeAgent.ConnectAsync(factory, enrolled1.Token, "192.168.1.21");
        var hello = await agent1.HelloAsync("AA-BB-CC-DD-EE-01", localState: StationState.Booting);

        var pending = Assert.Single(hello.PendingCommands);
        Assert.Equal(CommandType.EnterMaintenance, pending.Type);

        var actions = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking().Select(a => a.Action).ToListAsync(ct));
        Assert.Contains(AuditActions.WakeScheduleFired, actions);
        Assert.Contains(AuditActions.WakeSent, actions);
        Assert.Contains(AuditActions.WakeSucceeded, actions);
    }

    private static async Task<Guid> ConfigureSingleStationAsync(
        UnderdomeServerFactory factory,
        int number,
        string mac,
        string ip,
        StationState state,
        CancellationToken ct)
        => await factory.WithDbAsync(async db =>
        {
            var s = await db.Stations.SingleAsync(x => x.Number == number, ct);
            s.MacAddress = mac;
            s.LastIp = ip;
            s.CurrentState = state;
            s.IsEnabled = true;
            await db.SaveChangesAsync(ct);
            return s.Id;
        });

    private static async Task<Guid> InsertScheduleAsync(
        UnderdomeServerFactory factory,
        TimeOnly localTime,
        WakeDaysOfWeek days,
        bool thenMaintenance,
        string stationIdsJson,
        CancellationToken ct,
        DateTimeOffset? lastFiredAt = null)
        => await factory.WithDbAsync(async db =>
        {
            var schedule = new WakeSchedule
            {
                Id = Guid.CreateVersion7(),
                StationIdsJson = stationIdsJson,
                LocalTime = localTime,
                DaysOfWeek = days.ToMask(),
                IsEnabled = true,
                ThenMaintenance = thenMaintenance,
                LastFiredAt = lastFiredAt,
            };
            db.WakeSchedules.Add(schedule);
            await db.SaveChangesAsync(ct);
            return schedule.Id;
        });
}
