namespace Underdome.Domain.Stations;

/// <summary>Autore di una transizione: tipo e, se c'e', identificativo (postazione o operatore).</summary>
public sealed record Actor(ActorType Type, Guid? Id)
{
    /// <summary>Il server stesso (scadenze, sveglie, chiusure automatiche).</summary>
    public static Actor System { get; } = new(ActorType.System, null);

    public static Actor Agent(Guid stationId) => new(ActorType.Agent, stationId);

    public static Actor Client(Guid stationId) => new(ActorType.Client, stationId);

    public static Actor Operator(Guid operatorId) => new(ActorType.Operator, operatorId);
}
