namespace Underdome.Contracts.Stations;

/// <summary>
/// Stato del ciclo di vita della postazione (docs/04-progettazione-tecnica.md par. 3).
/// I valori numerici viaggiano nel protocollo: non riordinarli, aggiungere solo in fondo.
/// </summary>
public enum StationState
{
    /// <summary>Spenta.</summary>
    Off = 0,

    /// <summary>Avvio.</summary>
    Booting = 1,

    /// <summary>Manutenzione.</summary>
    Maintenance = 2,

    /// <summary>Pronta.</summary>
    Ready = 3,

    /// <summary>RichiestaAccesso.</summary>
    AccessRequested = 4,

    /// <summary>SessioneAperta.</summary>
    SessionOpen = 5,

    /// <summary>InGioco.</summary>
    InGame = 6,

    /// <summary>Chiusura.</summary>
    Closing = 7,

    /// <summary>Pulizia.</summary>
    Cleaning = 8,

    /// <summary>Bloccata.</summary>
    Blocked = 9,
}
