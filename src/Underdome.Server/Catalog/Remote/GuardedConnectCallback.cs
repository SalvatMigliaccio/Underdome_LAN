using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace Underdome.Server.Catalog.Remote;

/// <summary>Stato di un'importazione condiviso con <see cref="GuardedConnectCallback"/> tramite
/// <see cref="HttpRequestMessage.Options"/>: salto corrente e IP effettivamente connesso.</summary>
// Req: D-35, NF-06
public sealed class RemoteFetchConnectionInfo
{
    public static readonly HttpRequestOptionsKey<RemoteFetchConnectionInfo> OptionsKey = new("Underdome.RemoteFetch");

    private string? _remoteAddress;

    /// <summary>Numero del salto corrente (0 = indirizzo iniziale).</summary>
    public int Hop { get; set; }

    /// <summary>Ultimo IP validato a cui ci si e' connessi.</summary>
    public string? RemoteAddress
    {
        get => Volatile.Read(ref _remoteAddress);
        set => Volatile.Write(ref _remoteAddress, value);
    }
}

/// <summary>
/// <c>SocketsHttpHandler.ConnectCallback</c> dell'importazione remota (piano 048, par. 5.4): il cuore della protezione da
/// SSRF e DNS rebinding. Per ogni nuova connessione risolve una sola volta il nome, rifiuta l'intera connessione se anche
/// un solo indirizzo e' vietato e si connette solo a un IP gia' validato, senza risolverlo di nuovo. Il TLS lo fa poi
/// <c>SocketsHttpHandler</c> con SNI e validazione del certificato sull'hostname originale.
/// </summary>
// Req: D-35, SC-13, SV-04
public sealed class GuardedConnectCallback
{
    private const int MaxRememberedEndpoints = 256;

    private readonly IDnsResolver _dns;
    private readonly ISocketConnector _connector;
    private readonly ILocalNetworkAddresses _localNetworks;
    private readonly IOptionsMonitor<RemoteFetchOptions> _options;
    private readonly ILogger<GuardedConnectCallback> _logger;

    // Per le connessioni riusate dal pool il callback non viene richiamato: si ricorda l'ultimo IP validato per host:porta
    // solo per l'audit (la connessione riusata era gia' stata validata).
    private readonly ConcurrentDictionary<string, string> _lastAddressByEndpoint = new(StringComparer.Ordinal);

    public GuardedConnectCallback(
        IDnsResolver dns,
        ISocketConnector connector,
        ILocalNetworkAddresses localNetworks,
        IOptionsMonitor<RemoteFetchOptions> options,
        ILogger<GuardedConnectCallback> logger)
    {
        _dns = dns;
        _connector = connector;
        _localNetworks = localNetworks;
        _options = options;
        _logger = logger;
    }

    /// <summary>Firma di <c>SocketsHttpHandler.ConnectCallback</c>.</summary>
    public ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ConnectAsync(context.DnsEndPoint, context.InitialRequestMessage, cancellationToken);
    }

    /// <summary>Logica del callback, invocabile dai test senza un <see cref="SocketsHttpConnectionContext"/>.</summary>
    public async ValueTask<Stream> ConnectAsync(DnsEndPoint endpoint, HttpRequestMessage? request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var options = _options.CurrentValue;
        var info = request is not null && request.Options.TryGetValue(RemoteFetchConnectionInfo.OptionsKey, out var i) ? i : null;
        var host = endpoint.Host.Trim('[', ']').TrimEnd('.').ToLowerInvariant();
        var hop = info?.Hop ?? 0;

        // Difesa in profondita': la porta e' gia' controllata da RemoteUrlValidator.
        if (!options.AllowedPorts.Contains(endpoint.Port))
        {
            throw new RemoteFetchException(RemoteFetchError.PortNotAllowed);
        }

        // 1. IP letterale usato cosi' com'e', altrimenti una sola risoluzione DNS per connessione.
        IPAddress[] resolved;
        bool isLiteral;
        if (IPAddress.TryParse(host, out var literal))
        {
            resolved = [literal];
            isLiteral = true;
        }
        else
        {
            resolved = await _dns.ResolveAsync(host, options.AllowIpv6, cancellationToken).ConfigureAwait(false) ?? [];
            isLiteral = false;
        }

        // 2. Anche un solo indirizzo vietato rifiuta tutta la connessione, senza filtrare.
        var policy = new EgressAddressPolicy(options, _localNetworks.GetLocalNetworks());
        var candidates = new List<IPAddress>(resolved.Length);
        foreach (var raw in resolved)
        {
            var address = EgressAddressPolicy.Normalize(raw);
            if (address.AddressFamily == AddressFamily.InterNetworkV6 && !options.AllowIpv6 && !isLiteral)
            {
                // IPv6 disattivato (Q82): i record AAAA non si usano mai.
                continue;
            }

            if (!policy.IsAllowed(address))
            {
                CatalogLog.RemoteMediaBlockedAddress(_logger, host, address.ToString(), hop);
                throw new RemoteFetchException(RemoteFetchError.AddressNotAllowed);
            }

            if (!candidates.Contains(address))
            {
                candidates.Add(address);
            }
        }

        if (candidates.Count == 0)
        {
            throw new RemoteFetchException(RemoteFetchError.DnsFailed);
        }

        // 3. Connessione solo agli indirizzi validati, ciascuno con il proprio timeout.
        SocketException? lastError = null;
        foreach (var address in candidates)
        {
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attempt.CancelAfter(TimeSpan.FromSeconds(options.ConnectTimeoutSeconds));
            try
            {
                var stream = await _connector.ConnectAsync(new IPEndPoint(address, endpoint.Port), attempt.Token).ConfigureAwait(false);
                var text = address.ToString();
                if (info is not null)
                {
                    info.RemoteAddress = text;
                }

                if (_lastAddressByEndpoint.Count >= MaxRememberedEndpoints)
                {
                    _lastAddressByEndpoint.Clear();
                }

                _lastAddressByEndpoint[EndpointKey(host, endpoint.Port)] = text;
                return stream;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = new SocketException((int)SocketError.TimedOut);
            }
            catch (SocketException ex)
            {
                lastError = ex;
            }
        }

        throw lastError ?? new SocketException((int)SocketError.HostUnreachable);
    }

    /// <summary>Ultimo IP validato e connesso per un host e una porta (per l'audit delle connessioni riusate).</summary>
    public string? GetLastConnectedAddress(string host, int port)
        => _lastAddressByEndpoint.TryGetValue(EndpointKey(host, port), out var address) ? address : null;

    private static string EndpointKey(string host, int port)
        => host.ToLowerInvariant() + ":" + port.ToString(CultureInfo.InvariantCulture);
}
