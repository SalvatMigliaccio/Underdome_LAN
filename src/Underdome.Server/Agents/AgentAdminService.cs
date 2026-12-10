using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence;

namespace Underdome.Server.Agents;

/// <summary>Codice di registrazione in chiaro (restituito una sola volta) e scadenza.</summary>
public sealed record EnrollmentCode(int StationNumber, string Code, DateTimeOffset ExpiresAt);

/// <summary>Riga dell'elenco delle postazioni per la riga di comando. La connettivita' e' stimata dal database
/// (<c>LastSeenAt</c> piu' recente di <c>Agents:OfflineAfterSeconds</c>): la presenza vera e' nella memoria del servizio.</summary>
public sealed record StationAdminRow(
    int Number,
    string DisplayName,
    bool IsEnabled,
    bool HasToken,
    bool HasPendingCode,
    ConnectivityState Connectivity,
    StationState CurrentState,
    DateTimeOffset? LastSeenAt,
    string? LastIp,
    string? MacAddress,
    string? AgentVersion);

/// <summary>
/// Operazioni di amministrazione delle postazioni (piano 010, par. 5.6): oggi dalla riga di comando <c>admin</c>
/// (D-29), in M3 dagli endpoint del pannello. Solo database: la connessione di un token revocato la chiude la
/// rivalidazione del servizio (o subito, se il servizio e' questo processo).
/// </summary>
// Req: SC-13, NF-06
public sealed class AgentAdminService
{
    private readonly UnderdomeDbContext _db;
    private readonly IAuditWriter _audit;
    private readonly IAgentConnectionRegistry _connections;
    private readonly AgentOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<AgentAdminService> _logger;

    public AgentAdminService(
        UnderdomeDbContext db,
        IAuditWriter audit,
        IAgentConnectionRegistry connections,
        IOptions<AgentOptions> options,
        TimeProvider time,
        ILogger<AgentAdminService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _db = db;
        _audit = audit;
        _connections = connections;
        _options = options.Value;
        _time = time;
        _logger = logger;
    }

    /// <summary>Nuovo codice monouso per la postazione (sostituisce il precedente); <c>null</c> se non esiste.</summary>
    public async Task<EnrollmentCode?> CreateEnrollmentCodeAsync(int stationNumber, Actor actor, string via, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var station = await _db.Stations.SingleOrDefaultAsync(s => s.Number == stationNumber, cancellationToken).ConfigureAwait(false);
        if (station is null)
        {
            return null;
        }

        var code = AgentCredentials.CreateEnrollmentCode();
        var expiresAt = _time.GetUtcNow().AddMinutes(_options.EnrollmentCodeLifetimeMinutes);
        station.EnrollmentCodeHash = AgentCredentials.HashEnrollmentCode(AgentCredentials.NormalizeEnrollmentCode(code)!);
        station.EnrollmentCodeExpiresAt = expiresAt;

        // Nel registro la scadenza e il canale, mai il codice; AuditWriter salva anche la postazione.
        await _audit.WriteAsync(actor, AuditActions.EnrollmentCodeCreated, "Station", station.Id.ToString(),
            new { via, expiresAt }, cancellationToken).ConfigureAwait(false);
        AgentsLog.EnrollmentCodeCreated(_logger, stationNumber, expiresAt);
        return new EnrollmentCode(stationNumber, code, expiresAt);
    }

    /// <summary>Revoca il token della postazione; falso se la postazione non esiste.</summary>
    public async Task<bool> RevokeTokenAsync(int stationNumber, Actor actor, string via, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var station = await _db.Stations.SingleOrDefaultAsync(s => s.Number == stationNumber, cancellationToken).ConfigureAwait(false);
        if (station is null)
        {
            return false;
        }

        var hadToken = station.AgentTokenHash is not null;
        station.AgentTokenHash = null;
        station.TokenIssuedAt = null;
        await _audit.WriteAsync(actor, AuditActions.AgentTokenRevoked, "Station", station.Id.ToString(),
            new { via, hadToken }, cancellationToken).ConfigureAwait(false);
        _connections.Close(station.Id);
        AgentsLog.TokenRevoked(_logger, stationNumber);
        return true;
    }

    /// <summary>Postazioni in ordine di numero, con la connettivita' stimata dal database.</summary>
    public async Task<IReadOnlyList<StationAdminRow>> ListStationsAsync(CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow();
        var onlineSince = now.AddSeconds(-_options.OfflineAfterSeconds);
        var stations = await _db.Stations.AsNoTracking().OrderBy(s => s.Number).ToListAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            .. stations.Select(s => new StationAdminRow(
                s.Number,
                s.DisplayName,
                s.IsEnabled,
                s.AgentTokenHash is not null,
                s.EnrollmentCodeHash is not null && s.EnrollmentCodeExpiresAt > now,
                s.AgentTokenHash is not null && s.IsEnabled && s.LastSeenAt >= onlineSince ? ConnectivityState.Online : ConnectivityState.Offline,
                s.CurrentState,
                s.LastSeenAt,
                s.LastIp,
                s.MacAddress,
                s.AgentVersion)),
        ];
    }
}
