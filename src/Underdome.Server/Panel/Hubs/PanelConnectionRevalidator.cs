using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Underdome.Server.Persistence;

namespace Underdome.Server.Panel.Hubs;

/// <summary>Connessione attiva di un operatore su <c>/hubs/panel</c> (piano 017, par. 5.1; piano 029, par. 5.5; SC-14).</summary>
public sealed record PanelConnection(
    string ConnectionId,
    Guid OperatorId,
    Guid SessionId,
    string SecurityStamp,
    HubCallerContext Context,
    DateTimeOffset ConnectedAt);

/// <summary>Registro in memoria delle connessioni <c>/hubs/panel</c> per rivalidazione e disconnessione immediata.</summary>
// Req: SC-14
public interface IPanelConnectionRegistry
{
    /// <summary>Registra la connessione; se la sua sessione e' stata chiusa da poco (logout) la chiude subito
    /// senza registrarla e restituisce <c>false</c>.</summary>
    bool Register(PanelConnection connection);

    PanelConnection? Remove(string connectionId);

    int CloseOperator(Guid operatorId);

    /// <summary>Chiude le connessioni della sessione indicata (logout di un dispositivo, piano 029) e ricorda
    /// la sessione per qualche minuto per chiudere anche le connessioni che completano l'handshake dopo.</summary>
    int CloseSession(Guid sessionId);

    IReadOnlyList<PanelConnection> Snapshot();
}

/// <summary>Registro singleton delle connessioni del pannello (nessuno stato statico).</summary>
public sealed class PanelConnectionRegistry : IPanelConnectionRegistry
{
    /// <summary>Per quanto si ricorda una sessione chiusa al logout (piano 029, par. 5.5): oltre vale la rivalidazione.</summary>
    private static readonly TimeSpan ClosedSessionRetention = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, PanelConnection> _connections = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _closedSessions = new();
    private readonly TimeProvider _time;

    public PanelConnectionRegistry(TimeProvider time)
    {
        _time = time;
    }

    public bool Register(PanelConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        PruneClosedSessions();
        _connections[connection.ConnectionId] = connection;

        // Controllo dopo l'inserimento: una CloseSession concorrente vede la connessione oppure la vediamo qui chiusa.
        if (_closedSessions.ContainsKey(connection.SessionId))
        {
            _connections.TryRemove(connection.ConnectionId, out _);
            connection.Context.Abort();
            return false;
        }

        return true;
    }

    public PanelConnection? Remove(string connectionId)
        => _connections.TryRemove(connectionId, out var removed) ? removed : null;

    public int CloseOperator(Guid operatorId)
    {
        var closed = 0;
        foreach (var connection in _connections.Values)
        {
            if (connection.OperatorId == operatorId)
            {
                connection.Context.Abort();
                closed++;
            }
        }

        return closed;
    }

    public int CloseSession(Guid sessionId)
    {
        PruneClosedSessions();
        _closedSessions[sessionId] = _time.GetUtcNow();

        var closed = 0;
        foreach (var connection in _connections.Values)
        {
            if (connection.SessionId == sessionId)
            {
                connection.Context.Abort();
                closed++;
            }
        }

        return closed;
    }

    public IReadOnlyList<PanelConnection> Snapshot() => [.. _connections.Values];

    private void PruneClosedSessions()
    {
        var cutoff = _time.GetUtcNow() - ClosedSessionRetention;
        foreach (var (sessionId, closedAt) in _closedSessions)
        {
            if (closedAt <= cutoff)
            {
                _closedSessions.TryRemove(sessionId, out _);
            }
        }
    }
}

/// <summary>
/// Rivalida periodicamente le connessioni <c>/hubs/panel</c> (piano 017, par. 5.1; SC-14):
/// chiude le connessioni il cui operatore e' stato disabilitato o ha ruotato <c>SecurityStamp</c>, la cui sessione
/// e' stata cancellata o ha superato <c>Panel.InactivityMinutes</c> senza richieste interattive (piano 029);
/// a ogni giro cancella le righe <c>PanelSessions</c> scadute. Attende <c>ApplicationStarted</c>.
/// </summary>
// Req: SC-14
public sealed class PanelConnectionRevalidator : BackgroundService
{
    private static readonly TimeSpan RevalidationInterval = TimeSpan.FromSeconds(30);

    private readonly IPanelConnectionRegistry _connections;
    private readonly IServiceScopeFactory _scopes;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly TimeProvider _time;
    private readonly ILogger<PanelConnectionRevalidator> _logger;

    public PanelConnectionRevalidator(
        IPanelConnectionRegistry connections,
        IServiceScopeFactory scopes,
        IHostApplicationLifetime lifetime,
        TimeProvider time,
        ILogger<PanelConnectionRevalidator> logger)
    {
        _connections = connections;
        _scopes = scopes;
        _lifetime = lifetime;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await WaitForApplicationStartedAsync(stoppingToken).ConfigureAwait(false);

            using var timer = new PeriodicTimer(RevalidationInterval, _time);
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await RevalidateAsync(stoppingToken).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // Il controllo periodico non deve fermare il servizio: errore registrato, si riprova al giro dopo.
                catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    PanelLog.RevalidationFailed(_logger, ex);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // arresto del servizio
        }
    }

    /// <summary>Un giro di rivalidazione; restituisce il numero di connessioni chiuse.</summary>
    public async Task<int> RevalidateAsync(CancellationToken cancellationToken = default)
    {
        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsStore>();

            var now = _time.GetUtcNow();
            var inactivityMinutes = Math.Max(1, await settings.GetIntAsync(SettingKeys.PanelInactivityMinutes, cancellationToken).ConfigureAwait(false));
            var inactivityWindow = TimeSpan.FromMinutes(inactivityMinutes);

            var open = _connections.Snapshot();
            var operatorIds = open.Select(c => c.OperatorId).Distinct().ToList();
            var sessionIds = open.Select(c => c.SessionId).Distinct().ToList();

            // Stato letto prima della pulizia: una connessione la cui sessione e' appena scaduta si chiude
            // con "inactivity-expired" e non con "session-revoked".
            var operators = open.Count == 0
                ? []
                : await db.Operators.AsNoTracking()
                    .Where(o => operatorIds.Contains(o.Id))
                    .Select(o => new { o.Id, o.IsEnabled, o.SecurityStamp })
                    .ToDictionaryAsync(o => o.Id, cancellationToken)
                    .ConfigureAwait(false);

            var sessions = open.Count == 0
                ? []
                : await db.PanelSessions.AsNoTracking()
                    .Where(s => sessionIds.Contains(s.Id))
                    .Select(s => new { s.Id, s.OperatorId, s.LastSeenAt })
                    .ToDictionaryAsync(s => s.Id, cancellationToken)
                    .ConfigureAwait(false);

            // Pulizia delle sessioni scadute, sempre, anche senza connessioni aperte (piano 029, par. 5.5).
            var expiredBefore = now - inactivityWindow;
            await db.PanelSessions
                .Where(s => s.LastSeenAt <= expiredBefore)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);

            if (open.Count == 0)
            {
                return 0;
            }

            var closed = 0;
            foreach (var connection in open)
            {
                string? revokeReason;
                if (!operators.TryGetValue(connection.OperatorId, out var op))
                {
                    revokeReason = "operator-not-found";
                }
                else if (!op.IsEnabled)
                {
                    revokeReason = "operator-disabled";
                }
                else if (!ConstantTimeEqualsUtf8(op.SecurityStamp, connection.SecurityStamp))
                {
                    revokeReason = "security-stamp-changed";
                }
                else if (!sessions.TryGetValue(connection.SessionId, out var session) || session.OperatorId != connection.OperatorId)
                {
                    revokeReason = "session-revoked";
                }
                else if ((now - session.LastSeenAt) >= inactivityWindow)
                {
                    revokeReason = "inactivity-expired";
                }
                else
                {
                    revokeReason = null;
                }

                if (revokeReason is not null)
                {
                    connection.Context.Abort();
                    PanelLog.ConnectionRevoked(_logger, connection.OperatorId, connection.ConnectionId, revokeReason);
                    closed++;
                }
            }

            return closed;
        }
    }

    private static bool ConstantTimeEqualsUtf8(string a, string b)
    {
        var bytesA = Encoding.UTF8.GetBytes(a);
        var bytesB = Encoding.UTF8.GetBytes(b);
        return CryptographicOperations.FixedTimeEquals(bytesA, bytesB);
    }

    private async Task WaitForApplicationStartedAsync(CancellationToken cancellationToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (_lifetime.ApplicationStarted.Register(() => started.TrySetResult()))
        using (cancellationToken.Register(() => started.TrySetCanceled(cancellationToken)))
        {
            await started.Task.ConfigureAwait(false);
        }
    }
}
