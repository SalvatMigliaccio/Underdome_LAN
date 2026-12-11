using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Persistence;

namespace Underdome.Server.Stations;

/// <summary>Vista di una postazione per test e M3 (<c>GET /api/stations</c>, piano 011 par. 5.7).</summary>
// Req: CV-01, AG-02
public sealed record StationView(
    Guid Id,
    int Number,
    string DisplayName,
    StationState State,
    ConnectivityState Connectivity,
    DateTimeOffset? LastSeenAt);

/// <summary>Lettura dello stato delle postazioni combinando database e presenza in memoria (piano 011, par. 5.7).</summary>
// Req: CV-01, AG-02
public interface IStationQueries
{
    Task<StationView?> GetStationAsync(int number, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StationView>> ListStationsAsync(CancellationToken cancellationToken = default);
}

public sealed class StationQueries : IStationQueries
{
    private readonly UnderdomeDbContext _db;
    private readonly StationPresenceTracker _presence;

    public StationQueries(UnderdomeDbContext db, StationPresenceTracker presence)
    {
        _db = db;
        _presence = presence;
    }

    public async Task<StationView?> GetStationAsync(int number, CancellationToken cancellationToken = default)
    {
        var station = await _db.Stations.AsNoTracking()
            .Where(s => s.Number == number)
            .Select(s => new { s.Id, s.Number, s.DisplayName, s.CurrentState, s.LastSeenAt })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (station is null)
        {
            return null;
        }

        return ToView(station.Id, station.Number, station.DisplayName, station.CurrentState, station.LastSeenAt);
    }

    public async Task<IReadOnlyList<StationView>> ListStationsAsync(CancellationToken cancellationToken = default)
    {
        var stations = await _db.Stations.AsNoTracking()
            .OrderBy(s => s.Number)
            .Select(s => new { s.Id, s.Number, s.DisplayName, s.CurrentState, s.LastSeenAt })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return stations
            .Select(s => ToView(s.Id, s.Number, s.DisplayName, s.CurrentState, s.LastSeenAt))
            .ToList();
    }

    private StationView ToView(
        Guid id,
        int number,
        string displayName,
        StationState state,
        DateTimeOffset? dbLastSeenAt)
    {
        var presence = _presence.Get(id);
        var lastSeen = Latest(dbLastSeenAt, presence.LastMessageAt);
        return new StationView(id, number, displayName, state, presence.Connectivity, lastSeen);
    }

    private static DateTimeOffset? Latest(DateTimeOffset? a, DateTimeOffset? b)
    {
        if (a is null)
        {
            return b;
        }

        if (b is null)
        {
            return a;
        }

        return a.Value >= b.Value ? a : b;
    }
}
