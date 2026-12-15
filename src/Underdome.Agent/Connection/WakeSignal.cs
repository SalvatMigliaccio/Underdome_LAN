using System.Threading.Channels;

namespace Underdome.Agent.Connection;

/// <summary>Sveglia per i cicli in background: piu' segnali ravvicinati valgono uno solo (nessun polling stretto, NF-03).</summary>
internal sealed class WakeSignal
{
    private readonly Channel<bool> _channel = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
    });

    public void Set() => _channel.Writer.TryWrite(true);

    /// <summary>Attende un segnale o lo scadere di <paramref name="timeout"/> (infinito = solo segnale).</summary>
    public async Task WaitAsync(TimeSpan timeout, TimeProvider time, CancellationToken cancellationToken)
    {
        if (_channel.Reader.TryRead(out _))
        {
            return;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var read = _channel.Reader.WaitToReadAsync(cts.Token).AsTask();
        var tasks = timeout == Timeout.InfiniteTimeSpan ? [read] : new[] { read, Task.Delay(timeout, time, cts.Token) };
        await Task.WhenAny(tasks).ConfigureAwait(false);
        await cts.CancelAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        _channel.Reader.TryRead(out _);
    }
}
