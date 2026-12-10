using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;

namespace Underdome.Server.Agents;

/// <summary>Connessione registrata di una postazione: id, hash del token con cui si e' autenticata e contesto
/// SignalR per chiuderla.</summary>
public sealed record AgentConnection(
    Guid StationId,
    int StationNumber,
    string ConnectionId,
    string TokenHash,
    string? RemoteIp,
    HubCallerContext Context);

/// <summary>Una sola connessione per postazione (Q23): la nuova sostituisce la vecchia.</summary>
// Req: SC-13
public interface IAgentConnectionRegistry
{
    /// <summary>Registra la connessione e restituisce quella sostituita (da chiudere), se c'era.</summary>
    AgentConnection? Register(AgentConnection connection);

    /// <summary>Toglie la connessione se e' ancora quella registrata per la postazione.</summary>
    bool Remove(Guid stationId, string connectionId);

    /// <summary>Chiude (senza toglierla) la connessione della postazione: la presenza la aggiorna la disconnessione.</summary>
    bool Close(Guid stationId);

    IReadOnlyList<AgentConnection> Snapshot();
}

/// <summary>Registro in memoria delle connessioni (singleton, nessuno stato statico).</summary>
public sealed class AgentConnectionRegistry : IAgentConnectionRegistry
{
    private readonly ConcurrentDictionary<Guid, AgentConnection> _connections = new();

    public AgentConnection? Register(AgentConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        AgentConnection? previous = null;
        _connections.AddOrUpdate(
            connection.StationId,
            _ =>
            {
                previous = null;
                return connection;
            },
            (_, existing) =>
            {
                previous = existing;
                return connection;
            });
        return previous is not null && previous.ConnectionId != connection.ConnectionId ? previous : null;
    }

    public bool Remove(Guid stationId, string connectionId)
        => _connections.TryGetValue(stationId, out var current)
            && current.ConnectionId == connectionId
            && _connections.TryRemove(KeyValuePair.Create(stationId, current));

    public bool Close(Guid stationId)
    {
        if (!_connections.TryGetValue(stationId, out var current))
        {
            return false;
        }

        current.Context.Abort();
        return true;
    }

    public IReadOnlyList<AgentConnection> Snapshot() => [.. _connections.Values];
}
