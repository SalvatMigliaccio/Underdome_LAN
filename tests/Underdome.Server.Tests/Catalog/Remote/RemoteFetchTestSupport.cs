using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Underdome.Server.Catalog.Remote;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Panel;
using Underdome.Server.Tests.Support;
using IPNetwork = System.Net.IPNetwork;

namespace Underdome.Server.Tests.Catalog.Remote;

/// <summary>DNS finto (piano 048): nessuna risoluzione reale, conta le chiamate.</summary>
internal sealed class FakeDnsResolver : IDnsResolver
{
    private readonly Func<string, int, IPAddress[]> _resolve;
    private int _calls;

    public FakeDnsResolver(Func<string, int, IPAddress[]> resolve)
    {
        _resolve = resolve;
    }

    public FakeDnsResolver(params string[] addresses)
        : this((_, _) => [.. addresses.Select(IPAddress.Parse)])
    {
    }

    public int Calls => Volatile.Read(ref _calls);

    public ConcurrentQueue<(string Host, bool AllowIpv6)> Requests { get; } = new();

    public Task<IPAddress[]> ResolveAsync(string host, bool allowIpv6, CancellationToken cancellationToken)
    {
        var call = Interlocked.Increment(ref _calls);
        Requests.Enqueue((host, allowIpv6));
        return Task.FromResult(_resolve(host, call));
    }

    /// <summary>Resolver che lancia l'eccezione indicata (per esempio <c>SocketException(HostNotFound)</c>).</summary>
    public static FakeDnsResolver Throwing(Exception exception) => new((_, _) => throw exception);
}

/// <summary>Connettore finto: registra gli indirizzi a cui si tenta di connettersi, senza aprire socket.</summary>
internal sealed class FakeSocketConnector : ISocketConnector
{
    private readonly Func<IPEndPoint, Stream> _connect;

    public FakeSocketConnector(Func<IPEndPoint, Stream>? connect = null)
    {
        _connect = connect ?? (_ => new MemoryStream());
    }

    public ConcurrentQueue<IPEndPoint> Attempts { get; } = new();

    public ValueTask<Stream> ConnectAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
    {
        Attempts.Enqueue(endpoint);
        return ValueTask.FromResult(_connect(endpoint));
    }
}

/// <summary>Reti locali finte: i test non dipendono dalle schede del PC di sviluppo.</summary>
internal sealed class FakeLocalNetworks : ILocalNetworkAddresses
{
    public FakeLocalNetworks(params string[] networks)
    {
        Networks = [.. networks.Select(IPNetwork.Parse)];
    }

    public List<IPNetwork> Networks { get; }

    public bool Available { get; set; } = true;

    public IReadOnlyList<IPNetwork> GetLocalNetworks() => Networks;

    public bool IsNetworkAvailable() => Available;
}

/// <summary>Gestore HTTP finto al posto del <c>SocketsHttpHandler</c>: nessuna richiesta esce dal processo.</summary>
internal sealed class FakeRemoteHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _respond;

    public FakeRemoteHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
    {
        _respond = respond;
    }

    public FakeRemoteHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : this((r, _) => Task.FromResult(respond(r)))
    {
    }

    public ConcurrentQueue<CapturedRequest> Requests { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Valori grezzi, cosi' come escono (aggiunti senza validazione dall'importatore).
        var headers = request.Headers.NonValidated.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase);
        Requests.Enqueue(new CapturedRequest(request.Method, request.RequestUri!, headers));
        return _respond(request, cancellationToken);
    }

    public static HttpResponseMessage Image(byte[] bytes, string? contentType)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = contentType is null ? null : new MediaTypeHeaderValue(contentType);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    public static HttpResponseMessage Redirect(int status, string? location)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent([]) };
        if (location is not null)
        {
            response.Headers.TryAddWithoutValidation("Location", location);
        }

        return response;
    }
}

internal sealed record CapturedRequest(HttpMethod Method, Uri Uri, IReadOnlyDictionary<string, string> Headers);

/// <summary>Flusso non posizionabile che conta i byte letti; puo' rallentare ogni lettura (timeout).</summary>
internal sealed class TrackingStream : Stream
{
    private readonly long _length;
    private readonly byte[]? _prefix;
    private readonly TimeSpan _delayPerRead;
    private readonly int _maxChunk;
    private long _position;

    public TrackingStream(long length, byte[]? prefix = null, TimeSpan delayPerRead = default, int maxChunk = 64 * 1024)
    {
        _length = length;
        _prefix = prefix;
        _delayPerRead = delayPerRead;
        _maxChunk = maxChunk;
    }

    public long BytesRead => Interlocked.Read(ref _position);

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_delayPerRead > TimeSpan.Zero)
        {
            await Task.Delay(_delayPerRead, cancellationToken);
        }

        return Fill(buffer.Span);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => Fill(buffer.AsSpan(offset, count));

    private int Fill(Span<byte> span)
    {
        var remaining = _length - _position;
        if (remaining <= 0)
        {
            return 0;
        }

        var n = (int)Math.Min(Math.Min(span.Length, _maxChunk), remaining);
        for (var i = 0; i < n; i++)
        {
            var pos = _position + i;
            span[i] = _prefix is not null && pos < _prefix.Length ? _prefix[pos] : (byte)0;
        }

        Interlocked.Add(ref _position, n);
        return n;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>Host di test per <c>POST /api/media/from-url</c>: reti locali sempre finte, DNS e connettore finti
/// (mai rete reale) e, se indicato, un gestore HTTP finto al posto del <c>SocketsHttpHandler</c>.</summary>
internal static class RemoteMediaTestHost
{
    public const string AdminPin = "123456";

    public static UnderdomeServerFactory Create(
        FakeRemoteHandler? handler = null,
        FakeDnsResolver? dns = null,
        FakeSocketConnector? connector = null,
        FakeLocalNetworks? localNetworks = null,
        IDictionary<string, string?>? settings = null)
    {
        var all = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            // Molte importazioni nello stesso test: il rate limit si prova a parte con il valore di appsettings.json.
            ["Catalog:RemoteFetch:RateLimit:PermitLimit"] = "1000",
        };
        if (settings is not null)
        {
            foreach (var (k, v) in settings)
            {
                all[k] = v;
            }
        }

        var factory = PanelAuthTestHost.Create(extraSettings: all);
        var effectiveDns = dns ?? new FakeDnsResolver((host, _) => throw new InvalidOperationException("DNS reale vietato nei test: " + host));
        var effectiveConnector = connector ?? new FakeSocketConnector(_ => throw new InvalidOperationException("Connessione reale vietata nei test."));
        var effectiveLocal = localNetworks ?? new FakeLocalNetworks();
        factory.WithServices(services =>
        {
            services.RemoveAll<IDnsResolver>();
            services.AddSingleton<IDnsResolver>(effectiveDns);
            services.RemoveAll<ISocketConnector>();
            services.AddSingleton<ISocketConnector>(effectiveConnector);
            services.RemoveAll<ILocalNetworkAddresses>();
            services.AddSingleton<ILocalNetworkAddresses>(effectiveLocal);
            if (handler is not null)
            {
                services.AddHttpClient(RemoteMediaImporter.HttpClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => handler);
            }
        });
        return factory;
    }

    public static async Task<(HttpClient Http, string Csrf, Guid OperatorId)> LoginAdminAsync(UnderdomeServerFactory factory)
    {
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", AdminPin, OperatorRole.Admin);
        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, AdminPin);
        return (http, csrf, admin.Id);
    }

    public static async Task<ImportResponse> PostFromUrlAsync(HttpClient http, string? csrf, string? url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/media/from-url")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { url }),
        };
        if (csrf is not null)
        {
            request.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
        }

        using var response = await http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        return new ImportResponse(response.StatusCode, body, response.Headers.Location?.ToString(), response.Headers.RetryAfter?.ToString());
    }

    public static RemoteFetchOptions ValidOptions() => new()
    {
        Enabled = true,
        AllowedPorts = [443],
        MaxRedirects = 3,
        ConnectTimeoutSeconds = 5,
        TotalTimeoutSeconds = 20,
        MaxUrlLength = 2048,
        MaxResponseHeadersKb = 64,
        UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)",
        AllowIpv6 = false,
        BlockedNetworks = [],
        BlockedHostSuffixes = ["localhost", "local", "lan", "home", "internal", "intranet", "corp", "localdomain", "home.arpa"],
        AllowedHostSuffixes = [],
        MaxConcurrentFetches = 2,
        RateLimit = new RemoteFetchRateLimitOptions { PermitLimit = 10, WindowSeconds = 60 },
    };

    public static string Port(int port) => port.ToString(CultureInfo.InvariantCulture);
}

internal sealed record ImportResponse(HttpStatusCode Status, string Body, string? Location, string? RetryAfter)
{
    public string? Code => TryGet("code");

    public string? Error => TryGet("error");

    public JsonElement Json
    {
        get
        {
            using var doc = JsonDocument.Parse(Body);
            return doc.RootElement.Clone();
        }
    }

    private string? TryGet(string property)
    {
        if (string.IsNullOrWhiteSpace(Body))
        {
            return null;
        }

        using var doc = JsonDocument.Parse(Body);
        return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(property, out var value)
            ? value.GetString()
            : null;
    }
}
