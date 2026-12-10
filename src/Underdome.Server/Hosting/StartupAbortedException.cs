namespace Underdome.Server.Hosting;

/// <summary>
/// L'avvio e' stato interrotto da chi ha rilevato l'errore (database, certificati, ACL), che ha gia'
/// registrato il proprio evento <c>Critical</c> e impostato il codice di uscita in <see cref="HostExitState"/>
/// (D-30). Il messaggio e' sicuro per i log: niente eccezione interna, niente dati dei file.
/// </summary>
// Req: SV-01, D-30
public sealed class StartupAbortedException : Exception
{
    public StartupAbortedException()
    {
    }

    public StartupAbortedException(string message)
        : base(message)
    {
    }

    public StartupAbortedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
