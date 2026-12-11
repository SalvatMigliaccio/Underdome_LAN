using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Agents;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence;

namespace Underdome.Server.Agents;

/// <summary>Esito di una registrazione: 200 con il token, 400 (richiesta non valida) o 401 (codice errato o scaduto).</summary>
public enum EnrollmentStatus
{
    Enrolled,
    Invalid,
    Rejected,
}

public sealed record EnrollmentResult(EnrollmentStatus Status, EnrollResponse? Response);

/// <summary>
/// Registrazione con codice monouso (piano 010, par. 5.3). L'aggiornamento della postazione e' una sola
/// istruzione condizionata (codice valido e non scaduto), quindi due richieste con lo stesso codice non
/// ottengono due token. Il token precedente smette di valere e la sua connessione si chiude.
/// </summary>
// Req: SC-13, WL-01, NF-06
public sealed class EnrollmentService
{
    /// <summary>Lunghezza massima di <c>AgentVersion</c>.</summary>
    public const int MaxAgentVersionLength = NetworkFormats.MaxAgentVersionLength;

    private readonly UnderdomeDbContext _db;
    private readonly IAuditWriter _audit;
    private readonly IAgentConnectionRegistry _connections;
    private readonly TimeProvider _time;
    private readonly ILogger<EnrollmentService> _logger;

    public EnrollmentService(
        UnderdomeDbContext db,
        IAuditWriter audit,
        IAgentConnectionRegistry connections,
        TimeProvider time,
        ILogger<EnrollmentService> logger)
    {
        _db = db;
        _audit = audit;
        _connections = connections;
        _time = time;
        _logger = logger;
    }

    public async Task<EnrollmentResult> EnrollAsync(EnrollRequest? request, string? remoteIp, CancellationToken cancellationToken = default)
    {
        var code = AgentCredentials.NormalizeEnrollmentCode(request?.Code);
        if (request is null
            || code is null
            || !NetworkFormats.TryNormalizeMac(request.MacAddress, out var mac)
            || !NetworkFormats.IsValidAgentVersion(request.AgentVersion))
        {
            return new EnrollmentResult(EnrollmentStatus.Invalid, null);
        }

        var codeHash = AgentCredentials.HashEnrollmentCode(code);
        var now = _time.GetUtcNow();
        var token = AgentCredentials.CreateToken();
        var tokenHash = AgentCredentials.HashToken(token);
        var agentVersion = request.AgentVersion;

        var enrolled = await TryConsumeCodeAsync(codeHash, now, tokenHash, mac, agentVersion, remoteIp, cancellationToken)
            .ConfigureAwait(false);
        if (enrolled is null)
        {
            // Stessa risposta per codice errato e scaduto; nel registro solo l'IP.
            await _audit.WriteAsync(new Actor(ActorType.Agent, null), AuditActions.AgentEnrollFailed,
                details: new { ip = remoteIp }, cancellationToken: cancellationToken).ConfigureAwait(false);
            AgentsLog.AgentEnrollFailed(_logger, remoteIp);
            return new EnrollmentResult(EnrollmentStatus.Rejected, null);
        }

        // Il token precedente non vale piu': la sua connessione (se c'e') si chiude subito.
        _connections.Close(enrolled.Value.Id);
        AgentsLog.AgentEnrolled(_logger, enrolled.Value.Number, remoteIp, mac, agentVersion);
        return new EnrollmentResult(EnrollmentStatus.Enrolled, new EnrollResponse(enrolled.Value.Id, enrolled.Value.Number, token));
    }

    private async Task<(Guid Id, int Number)?> TryConsumeCodeAsync(
        string codeHash,
        DateTimeOffset now,
        string tokenHash,
        string mac,
        string agentVersion,
        string? remoteIp,
        CancellationToken cancellationToken)
    {
        var transaction = await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            // Monouso e solo per postazioni abilitate: il codice si consuma nella stessa istruzione che rilascia il token.
            var updated = await _db.Stations
                .Where(s => s.IsEnabled && s.EnrollmentCodeHash == codeHash && s.EnrollmentCodeExpiresAt != null && s.EnrollmentCodeExpiresAt > now)
                .ExecuteUpdateAsync(
                    set => set
                        .SetProperty(s => s.AgentTokenHash, tokenHash)
                        .SetProperty(s => s.TokenIssuedAt, now)
                        .SetProperty(s => s.MacAddress, mac)
                        .SetProperty(s => s.AgentVersion, agentVersion)
                        .SetProperty(s => s.EnrollmentCodeHash, (string?)null)
                        .SetProperty(s => s.EnrollmentCodeExpiresAt, (DateTimeOffset?)null)
                        .SetProperty(s => s.LastAgentSequence, 0L)
                        .SetProperty(s => s.EnrollmentEpoch, s => s.EnrollmentEpoch + 1),
                    cancellationToken)
                .ConfigureAwait(false);
            if (updated != 1)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return null;
            }

            var station = await _db.Stations.AsNoTracking()
                .Where(s => s.AgentTokenHash == tokenHash)
                .Select(s => new { s.Id, s.Number })
                .SingleAsync(cancellationToken)
                .ConfigureAwait(false);

            await _audit.WriteAsync(Actor.Agent(station.Id), AuditActions.AgentEnrolled, "Station", station.Id.ToString(),
                new { macAddress = mac, agentVersion, ip = remoteIp }, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (station.Id, station.Number);
        }
    }
}
