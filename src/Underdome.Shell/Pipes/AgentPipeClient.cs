using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using Microsoft.Extensions.Logging;
using Underdome.Contracts.Shell;
using Underdome.Shell.Hosting;

namespace Underdome.Shell.Pipes;

/// <summary>Collegamento della shell all'agente (finto nei test del ponte).</summary>
// Req: SC-01, AG-07
internal interface IAgentLink
{
    /// <summary>Vero dopo la stretta di mano riuscita, finché la pipe resta aperta.</summary>
    bool IsConnected { get; }

    /// <summary>Messaggio dell'agente già validato (solo tipi agente → shell). Chiamato da un thread del pool.</summary>
    event EventHandler<ShellMessage>? MessageReceived;

    /// <summary>Cambio di stato del collegamento (vero = collegata). Chiamato da un thread del pool.</summary>
    event EventHandler<bool>? ConnectionChanged;

    /// <summary>Manda un messaggio; falso se la pipe non è disponibile o il messaggio è troppo grande.</summary>
    Task<bool> SendAsync(ShellMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// Client della named pipe dell'agente (piano 042, par. 5.4): tentativi ogni <c>Shell:Pipe:ReconnectMilliseconds</c>;
/// dopo la connessione verifica il server (<see cref="PipeServerVerifier"/>) prima di mandare qualunque cosa, poi
/// <c>shellHello</c>. L'agente non risponde a una stretta di mano riuscita ma manda subito lo stato; la rifiuta con un
/// <c>result</c> con lo stesso id (piano 041, par. 5.3): la shell aspetta quindi il primo messaggio dell'agente.
/// </summary>
// Req: SC-01, AG-07
internal sealed class AgentPipeClient : IAgentLink, IAsyncDisposable
{
    /// <summary>Attesa massima del primo messaggio dopo <c>shellHello</c> (uguale ad <c>Agent:Pipe:HelloTimeoutSeconds</c> predefinito).</summary>
    internal static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Attesa massima della connessione a una pipe esistente ma occupata.</summary>
    private const int ConnectTimeoutMilliseconds = 2000;

    /// <summary>Dopo un rifiuto della stretta di mano si riprova più lentamente: la versione non cambierà da sola.</summary>
    private const int RejectedBackoffFactor = 20;

    private readonly string _pipeName;
    private readonly TimeSpan _reconnectDelay;
    private readonly IPipeServerIdentity _identity;
    private readonly PipeServerVerifier _verifier;
    private readonly string _shellVersion;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private Stream? _stream;
    private Task? _loop;
    private volatile bool _connected;
    private int _disposed;

    public AgentPipeClient(
        string pipeName,
        TimeSpan reconnectDelay,
        IPipeServerIdentity identity,
        PipeServerVerifier verifier,
        string shellVersion,
        ILogger logger)
    {
        _pipeName = pipeName;
        _reconnectDelay = reconnectDelay;
        _identity = identity;
        _verifier = verifier;
        _shellVersion = shellVersion;
        _logger = logger;
    }

    public event EventHandler<ShellMessage>? MessageReceived;

    public event EventHandler<bool>? ConnectionChanged;

    public bool IsConnected => _connected;

    /// <summary>Server rifiutati dalla verifica (diagnostica e test).</summary>
    public int RejectedServers { get; private set; }

    public void Start() => _loop ??= Task.Run(() => RunAsync(_stopping.Token));

    public async Task<bool> SendAsync(ShellMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var payload = ShellMessageCodec.Encode(message);
        if (Volatile.Read(ref _disposed) != 0 || payload.Length > ShellProtocol.MaxMessageBytes)
        {
            return false;
        }

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_connected || _stream is not { } stream)
            {
                return false;
            }

            await PipeFraming.WriteFrameAsync(stream, payload, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            return false;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _stopping.CancelAsync().ConfigureAwait(false);
        if (_loop is { } loop)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Arresto.
            }
        }

        _stopping.Dispose();
        _writeLock.Dispose();
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = _reconnectDelay;
            try
            {
                delay = await ConnectOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }

            try
            {
                await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Un ciclo di collegamento; restituisce l'attesa prima del prossimo tentativo.</summary>
    private async Task<TimeSpan> ConnectOnceAsync(CancellationToken stoppingToken)
    {
        // Identification: l'agente può sapere chi è la shell ma non agire a suo nome.
        var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await using (pipe.ConfigureAwait(false))
        {
            try
            {
                await pipe.ConnectAsync(ConnectTimeoutMilliseconds, stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                return _reconnectDelay;
            }

            var serverPid = _identity.GetServerProcessId(pipe);
            var verification = _verifier.Verify(serverPid);
            if (!verification.Accepted)
            {
                RejectedServers++;
                ShellLog.AgentVerificationFailed(_logger, serverPid, verification.Reason);
                return _reconnectDelay;
            }

            return await ServeAsync(pipe, serverPid!.Value, stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task<TimeSpan> ServeAsync(Stream pipe, int serverPid, CancellationToken stoppingToken)
    {
        var hello = new ShellHello(Guid.NewGuid(), ShellProtocol.Version, _shellVersion);
        ShellMessage? first;
        try
        {
            await PipeFraming.WriteFrameAsync(pipe, ShellMessageCodec.Encode(hello), stoppingToken).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(HandshakeTimeout);
            first = await ReadNextAsync(pipe, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            ShellLog.AgentDisconnected(_logger, "handshake-timeout");
            return _reconnectDelay;
        }
        catch (Exception ex) when (ex is IOException or PipeProtocolException or ObjectDisposedException)
        {
            ShellLog.AgentDisconnected(_logger, "handshake-failed");
            return _reconnectDelay;
        }

        if (first is null)
        {
            ShellLog.AgentDisconnected(_logger, "closed-during-handshake");
            return _reconnectDelay;
        }

        if (first is RequestResult result && result.RequestId == hello.RequestId)
        {
            ShellLog.HelloRejected(_logger, result.ErrorCode);
            return _reconnectDelay * RejectedBackoffFactor;
        }

        await _writeLock.WaitAsync(stoppingToken).ConfigureAwait(false);
        _stream = pipe;
        _connected = true;
        _writeLock.Release();
        ShellLog.AgentConnected(_logger, serverPid);
        ConnectionChanged?.Invoke(this, true);

        var reason = "closed";
        try
        {
            var message = first;
            while (message is not null)
            {
                MessageReceived?.Invoke(this, message);
                message = await ReadNextAsync(pipe, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            reason = "stopping";
        }
        catch (PipeProtocolException)
        {
            reason = "framing";
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            reason = "io";
        }
        finally
        {
            await _writeLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            _connected = false;
            _stream = null;
            _writeLock.Release();
            ConnectionChanged?.Invoke(this, false);
        }

        if (!stoppingToken.IsCancellationRequested)
        {
            ShellLog.AgentDisconnected(_logger, reason);
        }

        return _reconnectDelay;
    }

    /// <summary>Prossimo messaggio valido dell'agente (quelli non ammessi si scartano); <see langword="null"/> a fine pipe.</summary>
    private async Task<ShellMessage?> ReadNextAsync(Stream pipe, CancellationToken cancellationToken)
    {
        while (true)
        {
            var frame = await PipeFraming.ReadFrameAsync(pipe, cancellationToken).ConfigureAwait(false);
            if (frame is null)
            {
                return null;
            }

            if (ShellMessageCodec.TryDecodeFromAgent(frame) is { } message)
            {
                return message;
            }

            ShellLog.AgentMessageDiscarded(_logger, "invalid-or-wrong-direction");
        }
    }
}
