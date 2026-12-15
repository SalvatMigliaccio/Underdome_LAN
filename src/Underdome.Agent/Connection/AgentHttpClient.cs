using System.Net.Http.Headers;
using Underdome.Agent.Enrollment;
using Underdome.Agent.Security;
using Underdome.Agent.Tls;

namespace Underdome.Agent.Connection;

/// <summary>GET autenticato verso il server (astrazione per i test del piano 039).</summary>
// Req: SC-13
internal interface IAgentHttpClient
{
    /// <summary>GET su un percorso relativo al server; la risposta va liberata dal chiamante.</summary>
    Task<HttpResponseMessage> GetAsync(string relativePath, CancellationToken cancellationToken);
}

/// <summary>
/// Client HTTP per gli endpoint REST dell'agente (<c>/agent/catalog</c>, <c>/agent/media</c>; usato dal piano 039):
/// stesso validatore TLS dell'hub, nessun redirect o proxy, token solo nell'intestazione <c>Authorization: Bearer</c>.
/// </summary>
// Req: SC-13
internal sealed class AgentHttpClient : IAgentHttpClient, IDisposable
{
    private readonly ServerTrust _trust;
    private readonly ITokenStore _tokens;
    private readonly IAgentHttpHandlerFactory _handlers;
    private readonly Lock _lock = new();
    private HttpClient? _client;

    public AgentHttpClient(ServerTrust trust, ITokenStore tokens, IAgentHttpHandlerFactory handlers)
    {
        _trust = trust;
        _tokens = tokens;
        _handlers = handlers;
    }

    /// <summary>GET autenticato su un percorso relativo al server. Lancia <see cref="InvalidOperationException"/> se la postazione non e' registrata.</summary>
    public async Task<HttpResponseMessage> GetAsync(string relativePath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        var token = await _tokens.TryLoadAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Postazione non registrata.");
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(relativePath, UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await Client().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose() => _client?.Dispose();

    private HttpClient Client()
    {
        lock (_lock)
        {
            if (_client is null)
            {
                var server = _trust.ServerUri ?? throw new InvalidOperationException("Postazione non registrata.");
                _trust.Initialize();
                _client = new HttpClient(_handlers.Create(_trust.Validator), disposeHandler: true)
                {
                    BaseAddress = server,
                    Timeout = TimeSpan.FromSeconds(60),
                };
            }

            return _client;
        }
    }
}
