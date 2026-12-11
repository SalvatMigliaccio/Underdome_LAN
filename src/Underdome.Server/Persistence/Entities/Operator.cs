namespace Underdome.Server.Persistence.Entities;

/// <summary>Operatore del pannello di gestione (piano 016, par. 5.1; PN-14, SC-14).
/// Il PIN non e' mai salvato in chiaro: solo hash PBKDF2-SHA256 con pepper DPAPI.</summary>
// Req: PN-14, SC-14, SC-13
#pragma warning disable CA1716 // Nome dell'entita' fissato dal modello dati (docs/04-progettazione-tecnica.md par. 2, piano 016).
public sealed class Operator
#pragma warning restore CA1716
{
    public Guid Id { get; set; }

    public required string Name { get; set; }

    /// <summary>Hash del PIN nel formato <c>v1$&lt;iterations&gt;$&lt;saltB64&gt;$&lt;hashB64&gt;</c> (Q04, Q42).</summary>
    public required string PinHash { get; set; }

    public OperatorRole Role { get; set; }

    public bool IsEnabled { get; set; } = true;

    public int FailedAttempts { get; set; }

    public DateTimeOffset? LockedUntil { get; set; }

    /// <summary>Timbro di sicurezza casuale (16 byte Base64url): ruota su cambio PIN, cambio ruolo,
    /// disabilitazione o logout forzato per invalidare subito i cookie attivi (SC-14).</summary>
    public required string SecurityStamp { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
