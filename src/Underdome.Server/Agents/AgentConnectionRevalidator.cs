using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Server.Persistence;

namespace Underdome.Server.Agents;

/// <summary>
/// Ogni <c>Agents:TokenRevalidationSeconds</c> confronta l'hash del token di ogni connessione aperta con quello
/// attuale nel database (piano 010, par. 5.6): se e' cambiato, e' nullo o la postazione e' disabilitata, chiude la
/// connessione. Serve perche' la revoca dalla riga di comando gira in un altro processo.
/// </summary>
// Req: SC-13
public sealed class AgentConnectionRevalidator : BackgroundService
{
    private readonly IAgentConnectionRegistry _connections;
    private readonly IServiceScopeFactory _scopes;
    private readonly AgentOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<AgentConnectionRevalidator> _logger;

    public AgentConnectionRevalidator(
        IAgentConnectionRegistry connections,
        IServiceScopeFactory scopes,
        IOptions<AgentOptions> options,
        TimeProvider time,
        ILogger<AgentConnectionRevalidator> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _connections = connections;
        _scopes = scopes;
        _options = options.Value;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_options.TokenRevalidationSeconds), _time);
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
                AgentsLog.RevalidationFailed(_logger, ex);
            }
        }
    }

    /// <summary>Un giro di controllo; restituisce il numero di connessioni chiuse.</summary>
    public async Task<int> RevalidateAsync(CancellationToken cancellationToken = default)
    {
        var open = _connections.Snapshot();
        if (open.Count == 0)
        {
            return 0;
        }

        var ids = open.Select(c => c.StationId).Distinct().ToList();
        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var current = await db.Stations.AsNoTracking()
                .Where(s => ids.Contains(s.Id))
                .Select(s => new { s.Id, s.AgentTokenHash, s.IsEnabled })
                .ToDictionaryAsync(s => s.Id, cancellationToken)
                .ConfigureAwait(false);

            var closed = 0;
            foreach (var connection in open)
            {
                var valid = current.TryGetValue(connection.StationId, out var station)
                    && station.IsEnabled
                    && string.Equals(station.AgentTokenHash, connection.TokenHash, StringComparison.Ordinal);
                if (!valid)
                {
                    connection.Context.Abort();
                    AgentsLog.TokenNoLongerValid(_logger, connection.StationNumber);
                    closed++;
                }
            }

            return closed;
        }
    }
}
