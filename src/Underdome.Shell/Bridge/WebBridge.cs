using System.Text;
using Microsoft.Extensions.Logging;
using Underdome.Contracts.Shell;
using Underdome.Shell.Foreground;
using Underdome.Shell.Hosting;
using Underdome.Shell.Pipes;

namespace Underdome.Shell.Bridge;

/// <summary>Canale verso il frontend (WebView2 <c>PostWebMessageAsJson</c>; finto nei test).</summary>
// Req: AG-07
internal interface IFrontendPort
{
    /// <summary>
    /// Manda un messaggio al frontend (JSON con <see cref="ShellMessageCodec"/>); sicuro da qualunque thread.
    /// Contratto: non blocca mai e non esegue codice esterno sul posto (mette in coda, es. <c>Dispatcher.BeginInvoke</c>).
    /// <see cref="WebBridge"/> lo chiama tenendo un lock (piano 066 §12): un'implementazione bloccante
    /// (es. <c>Dispatcher.Invoke</c>) causerebbe un deadlock tra thread della pipe e thread della finestra.
    /// </summary>
    void Post(ShellMessage message);
}

/// <summary>
/// Ponte tra frontend e agente (piano 042, par. 5.5). Dal frontend: solo dall'origine dell'app, al massimo
/// <see cref="ShellProtocol.MaxMessageBytes"/>, solo i tipi di <see cref="ShellMessageRouting.FrontendToAgentTypes"/>; con la
/// pipe giù risposta immediata <c>result Failed agent-unavailable</c>. Dall'agente al frontend solo i tipi di
/// <see cref="ShellMessageRouting.AgentToFrontendTypes"/>; <c>closeWindows</c> resta nella shell. La shell non
/// aggiunge mai comandi o percorsi: inoltra solo id (AG-07, SC-01).
/// </summary>
// Req: AG-07, SC-01, AG-10, FE-04, FE-11, NF-04
internal sealed class WebBridge
{
    private static readonly HashSet<string> FrontendToAgent = new(ShellMessageRouting.FrontendToAgentTypes, StringComparer.Ordinal);
    private static readonly HashSet<string> AgentToFrontend = new(ShellMessageRouting.AgentToFrontendTypes, StringComparer.Ordinal);

    private readonly IAgentLink _agent;
    private readonly IFrontendPort _frontend;
    private readonly NavigationPolicy _policy;
    private readonly WindowCloser _closer;
    private readonly string _mediaBaseUrl;
    private readonly ILogger _logger;

    // Ultimo stato della pipe ricevuto da ConnectionChanged: unica fonte per agentLinkChanged (rilavoro dopo la revisione
    // M5). Lettura e Post avvengono sotto lo stesso lock, così l'ordine dei Post rispetta quello delle registrazioni e
    // l'ultimo agentLinkChanged mandato è sempre l'ultimo stato registrato. Falso finché la pipe non si collega.
    private readonly Lock _linkGate = new();
    private bool _linkConnected;

    public WebBridge(IAgentLink agent, IFrontendPort frontend, NavigationPolicy policy, WindowCloser closer, string mediaBaseUrl, ILogger logger)
    {
        _agent = agent;
        _frontend = frontend;
        _policy = policy;
        _closer = closer;
        _mediaBaseUrl = mediaBaseUrl;
        _logger = logger;
    }

    /// <summary><c>foregroundChanged</c> dall'agente (prima dell'inoltro al frontend): la finestra decide la sospensione (FE-04).</summary>
    public event EventHandler<ForegroundChanged>? ForegroundChanged;

    /// <summary>Messaggio del frontend (<c>WebMessageReceived</c>): <paramref name="source"/> è <c>e.Source</c>, <paramref name="json"/> è <c>e.WebMessageAsJson</c>.</summary>
    /// <returns>Vero se inoltrato all'agente.</returns>
    public async Task<bool> OnWebMessageAsync(string? source, string? json)
    {
        if (!_policy.IsTrustedMessageSource(source))
        {
            ShellLog.FrontendMessageDiscarded(_logger, "untrusted-source", "-");
            return false;
        }

        if (string.IsNullOrEmpty(json) || Encoding.UTF8.GetByteCount(json) > ShellProtocol.MaxMessageBytes)
        {
            ShellLog.FrontendMessageDiscarded(_logger, "empty-or-too-large", "-");
            return false;
        }

        if (ShellMessageCodec.TryDecode(Encoding.UTF8.GetBytes(json)) is not { } message)
        {
            ShellLog.FrontendMessageDiscarded(_logger, "invalid-json-or-unknown-type", "-");
            return false;
        }

        var type = ShellMessageCodec.TypeName(message);
        if (!FrontendToAgent.Contains(type))
        {
            ShellLog.FrontendMessageDiscarded(_logger, "not-allowed", type);
            return false;
        }

        if (_agent.IsConnected && await _agent.SendAsync(message, CancellationToken.None).ConfigureAwait(false))
        {
            return true;
        }

        if (RequestIdOf(message) is { } requestId)
        {
            Post(new RequestResult(requestId, ShellRequestOutcome.Failed, ShellProtocol.ErrorCodes.AgentUnavailable));
        }

        return false;
    }

    /// <summary>Messaggio già validato dall'agente.</summary>
    /// <returns>Vero se inoltrato al frontend.</returns>
    public async Task<bool> OnAgentMessageAsync(ShellMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message is CloseWindows close)
        {
            var count = _closer.CloseWindowsOf(close.ProcessIds);
            ShellLog.WindowsClosed(_logger, close.OperationId, count);
            await _agent.SendAsync(new CloseWindowsDone(close.OperationId, count), CancellationToken.None).ConfigureAwait(false);
            return false;
        }

        if (!AgentToFrontend.Contains(ShellMessageCodec.TypeName(message)))
        {
            return false;
        }

        if (message is ForegroundChanged foreground)
        {
            ForegroundChanged?.Invoke(this, foreground);
        }

        Post(message);
        return true;
    }

    /// <summary>
    /// Cambio di stato della pipe: avviso <c>agentLinkChanged</c> al frontend (piano 066). Va chiamato in modo sincrono dal
    /// gestore di <see cref="IAgentLink.ConnectionChanged"/>, sul thread del ciclo della pipe, prima di passare al
    /// dispatcher: così l'avviso precede i messaggi della nuova connessione e segue quelli della vecchia (NF-04).
    /// La shell non chiede più la fotografia per conto del frontend (Q107 = A): la chiede il frontend stesso.
    /// </summary>
    public void OnAgentLinkChanged(bool connected)
    {
        lock (_linkGate)
        {
            _linkConnected = connected;
            Post(new AgentLinkChanged(connected));
        }
    }

    /// <summary>
    /// Pagina caricata (anche dopo il ricaricamento del render): base delle immagini locali e versione del protocollo
    /// (FE-11), poi lo stato attuale della pipe, perché un avviso mandato prima del caricamento si perde (piano 066).
    /// Lo stato è l'ultimo registrato da <see cref="OnAgentLinkChanged"/>, non <see cref="IAgentLink.IsConnected"/>: letto
    /// e mandato sotto lo stesso lock, non può arrivare dopo un cambio più recente (rilavoro dopo la revisione M5).
    /// </summary>
    public void OnPageReady()
    {
        Post(new ShellInfo(_mediaBaseUrl, ShellProtocol.Version));
        lock (_linkGate)
        {
            Post(new AgentLinkChanged(_linkConnected));
        }
    }

    // IFrontendPort.Post non blocca (in MainWindow è un Dispatcher.BeginInvoke): si può chiamare sotto _linkGate.
    private void Post(ShellMessage message) => _frontend.Post(message);

    private static Guid? RequestIdOf(ShellMessage message) => message switch
    {
        GetSnapshot m => m.RequestId,
        RequestAccess m => m.RequestId,
        CancelAccessRequest m => m.RequestId,
        LaunchItem m => m.RequestId,
        CloseItem m => m.RequestId,
        EndSession m => m.RequestId,
        CallStaff m => m.RequestId,
        _ => null,
    };
}
