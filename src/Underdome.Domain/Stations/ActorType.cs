namespace Underdome.Domain.Stations;

/// <summary>Chi fa scattare una transizione (come <c>StationStateEvent.ActorType</c>, par. 2).</summary>
public enum ActorType
{
    Operator,
    Agent,
    System,
    Client,
}
