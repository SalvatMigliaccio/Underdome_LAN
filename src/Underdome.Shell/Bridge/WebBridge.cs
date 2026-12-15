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
    /// <summary>Manda un messaggio al frontend (JSON con <see cref="ShellMessageCodec"/>); sicuro da qualunque thread.</summary>
    void Post(ShellMessage message);
}

/// <summary>
/// Ponte tra frontend e agente (piano 042, par. 5.5). Dal frontend: solo dall'origine dell'app, al massimo
/// <see cref="ShellProtocol.MaxMessageBytes"/>, solo i tipi di <see cref="ShellMessageRouting.FrontendToAgentTypes"/>; con la
/// pipe giù risposta immediata <c>result Failed agent-unavailable</c>. Dall'agente al frontend solo i tipi di
/// <see cref="ShellMessageRouting.AgentToFrontendTypes"/>; <c>closeWindows</c> resta nella shell. La shell non
/// aggiunge mai comandi o percorsi: inoltra solo id (AG-07, SC-01).
/// </summary>
// Req: AG-07, SC-01, AG-10, FE-04, FE-11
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

    /// <summary>Collegamento con l'agente ripristinato: nuova fotografia chiesta per conto del frontend (piano 042, par. 5.4).</summary>
    public Task<bool> OnAgentConnectedAsync() => _agent.SendAsync(new GetSnapshot(Guid.NewGuid()), CancellationToken.None);

    /// <summary>Dopo il caricamento della pagina: base delle immagini locali e versione del protocollo (FE-11).</summary>
    public void SendShellInfo() => Post(new ShellInfo(_mediaBaseUrl, ShellProtocol.Version));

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
