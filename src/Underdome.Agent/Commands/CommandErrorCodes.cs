namespace Underdome.Agent.Commands;

/// <summary>
/// Codici d'errore dei comandi e della pulizia (piano 038, par. 5.1): elenco chiuso, solo <c>[a-z0-9-]</c>, al massimo
/// 64 caratteri, mai dettagli di eccezioni o dati del cliente.
/// </summary>
// Req: AG-03, AG-04
internal static class CommandErrorCodes
{
    /// <summary>Payload mancante, del tipo sbagliato o con valori non validi.</summary>
    public const string Malformed = "malformed";

    /// <summary>Nessun gestore per il tipo di comando (spegni, riavvia e chiudi app arrivano nel piano 045).</summary>
    public const string NotSupported = "not-supported";

    /// <summary>Comando non ammesso nello stato locale (famiglia B, piano 038 par. 5.2).</summary>
    public const string NotAllowedInState = "not-allowed-in-state";

    /// <summary>Errore imprevisto dell'agente (dettagli solo nel log).</summary>
    public const string AgentError = "agent-error";

    /// <summary>Pulizia senza i passi di M6 e senza consenso esplicito (Q69).</summary>
    public const string CleanupIncomplete = "cleanup-incomplete";

    /// <summary>Un passo della pulizia ha superato <c>Agent:Cleanup:StepTimeoutSeconds</c>.</summary>
    public const string StepTimeout = "step-timeout";

    /// <summary>Un passo della pulizia e' fallito senza un codice valido.</summary>
    public const string StepFailed = "step-failed";

    /// <summary>Vero se <paramref name="code"/> rispetta il formato dei codici (<c>[a-z0-9-]</c>, 1-64 caratteri).</summary>
    public static bool IsValid(string? code) =>
        code is { Length: > 0 and <= 64 } && code.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');
}
