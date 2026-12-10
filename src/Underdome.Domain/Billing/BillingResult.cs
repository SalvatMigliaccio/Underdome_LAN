namespace Underdome.Domain.Billing;

/// <summary>Risultato del calcolo del conto di una sessione (TR-02, docs/04-progettazione-tecnica.md par. 7).</summary>
/// <param name="EffectiveSeconds">Secondi di gioco fatturabili, al netto di pause e buchi non fatturabili.</param>
/// <param name="BilledSeconds">Secondi fatturati: il massimo tra effettivi e minimo.</param>
/// <param name="MinimumApplied">Se è scattato il minimo.</param>
/// <param name="AmountCents">Importo in centesimi (eventualmente imposto da una correzione).</param>
/// <param name="PausedSeconds">Secondi di pausa dentro l'intervallo fatturabile.</param>
/// <param name="UnresolvedGaps">Buchi senza decisione del gestore (si fatturano).</param>
/// <param name="IsOverridden">Se l'importo viene dall'ultima correzione (PN-09).</param>
/// <param name="TimeStartedAt">Inizio del tempo; null se nessun gioco è stato avviato.</param>
/// <param name="EndedAt">Fine del tempo: chiusura, correzione oppure <c>now</c>.</param>
public sealed record BillingResult(
    long EffectiveSeconds,
    long BilledSeconds,
    bool MinimumApplied,
    long AmountCents,
    long PausedSeconds,
    int UnresolvedGaps,
    bool IsOverridden,
    DateTimeOffset? TimeStartedAt,
    DateTimeOffset? EndedAt);
