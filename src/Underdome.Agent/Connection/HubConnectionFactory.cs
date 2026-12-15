using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Http.Connections.Client;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Tls;

namespace Underdome.Agent.Connection;

/// <summary>Crea la connessione all'hub; astratta per i test con il trasporto di <c>TestServer</c> (piano 037, par. 5.2).</summary>
internal interface IHubConnectionFactory
{
    HubConnection Create(Uri hubUri, Func<Task<string?>> accessTokenProvider);
}

/// <summary>
/// Solo WebSocket su HTTPS, senza negoziazione; il token passa da <c>AccessTokenProvider</c>, che il client .NET mette
/// nell'intestazione <c>Authorization</c> (mai in query string, docs/04 par. 4); certificato verificato con la CA fissata.
/// </summary>
// Req: SC-13, AG-02
internal sealed class HubConnectionFactory : IHubConnectionFactory
{
    private readonly ServerTrust _trust;

    public HubConnectionFactory(ServerTrust trust)
    {
        _trust = trust;
    }

    public HubConnection Create(Uri hubUri, Func<Task<string?>> accessTokenProvider) =>
        new HubConnectionBuilder()
            .WithUrl(hubUri, options => Configure(options, accessTokenProvider, _trust.Validator))
            .Build();

    /// <summary>Opzioni del trasporto (separate per i test).</summary>
    internal static void Configure(HttpConnectionOptions options, Func<Task<string?>> accessTokenProvider, ServerCertificateValidator validator)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(validator);
        options.Transports = HttpTransportType.WebSockets;
        options.SkipNegotiation = true;
        options.AccessTokenProvider = accessTokenProvider;
        options.UseDefaultCredentials = false;
        options.Proxy = null;
        options.WebSocketConfiguration = ws =>
        {
            ws.RemoteCertificateValidationCallback = validator.Validate;
            ws.Proxy = null;
        };

        // Con SkipNegotiation non ci sono richieste HTTP; se ci fossero, stessa verifica del certificato.
        options.HttpMessageHandlerFactory = handler =>
        {
            if (handler is HttpClientHandler client)
            {
                client.AllowAutoRedirect = false;
                client.ServerCertificateCustomValidationCallback = (_, certificate, chain, errors) => validator.Validate(certificate, chain, errors);
            }

            return handler;
        };
    }
}

/// <summary>Attese tra i tentativi di collegamento: <c>Agent:Reconnect:DelaysSeconds</c>, poi l'ultima per sempre.</summary>
// Req: AG-02
internal sealed class ReconnectPolicy
{
    private readonly int[] _delays;

    public ReconnectPolicy(IOptions<AgentOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _delays = [.. options.Value.Reconnect.DelaysSeconds];
    }

    /// <summary>Attesa piu' lunga (per token rifiutato e protocollo non supportato).</summary>
    public TimeSpan Slowest => TimeSpan.FromSeconds(_delays.Max());

    /// <summary>Attesa prima del tentativo numero <paramref name="attempt"/> (0 = primo nuovo tentativo).</summary>
    public TimeSpan Delay(int attempt) => TimeSpan.FromSeconds(_delays[Math.Min(Math.Max(attempt, 0), _delays.Length - 1)]);
}
