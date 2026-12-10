namespace Underdome.Server.Persistence;

/// <summary>Nomi delle azioni del registro (<c>AuditEntry.Action</c>). I piani successivi ne aggiungono.</summary>
// Req: NF-06
public static class AuditActions
{
    /// <summary>Dati iniziali applicati a un database vuoto (piano 009, par. 5.6).</summary>
    public const string SeedApplied = "SeedApplied";

    /// <summary>Backup giornaliero riuscito (piano 015, par. 5.3): nome, dimensione, durata, destinazione.</summary>
    public const string BackupSucceeded = "BackupSucceeded";

    /// <summary>Backup fallito (piano 015, par. 5.3): fase e messaggio.</summary>
    public const string BackupFailed = "BackupFailed";
}
