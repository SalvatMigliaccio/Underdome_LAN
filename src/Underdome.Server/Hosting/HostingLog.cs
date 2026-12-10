namespace Underdome.Server.Hosting;

/// <summary>Messaggi di log dell'host con EventId fissi (piano 007, par. 5.5). Mai segreti nei parametri.</summary>
internal static partial class HostingLog
{
    [LoggerMessage(EventId = 1000, EventName = "HostCrashed", Level = LogLevel.Critical,
        Message = "Il server si e' fermato per un errore non gestito.")]
    public static partial void HostCrashed(ILogger logger, Exception exception);

    // Req: SV-05 - porta occupata: nessun ripiego su un'altra porta (Q09).
    [LoggerMessage(EventId = 1001, EventName = "PortInUse", Level = LogLevel.Critical,
        Message = "Porta gia' in uso: impossibile ascoltare su {Addresses}. Il server non parte (SV-05).")]
    public static partial void PortInUse(ILogger logger, IEnumerable<string> addresses);

    [LoggerMessage(EventId = 1002, EventName = "InvalidConfiguration", Level = LogLevel.Critical,
        Message = "Configurazione non valida, il server non parte: {Failures}")]
    public static partial void InvalidConfiguration(ILogger logger, IEnumerable<string> failures);

    // Req: SC-13 - seconda linea di difesa sugli indirizzi realmente aperti.
    [LoggerMessage(EventId = 1003, EventName = "InsecureAddressBound", Level = LogLevel.Critical,
        Message = "SC-13: il server ascolta su indirizzi non HTTPS ({Addresses}); arresto.")]
    public static partial void InsecureAddressBound(ILogger logger, IEnumerable<string> addresses);

    // Req: D-30 - il componente che ha interrotto l'avvio ha gia' registrato la causa con il proprio EventId.
    [LoggerMessage(EventId = 1004, EventName = "StartupAborted", Level = LogLevel.Error,
        Message = "Avvio interrotto: codice di uscita {ExitCode} (la causa e' nell'evento Critical precedente).")]
    public static partial void StartupAborted(ILogger logger, int exitCode);

    [LoggerMessage(EventId = 1010, EventName = "DataDirectoryCreated", Level = LogLevel.Information,
        Message = "Cartella dei dati creata: {Path} (ACL ristretta: {RestrictAcl}).")]
    public static partial void DataDirectoryCreated(ILogger logger, string path, bool restrictAcl);

    [LoggerMessage(EventId = 1011, EventName = "DataDirectoryAclTooOpen", Level = LogLevel.Warning,
        Message = "La cartella dei dati {Path} e' leggibile da Users, Authenticated Users o Everyone: restringi l'ACL (SC-13). Ammesso solo in Development.")]
    public static partial void DataDirectoryAclTooOpen(ILogger logger, string path);

    // Req: SC-13, D-31 - fuori da Development una cartella dei dati leggibile da gruppi ampi blocca l'avvio.
    [LoggerMessage(EventId = 1012, EventName = "DataDirectoryAclRejected", Level = LogLevel.Critical,
        Message = "La cartella dei dati {Path} e' leggibile da Users, Authenticated Users o Everyone: il server non parte (SC-13, D-31). Restringi l'ACL (guida di installazione, passo 6).")]
    public static partial void DataDirectoryAclRejected(ILogger logger, string path);
}
