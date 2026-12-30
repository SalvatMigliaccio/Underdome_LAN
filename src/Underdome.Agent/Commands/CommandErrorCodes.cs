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

    /// <summary>Nessun gestore per il tipo di comando.</summary>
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

    /// <summary>Voce del catalogo sconosciuta all'agente (<c>CloseApp</c>, piano 045).</summary>
    public const string UnknownItem = "unknown-item";

    /// <summary>Chiusura di una voce non riuscita: processi rimasti dopo la terminazione (piano 045; mai i nomi).</summary>
    public const string CloseFailed = "close-failed";

    /// <summary>Passo <c>CloseClientApplications</c>: processi del cliente ancora in esecuzione (piano 045, SC-10).</summary>
    public const string AppsStillRunning = "apps-still-running";

    /// <summary>Errore dell'API di spegnimento o del privilegio (piano 045; codice Win32 solo nel log).</summary>
    public const string ShutdownFailed = "shutdown-failed";

    /// <summary>Passo <c>InspectProfileRedirections</c>: cartelle o variabili del cliente fuori dal profilo (piano 071, Q118).</summary>
    public const string ProfileRedirected = "profile-redirected";

    /// <summary>Passo <c>LogoffClientSession</c>: sessioni del cliente ancora presenti dopo il logout (piano 071).</summary>
    public const string LogoffFailed = "logoff-failed";

    /// <summary>Passo <c>DeleteClientProfile</c>: profilo non eliminato o SID del cliente non ammesso (piano 071).</summary>
    public const string ProfileDeleteFailed = "profile-delete-failed";

    /// <summary>Passo <c>DeleteClientProfile</c>: restano chiavi o file del profilo dopo l'eliminazione (piano 071).</summary>
    public const string ProfileRemnants = "profile-remnants";

    /// <summary>Passo <c>CleanLauncherData</c>: file di un launcher non cancellati (piano 071).</summary>
    public const string LauncherCleanFailed = "launcher-clean-failed";

    /// <summary>Passo <c>AwaitFreshClientSession</c>: nessun nuovo accesso con profilo nuovo entro il tempo (piano 071, Q117).</summary>
    public const string FreshSessionTimeout = "fresh-session-timeout";

    /// <summary>Passo <c>AwaitFreshClientSession</c>: Windows ha caricato un profilo temporaneo (piano 071, Q117).</summary>
    public const string TemporaryProfile = "temporary-profile";

    /// <summary>
    /// Passi 2-4 e 6 della pulizia: utente cliente amministratore, in un gruppo vietato, fuori dal gruppo richiesto o con gruppi
    /// non verificabili; nessuna sessione o profilo toccati (piano 077, Q130 = A).
    /// </summary>
    public const string ClientAccountRejected = "client-account-rejected";

    /// <summary>Vero se <paramref name="code"/> rispetta il formato dei codici (<c>[a-z0-9-]</c>, 1-64 caratteri).</summary>
    public static bool IsValid(string? code) =>
        code is { Length: > 0 and <= 64 } && code.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');
}
