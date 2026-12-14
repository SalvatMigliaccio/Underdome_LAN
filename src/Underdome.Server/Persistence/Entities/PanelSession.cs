namespace Underdome.Server.Persistence.Entities;

/// <summary>Sessione del pannello registrata sul server (piano 029, par. 5.1; SC-14, PN-14).
/// L'id finisce nel cookie come claim <c>panel_session_id</c>: non e' una credenziale (il cookie e'
/// cifrato e firmato con Data Protection), quindi puo' comparire nei log e nell'audit.</summary>
// Req: SC-14, PN-14
public sealed class PanelSession
{
    public Guid Id { get; set; }

    public Guid OperatorId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Ultima richiesta interattiva vista dal server (le richieste di background e l'hub non la aggiornano).</summary>
    public DateTimeOffset LastSeenAt { get; set; }
}
