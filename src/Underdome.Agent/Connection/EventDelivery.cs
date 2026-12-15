using System.Collections.Concurrent;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Connection;

/// <summary>Esito della consegna di un evento al server.</summary>
internal enum EventDeliveryStatus
{
    Accepted,
    Rejected,
    TimedOut,
}

internal readonly record struct EventDeliveryResult(EventDeliveryStatus Status, EventRejectionReason? Reason)
{
    public static EventDeliveryResult Accepted { get; } = new(EventDeliveryStatus.Accepted, null);

    public static EventDeliveryResult TimedOut { get; } = new(EventDeliveryStatus.TimedOut, null);
}

/// <summary>Attesa della conferma di un evento (sequenza di avvio, piano 037 par. 5.6 punto 7).</summary>
internal interface IEventDelivery
{
    Task<EventDeliveryResult> WaitAsync(long sequence, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>Notificato per ogni evento rifiutato dal server (piano 037, par. 5.5).</summary>
internal interface IEventRejectionHandler
{
    void OnRejected(AgentEvent agentEvent, RejectedEvent rejection);
}

/// <summary>Ricorda gli esiti recenti delle conferme e sveglia chi li attende.</summary>
internal sealed class EventDeliveryTracker : IEventDelivery
{
    private const int MaxRemembered = 1000;

    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<long, EventDeliveryResult> _results = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource<EventDeliveryResult>> _waiters = new();
    private readonly ConcurrentQueue<long> _order = new();

    public EventDeliveryTracker(TimeProvider time)
    {
        _time = time;
    }

    public void OnAcknowledged(IReadOnlyList<AgentEvent> sent, EventAck ack)
    {
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(ack);
        foreach (var ev in sent.Where(e => e.Sequence <= ack.LastSequence))
        {
            var rejection = ack.Rejected.FirstOrDefault(r => r.Sequence == ev.Sequence || r.EventId == ev.EventId);
            var result = rejection is null ? EventDeliveryResult.Accepted : new EventDeliveryResult(EventDeliveryStatus.Rejected, rejection.Reason);
            _results[ev.Sequence] = result;
            _order.Enqueue(ev.Sequence);
            if (_waiters.TryRemove(ev.Sequence, out var waiter))
            {
                waiter.TrySetResult(result);
            }
        }

        while (_order.Count > MaxRemembered && _order.TryDequeue(out var old))
        {
            _results.TryRemove(old, out _);
        }
    }

    public async Task<EventDeliveryResult> WaitAsync(long sequence, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var waiter = _waiters.GetOrAdd(sequence, _ => new TaskCompletionSource<EventDeliveryResult>(TaskCreationOptions.RunContinuationsAsynchronously));
        if (_results.TryGetValue(sequence, out var known))
        {
            _waiters.TryRemove(sequence, out _);
            return known;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var delay = Task.Delay(timeout, _time, timeoutCts.Token);
        var finished = await Task.WhenAny(waiter.Task, delay).ConfigureAwait(false);
        await timeoutCts.CancelAsync().ConfigureAwait(false);
        if (finished == waiter.Task)
        {
            return await waiter.Task.ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        _waiters.TryRemove(sequence, out _);
        return EventDeliveryResult.TimedOut;
    }
}
