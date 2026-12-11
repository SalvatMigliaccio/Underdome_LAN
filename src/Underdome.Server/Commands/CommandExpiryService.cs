using Microsoft.Extensions.Options;

namespace Underdome.Server.Commands;

/// <summary>
/// Ogni <c>Commands:SweepIntervalSeconds</c> contrassegna come <c>Expired</c> i comandi <c>Pending</c>/<c>Delivered</c>
/// scaduti (piano 011, par. 5.4). Attende <c>ApplicationStarted</c> cosi' non apre connessioni su avvio fallito.
/// </summary>
// Req: AG-03, NF-06, NF-09
public sealed class CommandExpiryService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly IOptions<CommandOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<CommandExpiryService> _logger;

    public CommandExpiryService(
        IServiceScopeFactory scopes,
        IHostApplicationLifetime lifetime,
        IOptions<CommandOptions> options,
        TimeProvider time,
        ILogger<CommandExpiryService> logger)
    {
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

            var interval = TimeSpan.FromSeconds(_options.Value.SweepIntervalSeconds);
            using var timer = new PeriodicTimer(interval, _time);
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await SweepOnceAsync(stoppingToken).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // Il controllo periodico non deve fermare il servizio: errore registrato, si riprova al giro dopo.
                catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    CommandsLog.ExpirySweepFailed(_logger, ex);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // arresto del servizio
        }
    }

    /// <summary>Un giro di verifica delle scadenze; restituisce il numero di comandi scaduti.</summary>
    public async Task<int> SweepOnceAsync(CancellationToken cancellationToken = default)
    {
        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
            return await commands.ExpireDueAsync(cancellationToken).ConfigureAwait(false);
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
