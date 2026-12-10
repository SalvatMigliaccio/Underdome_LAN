namespace Underdome.Server.Persistence;

/// <summary>Nomi delle azioni del registro (<c>AuditEntry.Action</c>). I piani successivi ne aggiungono.</summary>
// Req: NF-06
public static class AuditActions
{
    /// <summary>Dati iniziali applicati a un database vuoto (piano 009, par. 5.6).</summary>
    public const string SeedApplied = "SeedApplied";
}
