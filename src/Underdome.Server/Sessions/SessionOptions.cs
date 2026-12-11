namespace Underdome.Server.Sessions;

/// <summary>Sezione <c>AccessRequests</c> (piano 012, par. 5.1). Nessun valore predefinito nel codice (NF-09):
/// i valori stanno in <c>appsettings.json</c>; una chiave mancante (0) non supera la validazione.</summary>
// Req: CV-03, NF-09
public sealed class SessionOptions
{
    public const string SectionName = "AccessRequests";

    /// <summary>Intervallo del servizio di scadenza delle richieste di accesso in secondi (par. 5.1: 5 s).</summary>
    public int SweepIntervalSeconds { get; set; }
}
