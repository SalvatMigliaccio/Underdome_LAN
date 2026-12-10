namespace Underdome.Domain.Sessions;

/// <summary>
/// Evento di sessione immutabile (TR-04). <paramref name="Id"/> rende idempotente la ricezione:
/// due eventi con lo stesso Id sono lo stesso evento. Gli orari sono in UTC.
/// </summary>
/// <param name="Id">Identificatore unico dell'evento.</param>
/// <param name="Type">Tipo dell'evento.</param>
/// <param name="OccurredAt">Istante in cui l'evento è avvenuto.</param>
/// <param name="Sequence">Numero di sequenza della sorgente, se c'è: spareggia gli eventi allo stesso istante.</param>
/// <param name="Data">Dati specifici del tipo (obbligatori per GapDetected, GapResolved, Adjusted).</param>
public sealed record SessionEvent(
    Guid Id,
    SessionEventType Type,
    DateTimeOffset OccurredAt,
    long? Sequence = null,
    SessionEventData? Data = null);
