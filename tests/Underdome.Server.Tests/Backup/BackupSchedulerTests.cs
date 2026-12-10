using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Underdome.Server.Backup;
using Underdome.Server.Persistence;
using Underdome.Server.Tests.Support;
using Underdome.Server.Time;

namespace Underdome.Server.Tests.Backup;

// Req: SV-03 - un backup al giorno all'orario di Roma; recupero all'avvio dopo StartupDelaySeconds se
// l'ultimo riuscito ha piu' di CatchUpAfterHours (criterio 1). Orologio finto: nessuna attesa reale.
public sealed class BackupSchedulerTests
{
    // 10/12/2026 04:59:30 a Roma (UTC+1).
    private static readonly DateTimeOffset RomeFourFiftyNine = new(2026, 12, 10, 3, 59, 30, TimeSpan.Zero);

    [Fact]
    [Trait("Req", "SV-03")]
    public async Task Scheduler_At0500Rome_RunsExactlyOneBackup()
    {
        var time = new TimerTimeProvider(RomeFourFiftyNine);
        var runner = new RecordingRunner(time) { LastSucceeded = RomeFourFiftyNine - TimeSpan.FromHours(2) };
        using var scheduler = CreateScheduler(runner, time);

        await scheduler.StartAsync(TestContext.Current.CancellationToken);
        await TimerTimeProvider.WaitUntilAsync(() => time.PendingTimers == 1, "attesa delle 05:00");
        Assert.Empty(runner.Runs);

        time.Advance(TimeSpan.FromSeconds(35)); // 05:00:05
        await TimerTimeProvider.WaitUntilAsync(() => runner.Runs.Count == 1 && time.PendingTimers == 1, "backup delle 05:00");

        // Un minuto dopo nessun secondo backup: il prossimo e' domani.
        time.Advance(TimeSpan.FromMinutes(1));
        await TimerTimeProvider.WaitUntilAsync(() => time.PendingTimers == 1, "attesa di domani");

        var run = Assert.Single(runner.Runs);
        Assert.Equal(BackupTrigger.Scheduled, run.Trigger);
        Assert.InRange(run.At, RomeFourFiftyNine.AddSeconds(30), RomeFourFiftyNine.AddSeconds(35));
        await scheduler.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public async Task Scheduler_LastSuccess25HoursAgo_CatchesUpAfterStartupDelay()
    {
        var start = new DateTimeOffset(2026, 12, 10, 11, 0, 0, TimeSpan.Zero); // 12:00 a Roma
        var time = new TimerTimeProvider(start);
        var runner = new RecordingRunner(time) { LastSucceeded = start - TimeSpan.FromHours(25) };
        using var scheduler = CreateScheduler(runner, time);

        await scheduler.StartAsync(TestContext.Current.CancellationToken);
        await TimerTimeProvider.WaitUntilAsync(() => time.PendingTimers == 1, "attesa iniziale");

        time.Advance(TimeSpan.FromSeconds(60));
        await TimerTimeProvider.WaitUntilAsync(() => time.PendingTimers == 1, "attesa iniziale (secondo passo)");
        time.Advance(TimeSpan.FromSeconds(59));
        await TimerTimeProvider.WaitUntilAsync(() => time.PendingTimers == 1, "attesa iniziale (fine)");
        Assert.Empty(runner.Runs); // 119 s: ancora niente

        time.Advance(TimeSpan.FromSeconds(1)); // 120 s
        await TimerTimeProvider.WaitUntilAsync(() => runner.Runs.Count == 1 && time.PendingTimers == 1, "recupero");

        var run = Assert.Single(runner.Runs);
        Assert.Equal(BackupTrigger.CatchUp, run.Trigger);
        Assert.Equal(start.AddSeconds(120), run.At);
        await scheduler.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public async Task Scheduler_NoBackupEver_CatchesUp()
    {
        var start = new DateTimeOffset(2026, 12, 10, 11, 0, 0, TimeSpan.Zero);
        var time = new TimerTimeProvider(start);
        var runner = new RecordingRunner(time) { LastSucceeded = null };
        using var scheduler = CreateScheduler(runner, time, startupDelaySeconds: 30);

        await scheduler.StartAsync(TestContext.Current.CancellationToken);
        await TimerTimeProvider.WaitUntilAsync(() => time.PendingTimers == 1, "attesa iniziale");
        time.Advance(TimeSpan.FromSeconds(30));
        await TimerTimeProvider.WaitUntilAsync(() => runner.Runs.Count == 1, "recupero");

        Assert.Equal(BackupTrigger.CatchUp, Assert.Single(runner.Runs).Trigger);
        await scheduler.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public async Task Scheduler_LastSuccess2HoursAgo_NoCatchUp()
    {
        var start = new DateTimeOffset(2026, 12, 10, 11, 0, 0, TimeSpan.Zero);
        var time = new TimerTimeProvider(start);
        var runner = new RecordingRunner(time) { LastSucceeded = start - TimeSpan.FromHours(2) };
        using var scheduler = CreateScheduler(runner, time);

        await scheduler.StartAsync(TestContext.Current.CancellationToken);
        for (var i = 0; i < 3; i++)
        {
            await TimerTimeProvider.WaitUntilAsync(() => time.PendingTimers == 1, "attesa");
            time.Advance(TimeSpan.FromMinutes(1));
        }

        await TimerTimeProvider.WaitUntilAsync(() => time.PendingTimers == 1, "attesa");
        Assert.Empty(runner.Runs);
        await scheduler.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public async Task Scheduler_Stop_CancelsWaitWithoutBackup()
    {
        var time = new TimerTimeProvider(RomeFourFiftyNine);
        var runner = new RecordingRunner(time) { LastSucceeded = RomeFourFiftyNine };
        using var scheduler = CreateScheduler(runner, time);

        await scheduler.StartAsync(TestContext.Current.CancellationToken);
        await TimerTimeProvider.WaitUntilAsync(() => time.PendingTimers == 1, "attesa");
        await scheduler.StopAsync(TestContext.Current.CancellationToken);

        Assert.Empty(runner.Runs);
        Assert.Equal(0, time.PendingTimers);
    }

    private static BackupScheduler CreateScheduler(IBackupRunner runner, TimeProvider time, int startupDelaySeconds = 120)
        => new(
            runner,
            new StartedLifetime(),
            Options.Create(new BackupOptions
            {
                LocalDirectory = "backups",
                DailyAtLocalTime = "05:00",
                RetentionDays = 30,
                LocalRetentionDays = 7,
                PreMigrationRetentionDays = 90,
                CatchUpAfterHours = 24,
                StartupDelaySeconds = startupDelaySeconds,
            }),
            new ServerTimeZone(Options.Create(new ServerOptions { TimeZone = "Europe/Rome" })),
            time,
            NullLogger<BackupScheduler>.Instance);

    /// <summary>Host gia' avviato.</summary>
    private sealed class StartedLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => new(canceled: true);

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication()
        {
        }
    }

    private sealed class RecordingRunner : IBackupRunner
    {
        private readonly TimeProvider _time;

        public RecordingRunner(TimeProvider time)
        {
            _time = time;
        }

        public DateTimeOffset? LastSucceeded { get; init; }

        public ConcurrentQueue<(BackupTrigger Trigger, DateTimeOffset At)> Runs { get; } = new();

        public Task<BackupOutcome> RunAsync(BackupTrigger trigger, CancellationToken cancellationToken)
        {
            Runs.Enqueue((trigger, _time.GetUtcNow()));
            return Task.FromResult(new BackupOutcome(true, "underdome-test.db", true, 1, BackupDestinationStatus.NotConfigured, null, 0));
        }

        public Task<DateTimeOffset?> GetLastSucceededAtAsync(CancellationToken cancellationToken) => Task.FromResult(LastSucceeded);
    }
}
