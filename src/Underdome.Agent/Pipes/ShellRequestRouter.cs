using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Connection;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Session;
using Underdome.Agent.Shell;
using Underdome.Contracts.Shell;

namespace Underdome.Agent.Pipes;

/// <summary>Perché si è chiusa una connessione della shell (diagnostica e test).</summary>
internal enum ShellDisconnectReason
{
    ShellClosed,
    HelloTimeout,
    HelloInvalid,
    ProtocolMismatch,
    FramingViolation,
    TooManyDiscards,
    WriteFailed,
    Stopping,
}

/// <summary>
/// Una connessione della shell già verificata (piano 041, par. 5.3-5.4): stretta di mano con <c>shellHello</c> entro
/// <c>Agent:Pipe:HelloTimeoutSeconds</c>, poi smistamento delle richieste a elenco chiuso verso le azioni dell'agente,
/// limite di <c>Agent:Pipe:MaxRequestsPerSecond</c>, al massimo 5 messaggi scartati in 60 s. Nei log mai il contenuto
/// dei messaggi, solo tipo e motivo.
/// </summary>
// Req: SC-01, AG-07, CV-03, AG-03
internal sealed class ShellRequestRouter
{
    /// <summary>Messaggi scartati ammessi nella finestra; oltre, la connessione si chiude.</summary>
    public const int MaxDiscards = 5;

    private static readonly TimeSpan DiscardWindow = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RateWindow = TimeSpan.FromSeconds(1);

    private readonly IClientActions _actions;
    private readonly SnapshotBuilder _snapshots;
    private readonly ILaunchService _launch;
    private readonly IAppCloseService _close;
    private readonly IForegroundTracker _foreground;
    private readonly ShellNotifier _notifier;
    private readonly ILocalStateStore _state;
    private readonly IServerLink _link;
    private readonly PendingMessageStore _pending;
    private readonly TimeProvider _time;
    private readonly AgentOptions _options;
    private readonly ILogger<ShellRequestRouter> _logger;

    public ShellRequestRouter(
        IClientActions actions,
        SnapshotBuilder snapshots,
        ILaunchService launch,
        IAppCloseService close,
        IForegroundTracker foreground,
        ShellNotifier notifier,
        ILocalStateStore state,
        IServerLink link,
        PendingMessageStore pending,
        TimeProvider time,
        IOptions<AgentOptions> options,
        ILogger<ShellRequestRouter> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _actions = actions;
        _snapshots = snapshots;
        _launch = launch;
        _close = close;
        _foreground = foreground;
        _notifier = notifier;
        _state = state;
        _link = link;
        _pending = pending;
        _time = time;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Gestisce la connessione fino alla chiusura e restituisce il motivo.</summary>
    public async Task<ShellDisconnectReason> RunAsync(Stream stream, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var hello = await ReadHelloAsync(stream, cancellationToken).ConfigureAwait(false);
        if (hello.Reason is { } failure)
        {
            return failure;
        }

        using var connection = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var outbox = new ShellOutbox();
        var writer = WriteLoopAsync(stream, outbox, connection);
        _notifier.Attach(outbox);
        var reason = ShellDisconnectReason.ShellClosed;
        try
        {
            AgentLog.ShellConnected(_logger, hello.Message!.ShellVersion);
            var state = await _state.GetAsync(connection.Token).ConfigureAwait(false);
            outbox.Enqueue(new StateChanged(state.State, state.OpenSessionId));
            outbox.Enqueue(new ConnectivityChanged(_link.IsOnline));
            if (_pending.Take() is { } message)
            {
                outbox.Enqueue(message);
            }

            _notifier.SessionTickRequested();
            reason = await ReadLoopAsync(stream, outbox, connection.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (connection.IsCancellationRequested)
        {
            reason = cancellationToken.IsCancellationRequested ? ShellDisconnectReason.Stopping : ShellDisconnectReason.WriteFailed;
        }
        catch (IOException)
        {
            reason = ShellDisconnectReason.ShellClosed;
        }
        finally
        {
            _notifier.Detach(outbox);
            await connection.CancelAsync().ConfigureAwait(false);
            await writer.ConfigureAwait(false);
        }

        AgentLog.ShellDisconnected(_logger, reason);
        return reason;
    }

    private async Task<(ShellHello? Message, ShellDisconnectReason? Reason)> ReadHelloAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(_options.Pipe.HelloTimeoutSeconds), _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        byte[]? frame;
        try
        {
            frame = await PipeFraming.ReadFrameAsync(stream, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            AgentLog.ShellHelloRejected(_logger, "timeout");
            return (null, ShellDisconnectReason.HelloTimeout);
        }
        catch (PipeProtocolException)
        {
            AgentLog.ShellHelloRejected(_logger, "framing");
            return (null, ShellDisconnectReason.FramingViolation);
        }
        catch (IOException)
        {
            return (null, ShellDisconnectReason.ShellClosed);
        }

        if (frame is null)
        {
            return (null, ShellDisconnectReason.ShellClosed);
        }

        if (!ShellMessageCodec.TryDecodeInbound(frame, out var message, out var reason) || message is not ShellHello hello)
        {
            AgentLog.ShellHelloRejected(_logger, message is null ? reason : "not-hello");
            await TryWriteDirectAsync(stream, new RequestResult(RequestIdOf(message), ShellRequestOutcome.Rejected, ShellProtocol.ErrorCodes.ProtocolMismatch), cancellationToken)
                .ConfigureAwait(false);
            return (null, ShellDisconnectReason.HelloInvalid);
        }

        if (hello.ProtocolVersion != ShellProtocol.Version)
        {
            AgentLog.ShellHelloRejected(_logger, "protocol-mismatch");
            await TryWriteDirectAsync(stream, new RequestResult(hello.RequestId, ShellRequestOutcome.Rejected, ShellProtocol.ErrorCodes.ProtocolMismatch), cancellationToken)
                .ConfigureAwait(false);
            return (null, ShellDisconnectReason.ProtocolMismatch);
        }

        return (hello, null);
    }

    private async Task<ShellDisconnectReason> ReadLoopAsync(Stream stream, ShellOutbox outbox, CancellationToken cancellationToken)
    {
        var discards = new Queue<long>();
        var requests = new Queue<long>();
        while (true)
        {
            byte[]? frame;
            try
            {
                frame = await PipeFraming.ReadFrameAsync(stream, cancellationToken).ConfigureAwait(false);
            }
            catch (PipeProtocolException)
            {
                AgentLog.ShellMessageDiscarded(_logger, "framing", 0);
                return ShellDisconnectReason.FramingViolation;
            }

            if (frame is null)
            {
                return ShellDisconnectReason.ShellClosed;
            }

            var now = _time.GetTimestamp();
            if (!ShellMessageCodec.TryDecodeInbound(frame, out var message, out var reason) || message is ShellHello)
            {
                var count = Record(discards, now, DiscardWindow);
                AgentLog.ShellMessageDiscarded(_logger, message is ShellHello ? "repeated-hello" : reason, count);
                if (count > MaxDiscards)
                {
                    return ShellDisconnectReason.TooManyDiscards;
                }

                continue;
            }

            if (Record(requests, now, RateWindow) > _options.Pipe.MaxRequestsPerSecond)
            {
                if (RequestIdOf(message) is var id && id != Guid.Empty)
                {
                    outbox.Enqueue(new RequestResult(id, ShellRequestOutcome.Rejected, ShellProtocol.ErrorCodes.RateLimited));
                }

                continue;
            }

            if (await DispatchAsync(message!, cancellationToken).ConfigureAwait(false) is { } response)
            {
                outbox.Enqueue(response);
            }
        }
    }

    private async Task<ShellMessage?> DispatchAsync(ShellMessage message, CancellationToken cancellationToken)
    {
        switch (message)
        {
            case GetSnapshot request:
                var snapshot = await _snapshots.BuildAsync(cancellationToken).ConfigureAwait(false);
                return new SnapshotResult(request.RequestId, snapshot);
            case RequestAccess request:
                return Result(request.RequestId, await _actions.RequestAccessAsync(cancellationToken).ConfigureAwait(false));
            case CancelAccessRequest request:
                return Result(request.RequestId, await _actions.CancelAccessRequestAsync(cancellationToken).ConfigureAwait(false));
            case EndSession request:
                return Result(request.RequestId, await _actions.EndSessionAsync(cancellationToken).ConfigureAwait(false));
            case CallStaff request:
                return Result(request.RequestId, await _actions.CallStaffAsync(cancellationToken).ConfigureAwait(false));
            case LaunchItem request:
                return Result(request.RequestId, await _launch.LaunchAsync(request.CatalogItemId, cancellationToken).ConfigureAwait(false));
            case CloseItem request:
                return Result(request.RequestId, await _close.CloseItemAsync(request.CatalogItemId, cancellationToken).ConfigureAwait(false));
            case ForegroundReport report:
                _foreground.OnForegroundReport(report.ProcessId);
                return null;
            case CloseWindowsDone done:
                _close.OnCloseWindowsDone(done.OperationId, done.WindowsSignalled);
                return null;
            default:
                return null;
        }
    }

    private async Task WriteLoopAsync(Stream stream, ShellOutbox outbox, CancellationTokenSource connection)
    {
        await Task.Yield();
        try
        {
            while (!connection.IsCancellationRequested)
            {
                var message = await outbox.DequeueAsync(connection.Token).ConfigureAwait(false);
                var payload = ShellMessageCodec.Encode(message);
                if (payload.Length > ShellProtocol.MaxMessageBytes)
                {
                    AgentLog.ShellMessageTooLarge(_logger, payload.Length);
                    if (message is SnapshotResult snapshot)
                    {
                        payload = ShellMessageCodec.Encode(new RequestResult(snapshot.RequestId, ShellRequestOutcome.Failed, null));
                    }
                    else
                    {
                        continue;
                    }
                }

                await PipeFraming.WriteFrameAsync(stream, payload, connection.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (connection.IsCancellationRequested)
        {
            // Connessione chiusa.
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // La shell non legge piu': si chiude la connessione.
            await connection.CancelAsync().ConfigureAwait(false);
        }
    }

    private static async Task TryWriteDirectAsync(Stream stream, ShellMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await PipeFraming.WriteFrameAsync(stream, ShellMessageCodec.Encode(message), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // La shell se n'e' gia' andata.
        }
    }

    private static RequestResult Result(Guid requestId, ClientActionResult result) => new(requestId, result.Outcome, result.ErrorCode);

    private static Guid RequestIdOf(ShellMessage? message) => message switch
    {
        ShellHello m => m.RequestId,
        GetSnapshot m => m.RequestId,
        RequestAccess m => m.RequestId,
        CancelAccessRequest m => m.RequestId,
        LaunchItem m => m.RequestId,
        CloseItem m => m.RequestId,
        EndSession m => m.RequestId,
        CallStaff m => m.RequestId,
        _ => Guid.Empty,
    };

    /// <summary>Registra un evento e restituisce quanti ce ne sono nella finestra.</summary>
    private int Record(Queue<long> timestamps, long now, TimeSpan window)
    {
        timestamps.Enqueue(now);
        while (timestamps.Count > 0 && _time.GetElapsedTime(timestamps.Peek(), now) >= window)
        {
            timestamps.Dequeue();
        }

        return timestamps.Count;
    }
}
