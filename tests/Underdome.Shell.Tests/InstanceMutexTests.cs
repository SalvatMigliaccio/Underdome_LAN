namespace Underdome.Shell.Tests;

// Req: AG-06 - piano 077, par. 5.3, criterio 6: con la DACL predefinita ristretta il mutex d'istanza di un'altra shell non e'
// apribile (UnauthorizedAccessException): la nuova istanza lo tratta come "istanza gia' presente". Fabbrica del mutex finta: nessun
// mutex con nome di sessione reale.
public sealed class InstanceMutexTests
{
    [Fact]
    [Trait("Req", "AG-06")]
    public void TryAcquire_MutexNotOpenable_TreatedAsExistingInstance()
    {
        var mutex = InstanceMutex.TryAcquire(() => throw new UnauthorizedAccessException("accesso negato"));

        Assert.Null(mutex);
    }

    [Fact]
    [Trait("Req", "AG-06")]
    public void TryAcquire_AlreadyCreated_ExistingInstance_MutexDisposed()
    {
        var existing = new Mutex(initiallyOwned: false);

        var mutex = InstanceMutex.TryAcquire(() => (existing, false));

        Assert.Null(mutex);
        Assert.Throws<ObjectDisposedException>(() => existing.WaitOne(0));
    }

    [Fact]
    [Trait("Req", "AG-06")]
    public void TryAcquire_CreatedNew_ReturnsOwnedMutex()
    {
        using var created = new Mutex(initiallyOwned: true);

        var mutex = InstanceMutex.TryAcquire(() => (created, true));

        Assert.Same(created, mutex);
        created.ReleaseMutex();
    }

    [Fact]
    [Trait("Req", "AG-06")]
    public void TryAcquire_OtherErrors_NotSwallowed()
    {
        Assert.Throws<IOException>(() => InstanceMutex.TryAcquire(() => throw new IOException("altro")));
    }
}
