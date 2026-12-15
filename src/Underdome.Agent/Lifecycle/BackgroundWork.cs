using Microsoft.Extensions.Logging;
using Underdome.Agent.Hosting;

namespace Underdome.Agent.Lifecycle;

/// <summary>
/// Lavori avviati dopo una risposta (pulizia dopo <c>BeginCleanup</c>, chiusura delle app dopo la fine sessione; piano 038)
/// senza bloccare la coda dei comandi o la richiesta del cliente. Annullati all'arresto dell'agente; gli errori vanno nel log.
/// </summary>
// Req: AG-03, D-19, D-27
internal interface IBackgroundWork
{
    void Run(string name, Func<CancellationToken, Task> work);
}

/// <inheritdoc cref="IBackgroundWork"/>
internal sealed class BackgroundWork : IBackgroundWork, IAsyncDisposable
{
    private readonly ILogger<BackgroundWork> _logger;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _lock = new();
    private readonly HashSet<Task> _running = [];
    private int _disposed;

    public BackgroundWork(ILogger<BackgroundWork> logger)
    {
        _logger = logger;
    }

    public void Run(string name, Func<CancellationToken, Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        Task task;
        lock (_lock)
        {
            if (_stopping.IsCancellationRequested)
            {
                return;
            }

            task = RunCoreAsync(name, work);
            _running.Add(task);
        }

        _ = task.ContinueWith(
            t =>
            {
                lock (_lock)
                {
                    _running.Remove(t);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>Solo per i test: attende i lavori in corso.</summary>
    public Task WhenIdleAsync()
    {
        lock (_lock)
        {
            return Task.WhenAll([.. _running]);
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Registrato con due servizi: il contenitore puo' chiamarlo due volte.
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        await _stopping.CancelAsync().ConfigureAwait(false);
        Task[] running;
        lock (_lock)
        {
            running = [.. _running];
        }

        try
        {
            await Task.WhenAll(running).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Arresto: non si aspetta oltre.
        }

        _stopping.Dispose();
    }

    private async Task RunCoreAsync(string name, Func<CancellationToken, Task> work)
    {
        await Task.Yield();
        try
        {
            await work(_stopping.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            // Arresto dell'agente.
        }
#pragma warning disable CA1031 // Un lavoro in background non deve mai far cadere l'agente: l'errore va nel log.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            AgentLog.BackgroundWorkFailed(_logger, name, ex);
        }
    }
}
