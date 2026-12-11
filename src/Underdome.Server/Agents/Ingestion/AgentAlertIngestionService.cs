using System.Collections.Concurrent;
using System.Text;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Agents;
using Underdome.Server.Commands;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Agents.Ingestion;

/// <summary>
/// Limitatore a finestra fissa per postazione su <c>ReportAlert</c> (SC-13, piano 013).
/// Usa l'orologio iniettato (<see cref="TimeProvider"/>) per determinismo nei test.
/// </summary>
// Req: SC-13, NF-04, PN-05
public sealed class AgentAlertRateLimiter
{
    private readonly ConcurrentDictionary<Guid, StationWindow> _windows = new();

    public bool TryAcquire(Guid stationId, DateTimeOffset now, int permitLimit, int windowSeconds)
    {
        var window = _windows.GetOrAdd(stationId, _ => new StationWindow(now));
        var duration = TimeSpan.FromSeconds(windowSeconds);
        lock (window)
        {
            if (now >= window.WindowStart + duration || now < window.WindowStart)
            {
                window.WindowStart = now;
                window.Count = 0;
            }

            if (window.Count >= permitLimit)
            {
                return false;
            }

            window.Count++;
            return true;
        }
    }

    private sealed class StationWindow(DateTimeOffset windowStart)
    {
        public DateTimeOffset WindowStart { get; set; } = windowStart;

        public int Count { get; set; }
    }
}

/// <summary>
/// Ricezione idempotente e ripulitura delle segnalazioni dell'agente (<c>ReportAlert</c>, piano 013 par. 5.3).
/// </summary>
// Req: PN-05, AG-04, SC-13
public interface IAgentAlertIngestionService
{
    Task ReportAlertAsync(
        Guid stationId,
        AgentAlert alert,
        CancellationToken cancellationToken = default);
}

public sealed class AgentAlertIngestionService : IAgentAlertIngestionService
{
    private const int MaxMessageLength = 500;
    private const int MaxPastDays = 7;
    private const int SqliteConstraintErrorCode = 19;

    private readonly UnderdomeDbContext _db;
    private readonly AgentAlertRateLimiter _rateLimiter;
    private readonly AgentOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<AgentAlertIngestionService> _logger;
    private readonly IPanelNotifier _panelNotifier;

    public AgentAlertIngestionService(
        UnderdomeDbContext db,
        AgentAlertRateLimiter rateLimiter,
        IOptions<AgentOptions> options,
        TimeProvider time,
        ILogger<AgentAlertIngestionService> logger,
        IPanelNotifier? panelNotifier = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _db = db;
        _rateLimiter = rateLimiter;
        _options = options.Value;
        _time = time;
        _logger = logger;
        _panelNotifier = panelNotifier ?? NoOpPanelNotifier.Instance;
    }

    public async Task ReportAlertAsync(
        Guid stationId,
        AgentAlert alert,
        CancellationToken cancellationToken = default)
    {
        if (alert is null || alert.AlertId == Guid.Empty || !Enum.IsDefined(alert.Type))
        {
            throw new HubException(AgentProtocol.Errors.Malformed);
        }

        var now = _time.GetUtcNow();
        var limit = _options.AlertRateLimit;
        if (!_rateLimiter.TryAcquire(stationId, now, limit.PermitLimit, limit.WindowSeconds))
        {
            AgentsLog.AlertRateLimited(_logger, stationId, limit.PermitLimit, limit.WindowSeconds);
            throw new HubException(AgentProtocol.Errors.RateLimited);
        }

        // Ricerca indicizzata O(log N) su IX_Alerts_StationId_AgentAlertId.
        var alreadyExists = await _db.Alerts.AsNoTracking()
            .AnyAsync(a => a.StationId == stationId && a.AgentAlertId == alert.AlertId, cancellationToken)
            .ConfigureAwait(false);
        if (alreadyExists)
        {
            return;
        }

        var stationNumber = await _db.Stations.AsNoTracking()
            .Where(s => s.Id == stationId)
            .Select(s => (int?)s.Number)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false)
            ?? throw new HubException(AgentProtocol.Errors.Malformed);

        var alertType = MapAlertType(alert.Type);
        var sanitizedCode = SanitizeCode(alert.Code);
        var sanitizedMessage = SanitizeMessage(alert.Message);

        // SC-13: normalizza OccurredAt se oltre MaxClockSkewSeconds nel futuro o piu' vecchio di 7 giorni.
        DateTimeOffset effectiveOccurredAt;
        DateTimeOffset? rawOccurredAt;
        if (alert.OccurredAt > now.AddSeconds(_options.MaxClockSkewSeconds)
            || alert.OccurredAt < now.AddDays(-MaxPastDays))
        {
            effectiveOccurredAt = now;
            rawOccurredAt = alert.OccurredAt;
            AgentsLog.AlertOccurredAtNormalized(_logger, stationNumber, alert.AlertId, alert.OccurredAt, now);
        }
        else
        {
            effectiveOccurredAt = alert.OccurredAt;
            rawOccurredAt = null;
        }

        var entity = new Alert
        {
            Id = Guid.CreateVersion7(now),
            Type = alertType,
            StationId = stationId,
            SessionId = null,
            AgentAlertId = alert.AlertId,
            CreatedAt = now,
            DetailsJson = JsonDefaults.Serialize(new
            {
                agentAlertId = alert.AlertId,
                stationId,
                stationNumber,
                occurredAt = effectiveOccurredAt,
                rawOccurredAt,
                code = sanitizedCode,
                message = sanitizedMessage,
            }),
        };

        _db.Alerts.Add(entity);
        try
        {
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            AgentsLog.AlertRecorded(_logger, stationNumber, alert.Type, alert.AlertId, sanitizedCode);
            await _panelNotifier.NotifyAlertRaisedAsync(
                new AlertView(entity.Id, entity.Type, entity.StationId, stationNumber, entity.SessionId, entity.CreatedAt, null, null, entity.DetailsJson),
                cancellationToken).ConfigureAwait(false);
            await _panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteErrorCode: SqliteConstraintErrorCode })
        {
            // Concorrenza sullo stesso (StationId, AgentAlertId): l'indice unico garantisce idempotenza atomica.
            _db.Entry(entity).State = EntityState.Detached;
            var existsAfterConflict = await _db.Alerts.AsNoTracking()
                .AnyAsync(a => a.StationId == stationId && a.AgentAlertId == alert.AlertId, cancellationToken)
                .ConfigureAwait(false);
            if (existsAfterConflict)
            {
                return;
            }

            throw;
        }
    }

    private static AlertType MapAlertType(AgentAlertType type) => type switch
    {
        AgentAlertType.StaffCall => AlertType.StaffCall,
        AgentAlertType.CleanupFailed => AlertType.CleanupFailed,
        AgentAlertType.AgentError => AlertType.AgentError,
        _ => throw new HubException(AgentProtocol.Errors.Malformed),
    };

    /// <summary>Par. 5.3: <c>Code</c> &lt;= 64 caratteri in <c>[A-Za-z0-9_.-]</c>; vuoto/null resta <c>null</c>; non valido -&gt; <c>"invalid"</c>.</summary>
    internal static string? SanitizeCode(string? code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return null;
        }

        return CommandService.SanitizeErrorCode(code);
    }

    /// <summary>Par. 5.3: <c>Message</c> &lt;= 500 caratteri senza caratteri di controllo (rimossi prima del troncamento).</summary>
    internal static string? SanitizeMessage(string? message)
    {
        if (message is null)
        {
            return null;
        }

        var sb = new StringBuilder(Math.Min(message.Length, MaxMessageLength));
        foreach (var c in message)
        {
            if (char.IsControl(c))
            {
                continue;
            }

            sb.Append(c);
            if (sb.Length == MaxMessageLength)
            {
                break;
            }
        }

        return sb.Length == 0 ? null : sb.ToString();
    }
}
