namespace Underdome.Server.Wake;

/// <summary>Sezione <c>Wake</c> (piano 014, par. 5.1; WL-01..03, NF-09). Nessun valore predefinito nel codice:
/// i valori stanno in <c>appsettings.json</c>; una chiave mancante non supera la validazione all'avvio.</summary>
// Req: WL-01, WL-02, WL-03, RT-04, NF-09
public sealed class WakeOptions
{
    public const string SectionName = "Wake";

    /// <summary>Porta UDP di destinazione del magic packet (par. 5.1: 9).</summary>
    public int Port { get; set; }

    /// <summary>Numero di invii del pacchetto per ciascuna destinazione (par. 5.1: 3).</summary>
    public int Repeat { get; set; }

    /// <summary>Pausa in millisecondi tra ripetizioni e tra postazioni in <c>WakeAll</c> (par. 5.1: 100).</summary>
    public int RepeatDelayMilliseconds { get; set; }

    /// <summary>Indirizzi IPv4 di broadcast usati quando nessuna interfaccia locale corrisponde a <c>LastIp</c>
    /// (Q30). Vuoto = usa <c>255.255.255.255</c>.</summary>
    public List<string> BroadcastAddresses { get; set; } = [];

    /// <summary>Intervallo in secondi tra controlli delle sveglie programmate (par. 5.1: 30).</summary>
    public int ScheduleCheckSeconds { get; set; }

    /// <summary>Finestra di recupero in minuti per una sveglia mancata (Q31: 10).</summary>
    public int ScheduleGraceMinutes { get; set; }

    /// <summary>Intervallo in secondi del controllo di scadenza di <c>WakingUp</c> (par. 5.1: 5).</summary>
    public int MonitorIntervalSeconds { get; set; }
}
