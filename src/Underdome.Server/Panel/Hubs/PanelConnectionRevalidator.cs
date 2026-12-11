using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Underdome.Server.Persistence;

namespace Underdome.Server.Panel.Hubs;

/// <summary>Connessione attiva di un operatore su <c>/hubs/panel</c> (piano 017, par. 5.1; SC-14).</summary>
public sealed record PanelConnection(
    string ConnectionId,
    Guid OperatorId,
    string SecurityStamp,
    HubCallerContext Context,
    DateTimeOffset ConnectedAt);

/// <summary>Registro in memoria delle connessioni <c>/hubs/panel</c> per rivalidazione e disconnessione immediata.</summary>
// Req: SC-14
public interface IPanelConnectionRegistry
{
    void Register(PanelConnection connection);

    PanelConnection? Remove(string connectionId);

    void RecordActivity(Guid operatorId, DateTimeOffset now);

    DateTimeOffset? GetLastActivity(Guid operatorId);

    int CloseOperator(Guid operatorId);

    IReadOnlyList<PanelConnection> Snapshot();
}

/// <summary>Registro singleton delle connessioni del pannello (nessuno stato statico).</summary>
public sealed class PanelConnectionRegistry : IPanelConnectionRegistry
{
    private readonly ConcurrentDictionary<string, PanelConnection> _connections = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastActivity = new();

    public void Register(PanelConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _connections[connection.ConnectionId] = connection;
        _lastActivity.AddOrUpdate(
            connection.OperatorId,
            connection.ConnectedAt,
            (_, existing) => connection.ConnectedAt > existing ? connection.ConnectedAt : existing);
    }

    public PanelConnection? Remove(string connectionId)
        => _connections.TryRemove(connectionId, out var removed) ? removed : null;

    public void RecordActivity(Guid operatorId, DateTimeOffset now)
        => _lastActivity.AddOrUpdate(operatorId, now, (_, existing) => now > existing ? now : existing);

    public DateTimeOffset? GetLastActivity(Guid operatorId)
        => _lastActivity.TryGetValue(operatorId, out var ts) ? ts : null;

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

        _lastActivity.TryRemove(operatorId, out _);
        return closed;
    }

    public IReadOnlyList<PanelConnection> Snapshot() => [.. _connections.Values];
}

/// <summary>
/// Rivalida periodicamente le connessioni <c>/hubs/panel</c> (piano 017, par. 5.1; SC-14):
/// chiude le connessioni il cui operatore e' stato disabilitato, ha ruotato <c>SecurityStamp</c>
/// o ha superato <c>Panel.InactivityMinutes</c>. Attende <c>ApplicationStarted</c>.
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
        var open = _connections.Snapshot();
        if (open.Count == 0)
        {
            return 0;
        }

        var operatorIds = open.Select(c => c.OperatorId).Distinct().ToList();
        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsStore>();

            var now = _time.GetUtcNow();
            var inactivityMinutes = Math.Max(1, await settings.GetIntAsync(SettingKeys.PanelInactivityMinutes, cancellationToken).ConfigureAwait(false));
            var inactivityWindow = TimeSpan.FromMinutes(inactivityMinutes);

            var current = await db.Operators.AsNoTracking()
                .Where(o => operatorIds.Contains(o.Id))
                .Select(o => new { o.Id, o.IsEnabled, o.SecurityStamp })
                .ToDictionaryAsync(o => o.Id, cancellationToken)
                .ConfigureAwait(false);

            var closed = 0;
            foreach (var connection in open)
            {
                string? revokeReason = null;
                if (!current.TryGetValue(connection.OperatorId, out var op))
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
                else
                {
                    var lastActivity = _connections.GetLastActivity(connection.OperatorId) ?? connection.ConnectedAt;
                    if ((now - lastActivity) >= inactivityWindow)
                    {
                        revokeReason = "inactivity-expired";
                    }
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
