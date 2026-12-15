using Microsoft.Extensions.Options;

namespace Underdome.Server.Catalog.Remote;

/// <summary>Semaforo singleton delle importazioni contemporanee (<c>MaxConcurrentFetches</c>; piano 048, par. 5.6):
/// non si attende mai, oltre il limite l'esito e' <c>busy</c>.</summary>
// Req: D-35, NF-09
public sealed class RemoteFetchGate : IDisposable
{
    private readonly SemaphoreSlim _semaphore;

    public RemoteFetchGate(IOptions<RemoteFetchOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var max = options.Value.MaxConcurrentFetches;
        _semaphore = new SemaphoreSlim(max, max);
    }

    public bool TryEnter() => _semaphore.Wait(0);

    public void Release() => _semaphore.Release();

    public void Dispose() => _semaphore.Dispose();
}
