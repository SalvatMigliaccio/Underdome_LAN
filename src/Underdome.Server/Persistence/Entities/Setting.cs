namespace Underdome.Server.Persistence.Entities;

/// <summary>Impostazione chiave/valore (tabella <c>Settings</c>). I valori sono dati, mai costanti nel codice.</summary>
// Req: NF-09
public sealed class Setting
{
    public required string Key { get; set; }

    public required string Value { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid? UpdatedBy { get; set; }
}
