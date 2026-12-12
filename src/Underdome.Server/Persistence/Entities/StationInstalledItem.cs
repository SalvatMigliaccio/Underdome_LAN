namespace Underdome.Server.Persistence.Entities;

/// <summary>Stato di installazione di una voce del catalogo su una postazione, riportato dall'agente (piano 019, par. 5.2; FE-10).</summary>
// Req: FE-10
public sealed class StationInstalledItem
{
    public Guid StationId { get; set; }

    public Guid CatalogItemId { get; set; }

    public bool IsInstalled { get; set; }

    public DateTimeOffset CheckedAt { get; set; }
}
