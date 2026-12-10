using Microsoft.Extensions.Options;
using Underdome.Server.Persistence;
using Underdome.Server.Time;

namespace Underdome.Server.Backup;

/// <summary>
/// Pianificazione del backup (piano 015, par. 5.2): all'avvio, se l'ultimo backup riuscito e' piu' vecchio
/// di <c>Backup:CatchUpAfterHours</c> (o non c'e'), un recupero dopo <c>Backup:StartupDelaySeconds</c>;
/// poi uno al giorno alle <c>Backup:DailyAtLocalTime</c> nell'ora della sala. Orari solo dal
/// <see cref="TimeProvider"/>; le attese sono a passi brevi, cosi' un cambio d'ora del sistema o una
/// sospensione del tablet non spostano il backup.
/// </summary>
// Req: SV-03, NF-09
public sealed class BackupScheduler : BackgroundService
{
    /// <summary>Passo massimo di attesa: dopo ogni passo l'ora si rilegge dall'orologio.</summary>
    private static readonly TimeSpan MaxWaitStep = TimeSpan.FromMinutes(1);

    private readonly IBackupRunner _runner;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly IOptions<BackupOptions> _options;
    private readonly ServerTimeZone _zone;
    private readonly TimeProvider _time;
    private readonly ILogger<BackupScheduler> _logger;

    public BackupScheduler(
        IBackupRunner runner,
        IHostApplicationLifetime lifetime,
        IOptions<BackupOptions> options,
        ServerTimeZone zone,
        TimeProvider time,
        ILogger<BackupScheduler> logger)
    {
        _runner = runner;
        _lifetime = lifetime;
        _options = options;
        _zone = zone;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = _options.Value;
        if (!BackupOptionsValidator.TryParseDailyAt(options.DailyAtLocalTime, out var dailyAt))
        {
            // Non succede: le opzioni sono validate all'avvio (codice 3).
            throw new OptionsValidationException(nameof(BackupOptions), typeof(BackupOptions), ["Backup:DailyAtLocalTime non valido."]);
        }

        try
        {
            // Il database si legge solo ad avvio completato: se l'avvio fallisce (porta occupata, ...) la
            // pianificazione non apre connessioni (problema aperto del pool SQLite, piano 008).
            await WaitForApplicationStartedAsync(stoppingToken).ConfigureAwait(false);

            var last = await LastSucceededAtAsync(stoppingToken).ConfigureAwait(false);
            if (BackupSchedule.NeedsCatchUp(_time.GetUtcNow(), last, TimeSpan.FromHours(options.CatchUpAfterHours)))
            {
                BackupLog.CatchUpScheduled(_logger, last, options.StartupDelaySeconds);
                await DelayUntilAsync(_time.GetUtcNow() + TimeSpan.FromSeconds(options.StartupDelaySeconds), stoppingToken)
                    .ConfigureAwait(false);
                await RunAsync(BackupTrigger.CatchUp, stoppingToken).ConfigureAwait(false);
            }

            var after = _time.GetUtcNow();
            while (!stoppingToken.IsCancellationRequested)
            {
                var next = BackupSchedule.NextOccurrence(after, dailyAt, _zone.Zone);
                var nextLocal = _zone.ToLocal(next);
                BackupLog.NextScheduled(_logger, nextLocal);
                await DelayUntilAsync(next, stoppingToken).ConfigureAwait(false);
                await RunAsync(BackupTrigger.Scheduled, stoppingToken).ConfigureAwait(false);

                // Il prossimo e' strettamente dopo questo orario: una volta al giorno, anche con l'ora doppia.
                after = next;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // arresto del servizio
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

    private async Task<DateTimeOffset?> LastSucceededAtAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _runner.GetLastSucceededAtAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Registro non leggibile: meglio un backup in piu' che uno in meno.
            BackupLog.SchedulerFailed(_logger, ex);
            return null;
        }
    }

    private async Task RunAsync(BackupTrigger trigger, CancellationToken cancellationToken)
    {
        try
        {
            await _runner.RunAsync(trigger, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Il runner registra gia' i propri errori: qui solo quelli imprevisti; la pianificazione continua.
            BackupLog.SchedulerFailed(_logger, ex);
        }
    }

    private async Task DelayUntilAsync(DateTimeOffset dueUtc, CancellationToken cancellationToken)
    {
        while (true)
        {
            var remaining = dueUtc - _time.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
            {
                return;
            }

            await Task.Delay(remaining < MaxWaitStep ? remaining : MaxWaitStep, _time, cancellationToken).ConfigureAwait(false);
        }
    }
}
