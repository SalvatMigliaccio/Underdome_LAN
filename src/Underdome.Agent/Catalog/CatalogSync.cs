using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Connection;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Contracts.Agents;
using Underdome.Domain.Catalog;

namespace Underdome.Agent.Catalog;

/// <summary>Esito della validazione di una voce ricevuta dal server.</summary>
internal sealed record CatalogItemValidation(CachedCatalogItem? Item, string? Error, IReadOnlyList<string> InvalidMatchers, bool GameWithoutMatcher);

/// <summary>
/// Validazione difensiva delle voci di <c>GET /agent/catalog</c> (piano 039, par. 5.1): stessi limiti del server (piano 019),
/// comando ricontrollato con <see cref="LaunchCommandShape"/>, matcher con <see cref="ExecutableMatcher.TryParse"/>. Funzione pura.
/// </summary>
// Req: AG-07, AG-09, SC-13
internal static class CatalogItemValidator
{
    public const int MaxNameLength = 100;
    public const int MaxDescriptionLength = 200;
    public const int MaxRowLength = 32;
    public const int MaxMatchers = 10;

    public static CatalogItemValidation Validate(AgentCatalogItem? item)
    {
        if (item is null)
        {
            return Invalid("The item is null.");
        }

        if (item.Id == Guid.Empty)
        {
            return Invalid("The item id is empty.");
        }

        if (!IsText(item.Name, 1, MaxNameLength) || item.Name.Trim().Length == 0)
        {
            return Invalid("The name is missing, too long or contains control characters.");
        }

        if (!Enum.IsDefined(item.Kind) || !Enum.IsDefined(item.Launcher))
        {
            return Invalid("Unknown kind or launcher.");
        }

        if (!LaunchCommandShape.IsValid(item.LaunchCommand, item.LaunchArguments, out _, out var launchError))
        {
            return Invalid(launchError!);
        }

        if (!IsText(item.Description, 0, MaxDescriptionLength) || !IsText(item.Row, 1, MaxRowLength) || item.Row.Trim().Length == 0)
        {
            return Invalid("The description or the row is not valid.");
        }

        if ((item.CoverSha256 is not null && !MediaCache.IsValidSha256(item.CoverSha256))
            || (item.LogoSha256 is not null && !MediaCache.IsValidSha256(item.LogoSha256)))
        {
            return Invalid("An image hash is not a lowercase SHA-256.");
        }

        var raw = item.ExecutableMatchers ?? [];
        if (raw.Count > MaxMatchers)
        {
            return Invalid("Too many executable matchers.");
        }

        var valid = new List<string>();
        var parsed = new List<ExecutableMatcher>();
        var invalid = new List<string>();
        foreach (var value in raw)
        {
            if (ExecutableMatcher.TryParse(value, out var matcher, out var error))
            {
                valid.Add(value);
                parsed.Add(matcher);
            }
            else
            {
                invalid.Add(error ?? "invalid");
            }
        }

        var cleaned = item with { ExecutableMatchers = valid };
        var gameWithoutMatcher = item.Kind == CatalogItemKind.Game && parsed.Count == 0;
        return new CatalogItemValidation(new CachedCatalogItem(cleaned, parsed, false, null), null, invalid, gameWithoutMatcher);
    }

    private static CatalogItemValidation Invalid(string error) => new(null, error, [], false);

    private static bool IsText(string? value, int min, int max) =>
        value is not null && value.Length >= min && value.Length <= max && !value.Any(char.IsControl);
}

/// <summary>
/// Sincronizzazione del catalogo assegnato alla postazione (piano 039, par. 5.1): all'avvio se la cache è vuota, dopo ogni
/// <c>Hello</c> con una versione diversa e a ogni <c>CatalogChanged</c> (tutti tramite <see cref="ServerDataStore.CatalogOutdated"/>).
/// Una sola sincronizzazione alla volta; le richieste ravvicinate si fondono. Nessuna scansione del disco (D-33).
/// </summary>
// Req: FE-09, FE-11, AG-07, AG-09, SC-13, D-33
internal sealed class CatalogSync : BackgroundService
{
    private readonly IAgentHttpClient _http;
    private readonly ICatalogStore _store;
    private readonly IMediaCache _media;
    private readonly ServerDataStore _serverData;
    private readonly IAlertReporter _alerts;
    private readonly AgentOptions _options;
    private readonly ILogger<CatalogSync> _logger;
    private readonly Channel<long> _requests = Channel.CreateBounded<long>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly HashSet<(long Version, Guid Item, string Code)> _warned = [];

    public CatalogSync(
        IAgentHttpClient http,
        ICatalogStore store,
        IMediaCache media,
        ServerDataStore serverData,
        IAlertReporter alerts,
        IOptions<AgentOptions> options,
        ILogger<CatalogSync> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _http = http;
        _store = store;
        _media = media;
        _serverData = serverData;
        _alerts = alerts;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Chiede una sincronizzazione (si fonde con quelle già in attesa).</summary>
    public void Request(long serverVersion) => _requests.Writer.TryWrite(serverVersion);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _serverData.CatalogOutdated += OnCatalogOutdated;
        return base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _serverData.CatalogOutdated -= OnCatalogOutdated;
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Una sincronizzazione completa. Vero se il catalogo è stato salvato.</summary>
    public async Task<bool> SyncAsync(CancellationToken cancellationToken)
    {
        AgentCatalogResponse? catalog;
        try
        {
            catalog = await DownloadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException
            or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            AgentLog.CatalogSyncFailed(_logger, ex.GetType().Name);
            return false;
        }

        if (catalog is null)
        {
            return false;
        }

        var items = new List<CachedCatalogItem>(catalog.Items.Count);
        var seen = new HashSet<Guid>();
        foreach (var raw in catalog.Items)
        {
            var result = CatalogItemValidator.Validate(raw);
            if (result.Item is null || !seen.Add(result.Item.Item.Id))
            {
                var id = raw?.Id ?? Guid.Empty;
                var reason = result.Error ?? "Duplicate item id.";
                WarnOnce(catalog.CatalogVersion, id, "invalid-catalog-item", $"Voce del catalogo {id} scartata: {reason}");
                continue;
            }

            if (result.InvalidMatchers.Count > 0)
            {
                WarnOnce(catalog.CatalogVersion, result.Item.Item.Id, "invalid-matcher", $"Voce del catalogo {result.Item.Item.Id}: {result.InvalidMatchers.Count} matcher non validi ignorati.");
            }

            if (result.GameWithoutMatcher)
            {
                WarnOnce(catalog.CatalogVersion, result.Item.Item.Id, "game-without-matcher", $"Gioco {result.Item.Item.Id} senza matcher validi: non può far partire il tempo.");
            }

            items.Add(result.Item);
        }

        // Prima le immagini (la shell le trova appena vede il nuovo catalogo), poi il catalogo, poi la pulizia dei file.
        var referenced = items
            .SelectMany(i => new[] { i.Item.CoverSha256, i.Item.LogoSha256 })
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();
        await _media.DownloadMissingAsync(referenced, cancellationToken).ConfigureAwait(false);
        await _store.ReplaceAsync(catalog.CatalogVersion, items, cancellationToken).ConfigureAwait(false);
        _media.Prune(referenced);
        AgentLog.CatalogSynced(_logger, catalog.CatalogVersion, items.Count, catalog.Items.Count - items.Count);
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _store.EnsureLoadedAsync(stoppingToken).ConfigureAwait(false);
            _media.PrepareDirectory();
            if (_store.Version == 0 && _store.Items.Count == 0)
            {
                Request(0);
            }

            await foreach (var _ in _requests.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await SyncAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
                {
                    AgentLog.CatalogSyncFailed(_logger, ex.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Arresto del servizio.
        }
    }

    private void OnCatalogOutdated(object? sender, long version) => Request(version);

    private async Task<AgentCatalogResponse?> DownloadAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(AgentProtocol.CatalogPath, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            AgentLog.CatalogSyncFailed(_logger, "http-" + (int)response.StatusCode);
            return null;
        }

        // Limite difensivo sulla risposta: 16 KiB per voce ammessa (le voci del server stanno ben sotto).
        var maxBytes = (long)_options.Catalog.MaxItems * 16 * 1024;
        if (response.Content.Headers.ContentLength is { } length && length > maxBytes)
        {
            Reject("La risposta del catalogo supera la dimensione massima.");
            return null;
        }

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[81_920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                {
                    Reject("La risposta del catalogo supera la dimensione massima.");
                    return null;
                }

                buffer.Write(chunk, 0, read);
            }

            AgentCatalogResponse? catalog;
            try
            {
                catalog = JsonSerializer.Deserialize<AgentCatalogResponse>(buffer.ToArray(), CatalogJson.Options);
            }
            catch (JsonException)
            {
                catalog = null;
            }

            if (catalog?.Items is null || catalog.CatalogVersion < 0)
            {
                Reject("Risposta del catalogo non valida.");
                return null;
            }

            if (catalog.Items.Count > _options.Catalog.MaxItems)
            {
                Reject($"Il catalogo ha piu' di {_options.Catalog.MaxItems} voci.");
                return null;
            }

            return catalog;
        }
    }

    private void Reject(string message)
    {
        AgentLog.CatalogSyncFailed(_logger, "invalid-catalog");
        _alerts.Report(AgentAlertType.AgentError, "invalid-catalog", message);
    }

    private void WarnOnce(long version, Guid item, string code, string message)
    {
        lock (_warned)
        {
            if (!_warned.Add((version, item, code)))
            {
                return;
            }
        }

        AgentLog.CatalogItemWarning(_logger, code, item);
        _alerts.Report(AgentAlertType.AgentError, code, message);
    }
}
