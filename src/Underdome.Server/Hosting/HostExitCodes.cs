namespace Underdome.Server.Hosting;

/// <summary>Codici di uscita del processo (piano 007, par. 5.5; D-30). Con un codice diverso da 0 il
/// Gestore servizi applica le azioni di ripristino (<c>sc.exe failureflag 1</c>).</summary>
public static class HostExitCodes
{
    public const int Success = 0;
    public const int Crashed = 1;
    public const int PortInUse = 2;

    /// <summary>Non avviabile per dati o configurazione: configurazione non valida (EventId 1002) oppure
    /// errore rilevato da un componente con il proprio EventId (database, certificati, ACL; D-30).</summary>
    public const int InvalidConfiguration = 3;
}
