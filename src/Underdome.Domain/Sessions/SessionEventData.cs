namespace Underdome.Domain.Sessions;

/// <summary>Dati specifici di un <see cref="SessionEvent"/>. Nessun dato porta una tariffa (TR-01, D-23).</summary>
public abstract record SessionEventData;

/// <summary>Gioco avviato o chiuso.</summary>
/// <param name="CatalogItemId">Voce del catalogo, se nota.</param>
/// <param name="ProcessName">Nome del processo, se noto.</param>
public sealed record GameData(Guid? CatalogItemId, string? ProcessName) : SessionEventData;

/// <summary>Intervallo <c>[From, To)</c> senza heartbeat (TR-06).</summary>
/// <param name="From">Inizio del buco.</param>
/// <param name="To">Fine del buco; non prima di <paramref name="From"/>.</param>
public sealed record GapDetectedData(DateTimeOffset From, DateTimeOffset To) : SessionEventData;

/// <summary>Decisione del gestore su un buco (TR-06). Vale l'ultima per lo stesso buco.</summary>
/// <param name="GapEventId">Id dell'evento <see cref="SessionEventType.GapDetected"/>.</param>
/// <param name="Billable">Se il buco si fattura.</param>
public sealed record GapResolvedData(Guid GapEventId, bool Billable) : SessionEventData;

/// <summary>
/// Correzione manuale (PN-09). Inizio e fine valgono per campo dall'ultima correzione che li valorizza;
/// l'importo vale solo se lo porta l'ultima correzione (Q05).
/// </summary>
/// <param name="Reason">Motivo della correzione.</param>
/// <param name="NewStart">Nuovo inizio del tempo, se cambia.</param>
/// <param name="NewEnd">Nuova fine del tempo, se cambia.</param>
/// <param name="AmountOverrideCents">Importo imposto in centesimi, se c'è.</param>
public sealed record AdjustedData(
    string Reason,
    DateTimeOffset? NewStart,
    DateTimeOffset? NewEnd,
    long? AmountOverrideCents) : SessionEventData;
