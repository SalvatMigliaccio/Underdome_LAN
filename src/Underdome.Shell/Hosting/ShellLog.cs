using Microsoft.Extensions.Logging;

namespace Underdome.Shell.Hosting;

/// <summary>Eventi di log della shell con EventId stabili (piano 042). Mai il contenuto dei messaggi, solo tipo e motivo.</summary>
// Req: SC-01, NF-09
internal static partial class ShellLog
{
    // 2000-2099: avvio e finestra.
    [LoggerMessage(EventId = 2001, EventName = "InvalidConfiguration", Level = LogLevel.Critical,
        Message = "Configurazione della shell non valida: {Failures} La shell non parte (codice 3).")]
    public static partial void InvalidConfiguration(ILogger logger, IEnumerable<string> failures);

    [LoggerMessage(EventId = 2002, EventName = "SecondInstance", Level = LogLevel.Information,
        Message = "Shell gia' in esecuzione in questa sessione: la nuova istanza esce.")]
    public static partial void SecondInstance(ILogger logger);

    [LoggerMessage(EventId = 2003, EventName = "WebViewUnavailable", Level = LogLevel.Error,
        Message = "WebView2 non disponibile: l'interfaccia non si puo' mostrare.")]
    public static partial void WebViewUnavailable(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 2004, EventName = "BrowserProcessExited", Level = LogLevel.Error,
        Message = "Il processo del browser di WebView2 e' terminato ({Kind}): la shell esce con codice 1.")]
    public static partial void BrowserProcessFailed(ILogger logger, string kind);

    [LoggerMessage(EventId = 2005, EventName = "RenderProcessReload", Level = LogLevel.Warning,
        Message = "Il processo di rendering di WebView2 e' terminato: ricarico la pagina.")]
    public static partial void RenderProcessReload(ILogger logger);

    [LoggerMessage(EventId = 2006, EventName = "NavigationBlocked", Level = LogLevel.Warning,
        Message = "Navigazione bloccata verso uno schema o un host non ammesso ({Scheme}://{Host}).")]
    public static partial void NavigationBlocked(ILogger logger, string scheme, string host);

    [LoggerMessage(EventId = 2007, EventName = "NavigationFailed", Level = LogLevel.Error,
        Message = "Caricamento dell'interfaccia non riuscito ({Status}).")]
    public static partial void NavigationFailed(ILogger logger, string status);

    [LoggerMessage(EventId = 2008, EventName = "DevServerIgnored", Level = LogLevel.Warning,
        Message = "Shell:DevServerUrl ignorato: ammesso solo in Development e solo come http://localhost:<porta>.")]
    public static partial void DevServerIgnored(ILogger logger);

    [LoggerMessage(EventId = 2009, EventName = "ShellCrashed", Level = LogLevel.Critical,
        Message = "Errore non gestito: la shell esce (codice 1).")]
    public static partial void ShellCrashed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 2010, EventName = "ShellArgumentsIgnored", Level = LogLevel.Warning,
        Message = "Argomenti della riga di comando ignorati: la shell Release legge solo appsettings.json.")]
    public static partial void ShellArgumentsIgnored(ILogger logger);

    [LoggerMessage(EventId = 2011, EventName = "WebView2VariablesCleared", Level = LogLevel.Debug,
        Message = "Variabili WEBVIEW2_ tolte dall'ambiente della shell: {Count}.")]
    public static partial void WebView2VariablesCleared(ILogger logger, int count);

    // 2100-2199: pipe dell'agente.
    [LoggerMessage(EventId = 2101, EventName = "AgentConnected", Level = LogLevel.Information,
        Message = "Collegata all'agente (processo {ProcessId}).")]
    public static partial void AgentConnected(ILogger logger, int processId);

    [LoggerMessage(EventId = 2102, EventName = "AgentDisconnected", Level = LogLevel.Warning,
        Message = "Collegamento con l'agente perso ({Reason}).")]
    public static partial void AgentDisconnected(ILogger logger, string reason);

    [LoggerMessage(EventId = 2103, EventName = "AgentVerificationFailed", Level = LogLevel.Warning,
        Message = "Il server della pipe non e' l'agente (processo {ProcessId}, motivo {Reason}): collegamento chiuso, nessun messaggio inviato.")]
    public static partial void AgentVerificationFailed(ILogger logger, int? processId, string reason);

    [LoggerMessage(EventId = 2104, EventName = "HelloRejected", Level = LogLevel.Error,
        Message = "L'agente ha rifiutato la stretta di mano ({ErrorCode}).")]
    public static partial void HelloRejected(ILogger logger, string? errorCode);

    [LoggerMessage(EventId = 2105, EventName = "AgentMessageDiscarded", Level = LogLevel.Warning,
        Message = "Messaggio dell'agente scartato ({Reason}).")]
    public static partial void AgentMessageDiscarded(ILogger logger, string reason);

    // 2200-2299: ponte con il frontend, primo piano, chiusura ordinata.
    [LoggerMessage(EventId = 2201, EventName = "FrontendMessageDiscarded", Level = LogLevel.Warning,
        Message = "Messaggio del frontend scartato ({Reason}, tipo {Type}).")]
    public static partial void FrontendMessageDiscarded(ILogger logger, string reason, string type);

    [LoggerMessage(EventId = 2202, EventName = "WindowsClosed", Level = LogLevel.Information,
        Message = "Chiusura ordinata {OperationId}: WM_CLOSE inviato a {Count} finestre.")]
    public static partial void WindowsClosed(ILogger logger, Guid operationId, int count);

    [LoggerMessage(EventId = 2203, EventName = "SuspendFailed", Level = LogLevel.Debug,
        Message = "Sospensione di WebView2 non riuscita.")]
    public static partial void SuspendFailed(ILogger logger, Exception exception);
}
