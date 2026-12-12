namespace Underdome.Server.Persistence.Entities;

/// <summary>Assegnazione di una voce del catalogo a una postazione (piano 019, par. 5.2; PN-10, FE-09).</summary>
// Req: PN-10, FE-09
public sealed class CatalogAssignment
{
    public Guid CatalogItemId { get; set; }

    public Guid StationId { get; set; }
}
