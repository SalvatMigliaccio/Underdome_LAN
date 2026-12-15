namespace Underdome.Contracts.Shell;

/// <summary>
/// Costanti del protocollo della named pipe shell↔agente (docs/04-progettazione-tecnica.md par. 5; piano 034, par. 5.1).
/// Il nome della pipe non è qui: è configurazione (NF-09).
/// </summary>
// Req: AG-07, NF-09
public static class ShellProtocol
{
    /// <summary>Versione del protocollo della pipe.</summary>
    public const int Version = 1;

    /// <summary>Dimensione massima di un messaggio, in byte.</summary>
    public const int MaxMessageBytes = 65536;

    /// <summary>Codici d'errore di <see cref="RequestResult"/> e <see cref="LaunchProgress"/>: il frontend li traduce (NF-10).</summary>
    // Req: CV-03, NF-10
    public static class ErrorCodes
    {
        /// <summary>Richiesta non ammessa nello stato corrente della postazione.</summary>
        public const string NotAllowedInState = "not-allowed-in-state";

        /// <summary>Voce del catalogo sconosciuta o non assegnata.</summary>
        public const string UnknownItem = "unknown-item";

        /// <summary>Voce non installata sulla postazione.</summary>
        public const string NotInstalled = "not-installed";

        /// <summary>Server non raggiungibile.</summary>
        public const string ServerOffline = "server-offline";

        /// <summary>Avvio non riuscito.</summary>
        public const string LaunchFailed = "launch-failed";

        /// <summary>Operazione già in corso.</summary>
        public const string Busy = "busy";

        /// <summary>Troppe richieste.</summary>
        public const string RateLimited = "rate-limited";

        /// <summary>Versione del protocollo non compatibile.</summary>
        public const string ProtocolMismatch = "protocol-mismatch";

        /// <summary>Risposta della shell quando la pipe con l'agente non è disponibile.</summary>
        public const string AgentUnavailable = "agent-unavailable";
    }
}
