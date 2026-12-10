namespace Underdome.Server.Persistence.Entities;

/// <summary>Accensione programmata (WL-02). <c>LocalTime</c> e' l'ora di Europe/Rome, salvata come <c>HH:mm</c>.</summary>
// Req: WL-02
public sealed class WakeSchedule
{
    public Guid Id { get; set; }

    /// <summary>Elenco JSON degli Id delle postazioni; vuoto = tutte.</summary>
    public required string StationIdsJson { get; set; }

    public TimeOnly LocalTime { get; set; }

    /// <summary>Giorni della settimana come flag intero.</summary>
    public int DaysOfWeek { get; set; }

    public bool IsEnabled { get; set; }

    public bool ThenMaintenance { get; set; }

    public DateTimeOffset? LastFiredAt { get; set; }
}
