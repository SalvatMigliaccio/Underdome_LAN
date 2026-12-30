using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Agents;
using Underdome.Server.Panel.Endpoints;
using Underdome.Server.Persistence;

namespace Underdome.Server.Agents;

/// <summary>Costruzione coerente di <see cref="StationConfig"/> e invio di <c>ConfigChanged</c>
/// agli agenti online (piano 020, par. 5.1; PN-12, PN-13, TR-01, TR-07, NF-09).</summary>
// Req: PN-12, PN-13, TR-01, TR-07, FE-07, NF-09
public interface IStationConfigBuilder
{
    Task<StationConfig> BuildAsync(Guid stationId, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<StationConfig> BuildAsync(
        Guid stationId,
        Guid profileId,
        int stationNumber,
        string displayName,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task NotifyStationAsync(Guid stationId, DateTimeOffset? asOf = null, CancellationToken cancellationToken = default);

    Task NotifyStationsAsync(IReadOnlyCollection<Guid> stationIds, DateTimeOffset? asOf = null, CancellationToken cancellationToken = default);

    Task NotifyAllOnlineAsync(DateTimeOffset? asOf = null, CancellationToken cancellationToken = default);
}

/// <summary>Implementazione condivisa da <see cref="AgentHub"/> e dagli endpoint di configurazione del pannello.</summary>
// Req: PN-12, PN-13, TR-01, TR-07, FE-07, NF-09
public sealed class StationConfigBuilder : IStationConfigBuilder
{
    private readonly UnderdomeDbContext _db;
    private readonly ISettingsStore _settings;
    private readonly IAgentConnectionRegistry _connections;
    private readonly IHubContext<AgentHub, IAgentClient> _agentHub;
    private readonly AgentOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<StationConfigBuilder> _logger;

    public StationConfigBuilder(
        UnderdomeDbContext db,
        ISettingsStore settings,
        IAgentConnectionRegistry connections,
        IHubContext<AgentHub, IAgentClient> agentHub,
        IOptions<AgentOptions> options,
        TimeProvider time,
        ILogger<StationConfigBuilder> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _db = db;
        _settings = settings;
        _connections = connections;
        _agentHub = agentHub;
        _options = options.Value;
        _time = time;
        _logger = logger;
    }

    public async Task<StationConfig> BuildAsync(Guid stationId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var station = await _db.Stations.AsNoTracking()
            .Where(s => s.Id == stationId)
            .Select(s => new { s.ProfileId, s.Number, s.DisplayName })
            .SingleAsync(cancellationToken)
            .ConfigureAwait(false);

        return await BuildAsync(stationId, station.ProfileId, station.Number, station.DisplayName, now, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<StationConfig> BuildAsync(
        Guid stationId,
        Guid profileId,
        int stationNumber,
        string displayName,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var rate = await _db.StationRates.AsNoTracking()
            .Where(r => r.StationId == stationId && r.EffectiveFrom <= now)
            .OrderByDescending(r => r.EffectiveFrom)
            .ThenByDescending(r => r.Id)
            .Select(r => (long?)r.CentsPerHour)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException($"TR-01: nessuna tariffa in vigore per la postazione {stationNumber}.");

        var profile = await _db.StationProfiles.AsNoTracking()
            .SingleAsync(p => p.Id == profileId, cancellationToken)
            .ConfigureAwait(false);

        var minimum = await _settings.GetIntAsync(SettingKeys.BillingMinimumMinutes, cancellationToken)
            .ConfigureAwait(false);

        return new StationConfig(
            stationNumber,
            displayName,
            profile.Name,
            profile.OverlayCombo,
            rate,
            minimum,
            _options.HeartbeatIntervalSeconds,
            ParseExcludedInputDevices(profile.Id, profile.ExcludedInputDevicesJson));
    }

    /// <summary>Legge l'elenco dei dispositivi esclusi del profilo (piano 057, par. 5.2). Non lancia mai: JSON non valido
    /// o <c>null</c> diventa un elenco vuoto; voci vuote scartate, voci oltre <see cref="ConfigEndpoints.MaxExcludedDevicesCount"/>
    /// o piu' lunghe di <see cref="ConfigEndpoints.MaxExcludedDeviceLength"/> scartate. Il log non contiene mai il JSON.</summary>
    // Req: FE-07, PN-13, NF-04, NF-09
    private List<string> ParseExcludedInputDevices(Guid profileId, string? json)
    {
        List<string?>? raw;
        try
        {
            raw = string.IsNullOrWhiteSpace(json)
                ? null
                : JsonSerializer.Deserialize<List<string?>>(json, JsonDefaults.Options);
        }
        catch (JsonException)
        {
            raw = null;
        }

        if (raw is null)
        {
            AgentsLog.StationProfileExcludedDevicesInvalid(_logger, profileId, "json");
            return [];
        }

        var result = new List<string>(Math.Min(raw.Count, ConfigEndpoints.MaxExcludedDevicesCount));
        var discarded = false;
        foreach (var entry in raw)
        {
            var trimmed = entry?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                continue;
            }

            if (trimmed.Length > ConfigEndpoints.MaxExcludedDeviceLength || result.Count >= ConfigEndpoints.MaxExcludedDevicesCount)
            {
                discarded = true;
                continue;
            }

            result.Add(trimmed);
        }

        if (discarded)
        {
            AgentsLog.StationProfileExcludedDevicesInvalid(_logger, profileId, "limits");
        }

        return result;
    }

    public async Task NotifyStationAsync(Guid stationId, DateTimeOffset? asOf = null, CancellationToken cancellationToken = default)
    {
        if (_connections.Find(stationId) is null)
        {
            return;
        }

        await SendConfigAsync(stationId, asOf ?? _time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
    }

    public async Task NotifyStationsAsync(
        IReadOnlyCollection<Guid> stationIds,
        DateTimeOffset? asOf = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stationIds);
        if (stationIds.Count == 0)
        {
            return;
        }

        var now = asOf ?? _time.GetUtcNow();
        foreach (var stationId in stationIds)
        {
            if (_connections.Find(stationId) is not null)
            {
                await SendConfigAsync(stationId, now, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public async Task NotifyAllOnlineAsync(DateTimeOffset? asOf = null, CancellationToken cancellationToken = default)
    {
        var online = _connections.Snapshot();
        if (online.Count == 0)
        {
            return;
        }

        var now = asOf ?? _time.GetUtcNow();
        foreach (var connection in online)
        {
            await SendConfigAsync(connection.StationId, now, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SendConfigAsync(Guid stationId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            var config = await BuildAsync(stationId, now, cancellationToken).ConfigureAwait(false);
            await _agentHub.Clients.Group("station:" + stationId).ConfigChanged(config).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Errore SignalR non deve mai far fallire la mutazione HTTP dopo il commit DB.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            AgentsLog.ConfigNotificationFailed(_logger, stationId, ex);
        }
    }
}
