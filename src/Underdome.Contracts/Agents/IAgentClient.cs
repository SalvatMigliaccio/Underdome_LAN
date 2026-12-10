namespace Underdome.Contracts.Agents;

/// <summary>Metodi server -> agente sull'hub <c>/hubs/agent</c> (par. 4).</summary>
// Req: AG-03, TR-07
public interface IAgentClient
{
    Task ExecuteCommand(CommandEnvelope command);

    Task CatalogChanged(long version);

    Task ConfigChanged(StationConfig config);

    Task SessionUpdated(SessionView session);
}
