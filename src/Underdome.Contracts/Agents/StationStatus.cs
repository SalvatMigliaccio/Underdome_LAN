using Underdome.Contracts.Stations;

namespace Underdome.Contracts.Agents;

/// <summary>Contenuto di <c>Heartbeat</c>: stato locale e uso di risorse dell'agente.</summary>
// Req: AG-02, AG-04
public sealed record StationStatus(
    StationState State,
    string? ForegroundApp,
    Guid? RunningCatalogItemId,
    decimal AgentCpuPercent,
    long AgentMemoryBytes);
