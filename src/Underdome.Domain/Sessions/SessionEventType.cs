namespace Underdome.Domain.Sessions;

/// <summary>
/// Tipi degli eventi di sessione salvati sul server: sono la fonte di verità del tempo e del conto
/// (TR-04, docs/04-progettazione-tecnica.md par. 2).
/// </summary>
public enum SessionEventType
{
    /// <summary>Accesso concesso: la sessione è aperta, il tempo non è ancora partito (TR-03).</summary>
    Opened,

    /// <summary>Primo avvio di un gioco: da qui parte il tempo (TR-03).</summary>
    FirstGameStarted,

    /// <summary>Avvio di un gioco successivo al primo. Non incide sul calcolo.</summary>
    GameStarted,

    /// <summary>Chiusura di un gioco. Non ferma il tempo.</summary>
    GameStopped,

    /// <summary>Pausa decisa dal gestore (TR-05).</summary>
    Paused,

    /// <summary>Ripresa dopo una pausa (TR-05).</summary>
    Resumed,

    /// <summary>Intervallo senza heartbeat rilevato dal server (TR-06), con <see cref="GapDetectedData"/>.</summary>
    GapDetected,

    /// <summary>Decisione del gestore su un buco (TR-06), con <see cref="GapResolvedData"/>.</summary>
    GapResolved,

    /// <summary>Correzione manuale (PN-09), con <see cref="AdjustedData"/>.</summary>
    Adjusted,

    /// <summary>Richiesta di chiusura. Non incide sul calcolo.</summary>
    CloseRequested,

    /// <summary>Sessione chiusa: fine del tempo.</summary>
    Closed,
}
