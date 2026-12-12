namespace Underdome.Contracts.Agents;

/// <summary>
/// Costanti del protocollo agente/server (docs/04-progettazione-tecnica.md par. 4, piano 010).
/// I nomi dei metodi sono stringhe fisse: il client SignalR li usa senza riferimenti al server.
/// </summary>
// Req: SC-13, AG-03, AG-04
public static class AgentProtocol
{
    /// <summary>Versione del protocollo dichiarata dall'agente in <see cref="AgentHello"/> (Q03).</summary>
    public const int Version = 1;

    /// <summary>Percorso dell'hub degli agenti (solo WebSocket, solo HTTPS).</summary>
    public const string HubPath = "/hubs/agent";

    /// <summary>Registrazione della postazione con codice monouso.</summary>
    public const string EnrollPath = "/agent/enroll";

    /// <summary>Catalogo delle voci assegnate alla postazione autenticata (piano 019, FE-09, SC-13).</summary>
    public const string CatalogPath = "/agent/catalog";

    /// <summary>Prefisso dell'endpoint di download media per gli agenti (piano 019, FE-11, SC-13).</summary>
    public const string MediaPathPrefix = "/agent/media";

    /// <summary>Metodi agente -> server.</summary>
    public static class ServerMethods
    {
        public const string Hello = "Hello";
        public const string Heartbeat = "Heartbeat";
        public const string ReportEvents = "ReportEvents";
        public const string CommandResult = "CommandResult";
        public const string ReportInstalled = "ReportInstalled";
        public const string ReportAlert = "ReportAlert";
    }

    /// <summary>Metodi server -> agente (vedi <see cref="IAgentClient"/>).</summary>
    public static class ClientMethods
    {
        public const string ExecuteCommand = "ExecuteCommand";
        public const string CatalogChanged = "CatalogChanged";
        public const string ConfigChanged = "ConfigChanged";
        public const string SessionUpdated = "SessionUpdated";
    }

    /// <summary>Codici di errore dell'hub (<c>HubException.Message</c>): mai dettagli interni.</summary>
    public static class Errors
    {
        public const string HelloRequired = "hello-required";
        public const string UnsupportedProtocol = "unsupported-protocol";
        public const string Malformed = "malformed";
        public const string BatchTooLarge = "batch-too-large";
        public const string RateLimited = "rate-limited";
        public const string NotImplemented = "not-implemented";
    }
}
