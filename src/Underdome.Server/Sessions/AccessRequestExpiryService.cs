using Microsoft.Extensions.Options;

namespace Underdome.Server.Sessions;

/// <summary>
/// Ogni <c>AccessRequests:SweepIntervalSeconds</c> fa scadere le richieste di accesso <c>Pending</c>
/// oltre <c>ExpiresAt</c> (piano 012, par. 5.1; CV-03). Attende <c>ApplicationStarted</c> cosi' non apre
/// connessioni al database su avvio fallito.
/// </summary>
// Req: CV-03, NF-06, NF-09
public sealed class AccessRequestExpiryService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly IOptions<SessionOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<AccessRequestExpiryService> _logger;

    public AccessRequestExpiryService(
        IServiceScopeFactory scopes,
        IHostApplicationLifetime lifetime,
        IOptions<SessionOptions> options,
        TimeProvider time,
        ILogger<AccessRequestExpiryService> logger)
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
                    SessionsLog.AccessRequestExpirySweepFailed(_logger, ex);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // arresto del servizio
        }
    }

    /// <summary>Un giro di verifica delle scadenze; restituisce il numero di richieste scadute.</summary>
    public async Task<int> SweepOnceAsync(CancellationToken cancellationToken = default)
    {
        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            return await sessions.ExpireAccessRequestsAsync(cancellationToken).ConfigureAwait(false);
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
