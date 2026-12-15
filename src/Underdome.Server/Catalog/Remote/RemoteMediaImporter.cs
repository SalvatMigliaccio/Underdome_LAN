using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Authentication;
using Microsoft.Extensions.Options;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Catalog.Remote;

/// <summary>
/// Importatore di immagini da indirizzo https (piano 048, par. 5.6; D-35). Redirect seguiti a mano e ri-validati a ogni
/// salto; ogni nuova connessione passa da <see cref="GuardedConnectCallback"/>; il corpo passa dalle stesse verifiche dei
/// caricamenti (<see cref="IMediaStorageService"/>). Audit di ogni esito; mai query, frammento o corpo in log e audit.
/// </summary>
// Req: D-35, PN-10, FE-11, SC-13, SV-04, NF-06, NF-09, NF-10
public sealed class RemoteMediaImporter : IRemoteMediaImporter
{
    /// <summary>Nome del <c>HttpClient</c> dedicato registrato con <c>IHttpClientFactory</c>.</summary>
    public const string HttpClientName = "RemoteMedia";

    /// <summary>Solo formati supportati, niente <c>image/avif</c> ne' <c>*/*</c> (Q80).</summary>
    public const string AcceptHeaderValue = "image/webp,image/png,image/jpeg;q=0.9";

    private static readonly HashSet<string> NotAnImageTypes = new(StringComparer.Ordinal)
    {
        "application/json",
        "application/xml",
        "application/xhtml+xml",
    };

    private static readonly HashSet<string> UnsupportedImageTypes = new(StringComparer.Ordinal)
    {
        "image/svg+xml",
        "image/gif",
        "image/avif",
        "image/bmp",
        "image/x-icon",
        "image/vnd.microsoft.icon",
        "image/heic",
        "image/heif",
        "image/tiff",
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IMediaStorageService _storage;
    private readonly IAuditWriter _audit;
    private readonly UnderdomeDbContext _db;
    private readonly ILocalNetworkAddresses _localNetworks;
    private readonly GuardedConnectCallback _connectCallback;
    private readonly RemoteFetchGate _gate;
    private readonly IOptionsMonitor<RemoteFetchOptions> _options;
    private readonly CatalogOptions _catalogOptions;
    private readonly TimeProvider _time;
    private readonly ILogger<RemoteMediaImporter> _logger;

    public RemoteMediaImporter(
        IHttpClientFactory httpClientFactory,
        IMediaStorageService storage,
        IAuditWriter audit,
        UnderdomeDbContext db,
        ILocalNetworkAddresses localNetworks,
        GuardedConnectCallback connectCallback,
        RemoteFetchGate gate,
        IOptionsMonitor<RemoteFetchOptions> options,
        IOptions<CatalogOptions> catalogOptions,
        TimeProvider time,
        ILogger<RemoteMediaImporter> logger)
    {
        ArgumentNullException.ThrowIfNull(catalogOptions);
        _httpClientFactory = httpClientFactory;
        _storage = storage;
        _audit = audit;
        _db = db;
        _localNetworks = localNetworks;
        _connectCallback = connectCallback;
        _gate = gate;
        _options = options;
        _catalogOptions = catalogOptions.Value;
        _time = time;
        _logger = logger;
    }

    public async Task<RemoteImportResult> ImportAsync(string? url, Guid operatorId, CancellationToken requestAborted)
    {
        requestAborted.ThrowIfCancellationRequested();
        var options = _options.CurrentValue;
        var state = new ImportState();

        // 1. Funzione disattivata.
        if (!options.Enabled)
        {
            return await FailAsync(RemoteFetchError.RemoteFetchDisabled, state, operatorId, requestAborted).ConfigureAwait(false);
        }

        // 2. Posto nel semaforo, senza attendere.
        if (!_gate.TryEnter())
        {
            CatalogLog.RemoteFetchBusy(_logger);
            return await FailAsync(RemoteFetchError.Busy, state, operatorId, requestAborted, logged: true).ConfigureAwait(false);
        }

        try
        {
            // 3. Nessuna rete.
            if (!_localNetworks.IsNetworkAvailable())
            {
                return await FailAsync(RemoteFetchError.NoInternet, state, operatorId, requestAborted).ConfigureAwait(false);
            }

            // 4. Validazione dell'indirizzo, senza DNS ne' connessioni.
            var policy = new EgressAddressPolicy(options, _localNetworks.GetLocalNetworks());
            var check = RemoteUrlValidator.Validate(url, baseUri: null, options, policy);
            state.SourceHost = check.Host;
            state.SourcePath = check.SafePath;
            state.FinalHost = check.Host;
            if (!check.IsValid)
            {
                LogBlockedLiteral(check, 0);
                return await FailAsync(check.Error ?? RemoteFetchError.InvalidUrl, state, operatorId, requestAborted, logged: check.BlockedAddress is not null).ConfigureAwait(false);
            }

            // 5. Timeout totale: DNS, connessione, redirect e lettura del corpo.
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(options.TotalTimeoutSeconds), _time);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(requestAborted, timeoutCts.Token);
            try
            {
                return await FetchAsync(check, options, policy, state, operatorId, linkedCts.Token, requestAborted).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (requestAborted.IsCancellationRequested)
            {
                // Richiesta annullata dal pannello: nessun audit di fallimento.
                throw;
            }
            catch (Exception) when (timeoutCts.IsCancellationRequested && !requestAborted.IsCancellationRequested)
            {
                return await FailAsync(RemoteFetchError.Timeout, state, operatorId, requestAborted).ConfigureAwait(false);
            }
            catch (Exception ex) when (MapException(ex) is { } mapped)
            {
                return await FailAsync(mapped, state, operatorId, requestAborted, logged: mapped == RemoteFetchError.AddressNotAllowed).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Traduce le eccezioni di rete nei codici del piano (par. 5.6, punto 9); <c>null</c> se non e' un errore di rete.</summary>
    public static RemoteFetchError? MapException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        for (var e = exception; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case RemoteFetchException remote:
                    return remote.Error;
                case AuthenticationException:
                    return RemoteFetchError.TlsFailed;
                case SocketException socket:
                    return socket.SocketErrorCode switch
                    {
                        SocketError.HostNotFound or SocketError.NoData => RemoteFetchError.DnsFailed,
                        SocketError.TryAgain or SocketError.NetworkUnreachable or SocketError.NetworkDown or SocketError.HostUnreachable
                            => RemoteFetchError.NoInternet,
                        _ => RemoteFetchError.ConnectionFailed,
                    };
            }
        }

        return exception switch
        {
            HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => RemoteFetchError.DnsFailed,
            HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => RemoteFetchError.TlsFailed,
            HttpRequestException or IOException or NetworkInformationException => RemoteFetchError.ConnectionFailed,
            _ => null,
        };
    }

    private async Task<RemoteImportResult> FetchAsync(
        RemoteUrlCheck initial,
        RemoteFetchOptions options,
        EgressAddressPolicy policy,
        ImportState state,
        Guid operatorId,
        CancellationToken cancellationToken,
        CancellationToken requestAborted)
    {
        var client = _httpClientFactory.CreateClient(HttpClientName);
        var info = new RemoteFetchConnectionInfo();
        var current = initial.Uri!;
        var redirects = 0;

        // 6. Redirect seguiti a mano: ogni salto ri-applica la validazione e passa di nuovo dal ConnectCallback.
        while (true)
        {
            info.Hop = redirects;
            using var request = CreateRequest(current, options, info);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;

            if (status is 301 or 302 or 303 or 307 or 308)
            {
                var location = response.Headers.Location;
                if (location is null)
                {
                    state.HttpStatus = status;
                    return await FailAsync(RemoteFetchError.HttpError, state, operatorId, requestAborted).ConfigureAwait(false);
                }

                if (redirects >= options.MaxRedirects)
                {
                    return await FailAsync(RemoteFetchError.TooManyRedirects, state, operatorId, requestAborted).ConfigureAwait(false);
                }

                var next = RemoteUrlValidator.Validate(location.OriginalString, current, options, policy);
                if (next.Host is not null)
                {
                    state.FinalHost = next.Host;
                }

                if (!next.IsValid)
                {
                    LogBlockedLiteral(next, redirects + 1);
                    return await FailAsync(next.Error ?? RemoteFetchError.InvalidUrl, state, operatorId, requestAborted, logged: next.BlockedAddress is not null).ConfigureAwait(false);
                }

                redirects++;
                state.RedirectCount = redirects;
                current = next.Uri!;
                continue;
            }

            if (status != 200)
            {
                state.HttpStatus = status;
                return await FailAsync(RemoteFetchError.HttpError, state, operatorId, requestAborted).ConfigureAwait(false);
            }

            // 7. Controlli sugli header prima di leggere il corpo.
            var contentLength = response.Content.Headers.ContentLength;
            if (contentLength > _catalogOptions.MaxMediaBytes)
            {
                return await FailAsync(RemoteFetchError.TooLarge, state, operatorId, requestAborted).ConfigureAwait(false);
            }

            var mediaType = response.Content.Headers.ContentType?.MediaType?.Trim().ToLowerInvariant();
            if (mediaType is not null)
            {
                if (mediaType.StartsWith("text/", StringComparison.Ordinal) || NotAnImageTypes.Contains(mediaType))
                {
                    return await FailAsync(RemoteFetchError.NotAnImage, state, operatorId, requestAborted).ConfigureAwait(false);
                }

                if (UnsupportedImageTypes.Contains(mediaType))
                {
                    return await FailAsync(RemoteFetchError.UnsupportedFormat, state, operatorId, requestAborted).ConfigureAwait(false);
                }
            }

            // 8. Stesse verifiche dei caricamenti: lettura limitata in streaming, tipo dal contenuto, SHA-256, deduplica.
            var provenance = new RemoteMediaProvenance(
                state.SourceHost ?? string.Empty,
                state.SourcePath ?? string.Empty,
                state.FinalHost ?? string.Empty,
                redirects,
                info.RemoteAddress ?? _connectCallback.GetLastConnectedAddress(RemoteUrlValidator.NormalizeHost(current), current.Port));

            var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (body.ConfigureAwait(false))
            {
                var saved = await _storage.SaveAsync(body, contentLength, operatorId, MediaSource.Remote(provenance), cancellationToken).ConfigureAwait(false);
                switch (saved.Status)
                {
                    case MediaUploadStatus.Saved when saved.File is not null:
                        if (saved.WasDeduplicated)
                        {
                            await _audit.WriteAsync(
                                Actor.Operator(operatorId),
                                AuditActions.MediaFetchedFromUrl,
                                "MediaFile",
                                saved.File.Id.ToString(),
                                MediaStorageService.BuildRemoteAuditDetails(saved.File, provenance, deduplicated: true),
                                requestAborted).ConfigureAwait(false);
                        }

                        CatalogLog.RemoteMediaFetched(_logger, provenance.SourceHost, saved.File.Sha256, saved.File.SizeBytes, redirects);
                        return RemoteImportResult.Success(saved.File, saved.WasDeduplicated);
                    case MediaUploadStatus.PayloadTooLarge:
                        return await FailAsync(RemoteFetchError.TooLarge, state, operatorId, requestAborted).ConfigureAwait(false);
                    default:
                        return await FailAsync(RemoteFetchError.UnsupportedFormat, state, operatorId, requestAborted).ConfigureAwait(false);
                }
            }
        }
    }

    private static HttpRequestMessage CreateRequest(Uri uri, RemoteFetchOptions options, RemoteFetchConnectionInfo info)
    {
        // Solo tre header: mai Cookie, Authorization, Referer o header del pannello.
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("User-Agent", options.UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", AcceptHeaderValue);
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        request.Options.Set(RemoteFetchConnectionInfo.OptionsKey, info);
        return request;
    }

    private void LogBlockedLiteral(RemoteUrlCheck check, int hop)
    {
        if (check.BlockedAddress is not null)
        {
            CatalogLog.RemoteMediaBlockedAddress(_logger, check.Host ?? "(invalid)", check.BlockedAddress.ToString(), hop);
        }
    }

    private async Task<RemoteImportResult> FailAsync(
        RemoteFetchError error,
        ImportState state,
        Guid operatorId,
        CancellationToken requestAborted,
        bool logged = false)
    {
        var code = RemoteFetchErrors.Code(error);
        var host = state.SourceHost ?? "(invalid)";
        if (!logged)
        {
            if (IsUpstreamError(error))
            {
                CatalogLog.RemoteMediaUpstreamError(_logger, host, code, state.HttpStatus);
            }
            else
            {
                CatalogLog.RemoteMediaRejected(_logger, host, code);
            }
        }

        // Un MediaFile rimasto in sospeso (per esempio annullato a meta' del salvataggio) non va salvato con l'audit.
        _db.ChangeTracker.Clear();
        await _audit.WriteAsync(
            Actor.Operator(operatorId),
            AuditActions.MediaFetchFailed,
            "RemoteMedia",
            host,
            new
            {
                code,
                sourceHost = state.SourceHost,
                sourcePath = state.SourcePath,
                finalHost = state.FinalHost,
                redirectCount = state.RedirectCount,
                httpStatus = state.HttpStatus,
            },
            requestAborted).ConfigureAwait(false);

        return RemoteImportResult.Failure(error, error == RemoteFetchError.HttpError ? state.HttpStatus : null);
    }

    private static bool IsUpstreamError(RemoteFetchError error) => error is RemoteFetchError.HttpError
        or RemoteFetchError.TooManyRedirects
        or RemoteFetchError.DnsFailed
        or RemoteFetchError.TlsFailed
        or RemoteFetchError.ConnectionFailed
        or RemoteFetchError.NoInternet
        or RemoteFetchError.Timeout;

    private sealed class ImportState
    {
        public string? SourceHost { get; set; }

        public string? SourcePath { get; set; }

        public string? FinalHost { get; set; }

        public int RedirectCount { get; set; }

        public int? HttpStatus { get; set; }
    }
}
