namespace Underdome.Server.Persistence.Entities;

/// <summary>Tariffa di una postazione nel tempo: vale l'ultima con <c>EffectiveFrom</c> non successivo all'ora.</summary>
// Req: TR-01, PN-12
public sealed class StationRate
{
    public Guid Id { get; set; }

    public Guid StationId { get; set; }

    public long CentsPerHour { get; set; }

    public DateTimeOffset EffectiveFrom { get; set; }

    public Guid? CreatedBy { get; set; }
}
