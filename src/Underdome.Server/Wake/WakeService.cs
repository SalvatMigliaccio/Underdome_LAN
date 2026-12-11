using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;

namespace Underdome.Server.Wake;

/// <summary>Esito di un tentativo di accensione Wake-on-LAN (piano 014, par. 5.2).</summary>
// Req: WL-01, WL-02, WL-03
public enum WakeOutcome
{
    Sent,
    NotFound,
    Disabled,
    NoMacAddress,
    AlreadyOnline,
    SendFailed,
}

/// <summary>Risultato di <see cref="IWakeService"/>: mai eccezioni per i casi applicativi previsti.</summary>
// Req: WL-01, WL-02, WL-03
public sealed record WakeResult(
    WakeOutcome Outcome,
    IReadOnlyList<IPAddress> Targets,
    string? Error = null)
{
    public bool IsSent => Outcome == WakeOutcome.Sent;

    public static WakeResult Sent(IReadOnlyList<IPAddress> targets) => new(WakeOutcome.Sent, targets);

    public static WakeResult NotFound() => new(WakeOutcome.NotFound, []);

    public static WakeResult Disabled() => new(WakeOutcome.Disabled, []);

    public static WakeResult NoMacAddress() => new(WakeOutcome.NoMacAddress, []);

    public static WakeResult AlreadyOnline() => new(WakeOutcome.AlreadyOnline, []);

    public static WakeResult SendFailed(IReadOnlyList<IPAddress> targets, string error) => new(WakeOutcome.SendFailed, targets, error);
}

/// <summary>Accensione Wake-on-LAN delle postazioni: singola, tutte, o invio diretto da CLI (piano 014, par. 5.2 e 5.4).</summary>
// Req: WL-01, WL-02, WL-03, RT-04, NF-06, NF-09
public interface IWakeService
{
    Task<WakeResult> WakeAsync(Guid stationId, Actor actor, CancellationToken cancellationToken = default);

    Task<WakeResult> WakeByNumberAsync(int stationNumber, Actor actor, string? via = null, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<(int StationNumber, WakeResult Result)>> WakeAllAsync(Actor actor, CancellationToken cancellationToken = default);

    Task<WakeResult> SendDirectAsync(
        PhysicalAddress mac,
        IPAddress? broadcastOverride,
        Actor actor,
        string? via = null,
        CancellationToken cancellationToken = default);
}

public sealed class WakeService : IWakeService
{
    private readonly UnderdomeDbContext _db;
    private readonly ISettingsStore _settings;
    private readonly IAuditWriter _audit;
    private readonly StationPresenceTracker _presence;
    private readonly BroadcastAddressResolver _resolver;
    private readonly IWakePacketSender _sender;
    private readonly IOptions<WakeOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<WakeService> _logger;
    private readonly IPanelNotifier _panelNotifier;

    public WakeService(
        UnderdomeDbContext db,
        ISettingsStore settings,
        IAuditWriter audit,
        StationPresenceTracker presence,
        BroadcastAddressResolver resolver,
        IWakePacketSender sender,
        IOptions<WakeOptions> options,
        TimeProvider time,
        ILogger<WakeService> logger,
        IPanelNotifier? panelNotifier = null)
    {
        _db = db;
        _settings = settings;
        _audit = audit;
        _presence = presence;
        _resolver = resolver;
        _sender = sender;
        _options = options;
        _time = time;
        _logger = logger;
        _panelNotifier = panelNotifier ?? NoOpPanelNotifier.Instance;
    }

    public Task<WakeResult> WakeAsync(Guid stationId, Actor actor, CancellationToken cancellationToken = default)
        => WakeStationCoreAsync(stationId, actor, via: null, cancellationToken);

    public async Task<WakeResult> WakeByNumberAsync(
        int stationNumber,
        Actor actor,
        string? via = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var stationId = await _db.Stations.AsNoTracking()
            .Where(s => s.Number == stationNumber)
            .Select(s => (Guid?)s.Id)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (stationId is not { } id)
        {
            return WakeResult.NotFound();
        }

        return await WakeStationCoreAsync(id, actor, via, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<(int StationNumber, WakeResult Result)>> WakeAllAsync(
        Actor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var candidates = await _db.Stations.AsNoTracking()
            .Where(s => s.IsEnabled)
            .OrderBy(s => s.Number)
            .Select(s => new { s.Id, s.Number })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var delay = TimeSpan.FromMilliseconds(_options.Value.RepeatDelayMilliseconds);
        var results = new List<(int StationNumber, WakeResult Result)>();
        var sentAtLeastOne = false;

        foreach (var station in candidates)
        {
            if (_presence.Get(station.Id).Connectivity == ConnectivityState.Online)
            {
                continue;
            }

            if (sentAtLeastOne && delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, _time, cancellationToken).ConfigureAwait(false);
            }

            var result = await WakeStationCoreAsync(station.Id, actor, via: null, cancellationToken).ConfigureAwait(false);
            results.Add((station.Number, result));
            if (result.IsSent)
            {
                sentAtLeastOne = true;
            }
        }

        return results;
    }

    public async Task<WakeResult> SendDirectAsync(
        PhysicalAddress mac,
        IPAddress? broadcastOverride,
        Actor actor,
        string? via = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mac);
        ArgumentNullException.ThrowIfNull(actor);

        var packet = MagicPacket.Build(mac);
        var formattedMac = MagicPacket.Format(mac);
        var targets = broadcastOverride is not null
            ? (IReadOnlyList<IPAddress>)[broadcastOverride]
            : _resolver.Resolve((IPAddress?)null);

        var options = _options.Value;
        var failure = await TrySendPacketsAsync(packet, targets, options, $"MAC {formattedMac}", cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            await _audit.WriteAsync(
                actor,
                AuditActions.WakeFailed,
                "MacAddress",
                formattedMac,
                new
                {
                    macAddress = formattedMac,
                    targets = targets.Select(static t => t.ToString()).ToArray(),
                    port = options.Port,
                    reason = "send_failed",
                    error = failure.SocketErrorCode.ToString(),
                    via,
                },
                cancellationToken).ConfigureAwait(false);

            return WakeResult.SendFailed(targets, failure.Message);
        }

        var targetsText = string.Join(", ", targets.Select(static t => t.ToString()));
        WakeLog.WakeDirectSent(_logger, formattedMac, targetsText, options.Port, options.Repeat, via ?? "direct");

        await _audit.WriteAsync(
            actor,
            AuditActions.WakeSent,
            "MacAddress",
            formattedMac,
            new
            {
                macAddress = formattedMac,
                targets = targets.Select(static t => t.ToString()).ToArray(),
                port = options.Port,
                repeat = options.Repeat,
                via,
            },
            cancellationToken).ConfigureAwait(false);

        return WakeResult.Sent(targets);
    }

    private async Task<WakeResult> WakeStationCoreAsync(
        Guid stationId,
        Actor actor,
        string? via,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var station = await _db.Stations.AsNoTracking()
            .Where(s => s.Id == stationId)
            .Select(s => new { s.Id, s.Number, s.IsEnabled, s.MacAddress, s.LastIp })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (station is null)
        {
            return WakeResult.NotFound();
        }

        if (!station.IsEnabled)
        {
            return WakeResult.Disabled();
        }

        if (!NetworkFormats.TryNormalizeMac(station.MacAddress, out var normalizedMac))
        {
            return WakeResult.NoMacAddress();
        }

        if (_presence.Get(station.Id).Connectivity == ConnectivityState.Online)
        {
            return WakeResult.AlreadyOnline();
        }

        var packet = MagicPacket.Build(PhysicalAddress.Parse(normalizedMac));
        var targets = _resolver.Resolve(station.LastIp);
        var timeoutSeconds = await _settings.GetIntAsync(SettingKeys.WakeTimeoutSeconds, cancellationToken).ConfigureAwait(false);
        var options = _options.Value;

        var failure = await TrySendPacketsAsync(packet, targets, options, $"postazione {station.Number}", cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            await _audit.WriteAsync(
                actor,
                AuditActions.WakeFailed,
                "Station",
                station.Id.ToString(),
                new
                {
                    stationNumber = station.Number,
                    macAddress = normalizedMac,
                    targets = targets.Select(static t => t.ToString()).ToArray(),
                    port = options.Port,
                    reason = "send_failed",
                    error = failure.SocketErrorCode.ToString(),
                    via,
                },
                cancellationToken).ConfigureAwait(false);

            return WakeResult.SendFailed(targets, failure.Message);
        }

        var now = _time.GetUtcNow();
        _presence.MarkWakingUp(station.Id, now, now.AddSeconds(timeoutSeconds));

        var targetsText = string.Join(", ", targets.Select(static t => t.ToString()));
        WakeLog.WakeSent(_logger, station.Number, targetsText, options.Port, options.Repeat, normalizedMac);

        await _audit.WriteAsync(
            actor,
            AuditActions.WakeSent,
            "Station",
            station.Id.ToString(),
            new
            {
                stationNumber = station.Number,
                macAddress = normalizedMac,
                targets = targets.Select(static t => t.ToString()).ToArray(),
                port = options.Port,
                repeat = options.Repeat,
                via,
            },
            cancellationToken).ConfigureAwait(false);

        await _panelNotifier.NotifyStationChangedAsync(station.Id, cancellationToken).ConfigureAwait(false);
        return WakeResult.Sent(targets);
    }

    private async Task<SocketException?> TrySendPacketsAsync(
        byte[] packet,
        IReadOnlyList<IPAddress> targets,
        WakeOptions options,
        string subject,
        CancellationToken cancellationToken)
    {
        var delay = TimeSpan.FromMilliseconds(options.RepeatDelayMilliseconds);
        for (var attempt = 0; attempt < options.Repeat; attempt++)
        {
            if (attempt > 0 && delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, _time, cancellationToken).ConfigureAwait(false);
            }

            foreach (var address in targets)
            {
                var endpoint = new IPEndPoint(address, options.Port);
                try
                {
                    await _sender.SendAsync(packet, endpoint, cancellationToken).ConfigureAwait(false);
                }
                catch (SocketException ex)
                {
                    WakeLog.WakeSendFailed(_logger, subject, endpoint.ToString(), ex);
                    return ex;
                }
            }
        }

        return null;
    }
}
