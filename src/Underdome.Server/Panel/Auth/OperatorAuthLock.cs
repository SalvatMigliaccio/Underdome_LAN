namespace Underdome.Server.Panel.Auth;

/// <summary>
/// Serializzazione in-process per l'autenticazione per singolo operatore (striped lock fisso da 64 semafori:
/// memoria O(1) indipendente dai GUID ricevuti, impedisce race condition su <c>FailedAttempts</c>/<c>LockedUntil</c>
/// ed evita PBKDF2 paralleli sullo stesso operatore; SC-14) e per le mutazioni operatori (protezione atomica
/// dell'ultimo <c>Admin</c> attivo in concorrenza; PN-14).
/// </summary>
// Req: SC-14, PN-14
public sealed class OperatorAuthLock : IDisposable
{
    public const int StripeCount = 64;

    private readonly SemaphoreSlim[] _loginStripes;
    private readonly SemaphoreSlim _mutationLock = new(1, 1);

    public OperatorAuthLock()
    {
        _loginStripes = new SemaphoreSlim[StripeCount];
        for (var i = 0; i < StripeCount; i++)
        {
            _loginStripes[i] = new SemaphoreSlim(1, 1);
        }
    }

    public async ValueTask<Releaser> AcquireLoginLockAsync(Guid operatorId, CancellationToken cancellationToken = default)
    {
        var stripe = _loginStripes[(operatorId.GetHashCode() & 0x7FFFFFFF) % StripeCount];
        await stripe.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Releaser(stripe);
    }

    public async ValueTask<Releaser> AcquireMutationLockAsync(CancellationToken cancellationToken = default)
    {
        await _mutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Releaser(_mutationLock);
    }

    public void Dispose()
    {
        foreach (var stripe in _loginStripes)
        {
            stripe.Dispose();
        }

        _mutationLock.Dispose();
    }

    public readonly struct Releaser : IDisposable
    {
        private readonly SemaphoreSlim? _semaphore;

        internal Releaser(SemaphoreSlim semaphore)
        {
            _semaphore = semaphore;
        }

        public void Dispose() => _semaphore?.Release();
    }
}
