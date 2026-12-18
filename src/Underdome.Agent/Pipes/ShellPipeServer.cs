using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Connection;
using Underdome.Agent.Hosting;
using Underdome.Agent.Identity;
using Underdome.Agent.Processes;
using Underdome.Agent.Shell;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Pipes;

/// <summary>
/// ACL della pipe della shell (piano 041, par. 5.1; docs/04 par. 5): protetta, SYSTEM controllo completo, cliente
/// lettura/scrittura senza <c>CreateNewInstance</c>, <c>NT AUTHORITY\NETWORK</c> negato, nessun altro.
/// </summary>
// Req: SC-01
internal static class ShellPipeSecurity
{
    /// <summary><c>NT AUTHORITY\NETWORK</c>.</summary>
    public static SecurityIdentifier NetworkSid { get; } = new(WellKnownSidType.NetworkSid, null);

    /// <summary>Diritti del cliente: lettura e scrittura dei dati (con <c>Synchronize</c>, chiesto da ogni apertura), mai nuove istanze.</summary>
    public const PipeAccessRights ClientRights = PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize;

    public static PipeSecurity Build(SecurityIdentifier clientSid)
    {
        ArgumentNullException.ThrowIfNull(clientSid);
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(clientSid, ClientRights, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(NetworkSid, PipeAccessRights.FullControl, AccessControlType.Deny));
        return security;
    }

    /// <summary>
    /// Crea l'unica istanza della pipe con <c>FirstPipeInstance</c>: se un altro processo ha già creato una pipe con lo stesso
    /// nome la creazione fallisce (<see cref="UnauthorizedAccessException"/> o <see cref="IOException"/>).
    /// </summary>
    public static NamedPipeServerStream Create(string name, SecurityIdentifier clientSid) =>
        NamedPipeServerStreamAcl.Create(
            name,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            inBufferSize: 0,
            outBufferSize: 0,
            Build(clientSid));
}

/// <summary>
/// Server della named pipe della shell (piano 041, par. 5.1): una connessione alla volta; prima di leggere messaggi verifica
/// il processo collegato (<see cref="PipeClientVerifier"/>), poi passa la connessione a <see cref="ShellRequestRouter"/>.
/// Pipe già occupata da un altro processo → avviso <c>pipe-squatted</c> e nuovo tentativo ogni 5 s. Piano 054: accetta solo la
/// shell sorvegliata (<see cref="SupervisedShellProcess"/>); se si collega prima della pubblicazione del PID attende al più
/// <c>Agent:Pipe:SupervisedShellWaitMilliseconds</c> e verifica una seconda volta; se la shell sorvegliata cambia, chiude.
/// </summary>
// Req: SC-01, AG-07
internal sealed class ShellPipeServer : BackgroundService
{
    /// <summary>Attesa tra due tentativi di creare la pipe.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan RejectedAlertInterval = TimeSpan.FromMinutes(1);

    private readonly IClientAccountResolver _accounts;
    private readonly IPipeClientIdentity _identity;
    private readonly PipeClientVerifier _verifier;
    private readonly ShellRequestRouter _router;
    private readonly ConnectedShellProcess _shellProcess;
    private readonly SupervisedShellProcess _supervised;
    private readonly IAlertReporter _alerts;
    private readonly TimeProvider _time;
    private readonly AgentOptions _options;
    private readonly ILogger<ShellPipeServer> _logger;
    private long? _lastRejectedAlert;
    private bool _squatReported;
    private bool _sidMissingReported;

    public ShellPipeServer(
        IClientAccountResolver accounts,
        IPipeClientIdentity identity,
        PipeClientVerifier verifier,
        ShellRequestRouter router,
        ConnectedShellProcess shellProcess,
        SupervisedShellProcess supervised,
        IAlertReporter alerts,
        TimeProvider time,
        IOptions<AgentOptions> options,
        ILogger<ShellPipeServer> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _accounts = accounts;
        _identity = identity;
        _verifier = verifier;
        _router = router;
        _shellProcess = shellProcess;
        _supervised = supervised;
        _alerts = alerts;
        _time = time;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Connessioni rifiutate dalla verifica del chiamante (diagnostica e test).</summary>
    public int RejectedCount { get; private set; }

    /// <summary>Vero mentre la pipe esiste e aspetta o serve una shell (test).</summary>
    public bool IsListening { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var clientSid = _accounts.TryResolveClientSid();
                if (clientSid is null)
                {
                    if (!_sidMissingReported)
                    {
                        _sidMissingReported = true;
                        AgentLog.PipeClientSidMissing(_logger, _options.ClientUserName);
                    }

                    await Task.Delay(RetryDelay, _time, stoppingToken).ConfigureAwait(false);
                    continue;
                }

                _sidMissingReported = false;

                NamedPipeServerStream pipe;
                try
                {
                    pipe = ShellPipeSecurity.Create(_options.Pipe.Name, clientSid);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                {
                    OnSquatted(ex);
                    await Task.Delay(RetryDelay, _time, stoppingToken).ConfigureAwait(false);
                    continue;
                }

                _squatReported = false;
                await using (pipe.ConfigureAwait(false))
                {
                    await ServeAsync(pipe, stoppingToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Arresto del servizio.
        }
        finally
        {
            IsListening = false;
        }
    }

    /// <summary>
    /// Serve le connessioni sulla stessa istanza (<see cref="NamedPipeServerStream.Disconnect"/> tra una e l'altra: il nome non
    /// resta mai libero); torna al chiamante per ricreare la pipe solo se l'istanza non è più utilizzabile.
    /// </summary>
    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken stoppingToken)
    {
        IsListening = true;
        AgentLog.PipeListening(_logger, _options.Pipe.Name);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // Client già uscito tra la connessione e l'attesa: si riprova con una nuova istanza.
                return;
            }

            try
            {
                await HandleClientAsync(pipe, stoppingToken).ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    if (pipe.IsConnected)
                    {
                        pipe.Disconnect();
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
                {
                    IsListening = false;
                }
            }

            if (!IsListening)
            {
                return;
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken stoppingToken)
    {
        var processId = _identity.GetClientProcessId(pipe);
        var verification = _verifier.Verify(processId);
        if (!verification.Accepted
            && verification.Reason == PipeClientVerification.NotSupervisedShell
            && _supervised.ProcessId is null
            && _options.Pipe.SupervisedShellWaitMilliseconds > 0)
        {
            // Piano 054, corsa al riavvio: la shell si e' collegata prima che il supervisore pubblicasse il PID. Una sola
            // nuova verifica dopo la pubblicazione (o allo scadere dell'attesa): il riavvio normale non produce avvisi.
            await WaitForSupervisedShellAsync(stoppingToken).ConfigureAwait(false);
            verification = _verifier.Verify(processId);
        }

        if (!verification.Accepted)
        {
            RejectedCount++;
            AgentLog.PipeClientRejected(_logger, processId, verification.Reason);
            var now = _time.GetTimestamp();
            if (_lastRejectedAlert is not { } last || _time.GetElapsedTime(last, now) >= RejectedAlertInterval)
            {
                _lastRejectedAlert = now;
                _alerts.Report(AgentAlertType.AgentError, "pipe-client-rejected", "Un processo diverso dalla shell ha tentato di collegarsi alla pipe dell'agente.");
            }

            return;
        }

        var pid = processId!.Value;

        // Piano 054: se la shell sorvegliata cambia (nuova sessione, shell sostituita) la connessione si chiude.
        using var superseded = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        void OnSupervisedChanged(object? sender, int? current)
        {
            if (current != pid)
            {
                try
                {
                    superseded.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Connessione gia' chiusa.
                }
            }
        }

        _supervised.Changed += OnSupervisedChanged;

        // Piano 044: il pid della shell verificata vale "Underdome" in primo piano e non e' mai una voce del catalogo.
        _shellProcess.Set(pid);
        try
        {
            if (_supervised.ProcessId != pid)
            {
                // Cambio avvenuto tra la verifica e l'iscrizione.
                await superseded.CancelAsync().ConfigureAwait(false);
            }

            await _router.RunAsync(pipe, superseded.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (superseded.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
        {
            // Chiusura per shell sostituita: registrata sotto.
        }
        finally
        {
            _supervised.Changed -= OnSupervisedChanged;
            _shellProcess.Clear(pid);
        }

        if (superseded.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
        {
            AgentLog.PipeClientSuperseded(_logger, pid, _supervised.ProcessId);
        }
    }

    /// <summary>Attende la pubblicazione di un PID sorvegliato, al massimo <c>Agent:Pipe:SupervisedShellWaitMilliseconds</c>.</summary>
    private async Task WaitForSupervisedShellAsync(CancellationToken stoppingToken)
    {
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, int? current)
        {
            if (current is not null)
            {
                published.TrySetResult();
            }
        }

        _supervised.Changed += OnChanged;
        try
        {
            if (_supervised.ProcessId is not null)
            {
                return;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var delay = Task.Delay(TimeSpan.FromMilliseconds(_options.Pipe.SupervisedShellWaitMilliseconds), _time, timeout.Token);
            await Task.WhenAny(published.Task, delay).ConfigureAwait(false);
            await timeout.CancelAsync().ConfigureAwait(false);
            stoppingToken.ThrowIfCancellationRequested();
        }
        finally
        {
            _supervised.Changed -= OnChanged;
        }
    }

    private void OnSquatted(Exception exception)
    {
        AgentLog.PipeSquatted(_logger, _options.Pipe.Name, exception.GetType().Name, (int)RetryDelay.TotalSeconds);
        if (!_squatReported)
        {
            _squatReported = true;
            _alerts.Report(AgentAlertType.AgentError, "pipe-squatted", "La pipe della shell e' gia' occupata da un altro processo: la shell non puo' collegarsi.");
        }
    }
}
