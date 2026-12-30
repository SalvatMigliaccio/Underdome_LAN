using System.Text.Json.Serialization;
using Underdome.Contracts.Stations;

namespace Underdome.Contracts.Shell;

/// <summary>Valori del discriminatore <c>type</c> dei messaggi della pipe (piano 034, par. 5.1).</summary>
// Req: AG-07
public static class ShellMessageTypes
{
    public const string ShellHello = "shellHello";
    public const string GetSnapshot = "getSnapshot";
    public const string RequestAccess = "requestAccess";
    public const string CancelAccessRequest = "cancelAccessRequest";
    public const string LaunchItem = "launchItem";
    public const string CloseItem = "closeItem";
    public const string EndSession = "endSession";
    public const string CallStaff = "callStaff";
    public const string ForegroundReport = "foregroundReport";
    public const string CloseWindowsDone = "closeWindowsDone";
    public const string Result = "result";
    public const string Snapshot = "snapshot";
    public const string StateChanged = "stateChanged";
    public const string SessionTick = "sessionTick";
    public const string CatalogChanged = "catalogChanged";
    public const string LaunchProgress = "launchProgress";
    public const string ForegroundChanged = "foregroundChanged";
    public const string ShowMessage = "showMessage";
    public const string AccessRequestChanged = "accessRequestChanged";
    public const string ConnectivityChanged = "connectivityChanged";
    public const string CloseWindows = "closeWindows";
    public const string ShellInfo = "shellInfo";
    public const string AgentLinkChanged = "agentLinkChanged";
}

/// <summary>
/// Base dei messaggi della pipe shell↔agente e del ponte shell↔frontend: elenco chiuso, discriminatore <c>type</c>;
/// un valore sconosciuto è un errore di deserializzazione (docs/04-progettazione-tecnica.md par. 5).
/// La shell non passa mai comandi o percorsi: solo id del catalogo (AG-07).
/// </summary>
// Req: AG-07, AG-04, AG-10, FE-04
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ShellHello), ShellMessageTypes.ShellHello)]
[JsonDerivedType(typeof(GetSnapshot), ShellMessageTypes.GetSnapshot)]
[JsonDerivedType(typeof(RequestAccess), ShellMessageTypes.RequestAccess)]
[JsonDerivedType(typeof(CancelAccessRequest), ShellMessageTypes.CancelAccessRequest)]
[JsonDerivedType(typeof(LaunchItem), ShellMessageTypes.LaunchItem)]
[JsonDerivedType(typeof(CloseItem), ShellMessageTypes.CloseItem)]
[JsonDerivedType(typeof(EndSession), ShellMessageTypes.EndSession)]
[JsonDerivedType(typeof(CallStaff), ShellMessageTypes.CallStaff)]
[JsonDerivedType(typeof(ForegroundReport), ShellMessageTypes.ForegroundReport)]
[JsonDerivedType(typeof(CloseWindowsDone), ShellMessageTypes.CloseWindowsDone)]
[JsonDerivedType(typeof(RequestResult), ShellMessageTypes.Result)]
[JsonDerivedType(typeof(SnapshotResult), ShellMessageTypes.Snapshot)]
[JsonDerivedType(typeof(StateChanged), ShellMessageTypes.StateChanged)]
[JsonDerivedType(typeof(SessionTickNotification), ShellMessageTypes.SessionTick)]
[JsonDerivedType(typeof(CatalogChangedNotification), ShellMessageTypes.CatalogChanged)]
[JsonDerivedType(typeof(LaunchProgress), ShellMessageTypes.LaunchProgress)]
[JsonDerivedType(typeof(ForegroundChanged), ShellMessageTypes.ForegroundChanged)]
[JsonDerivedType(typeof(ShowMessage), ShellMessageTypes.ShowMessage)]
[JsonDerivedType(typeof(AccessRequestChanged), ShellMessageTypes.AccessRequestChanged)]
[JsonDerivedType(typeof(ConnectivityChanged), ShellMessageTypes.ConnectivityChanged)]
[JsonDerivedType(typeof(CloseWindows), ShellMessageTypes.CloseWindows)]
[JsonDerivedType(typeof(ShellInfo), ShellMessageTypes.ShellInfo)]
[JsonDerivedType(typeof(AgentLinkChanged), ShellMessageTypes.AgentLinkChanged)]
public abstract record ShellMessage;

// ---- shell → agente ----

/// <summary>Primo messaggio della shell sulla pipe (solo shell).</summary>
public sealed record ShellHello(Guid RequestId, int ProtocolVersion, string ShellVersion) : ShellMessage;

/// <summary>Richiesta della fotografia completa.</summary>
public sealed record GetSnapshot(Guid RequestId) : ShellMessage;

/// <summary>Richiesta di accesso del cliente (CV-03).</summary>
public sealed record RequestAccess(Guid RequestId) : ShellMessage;

/// <summary>Annullamento della richiesta di accesso.</summary>
public sealed record CancelAccessRequest(Guid RequestId) : ShellMessage;

/// <summary>Avvio di una voce del catalogo: solo l'id, mai comandi o percorsi (AG-07).</summary>
public sealed record LaunchItem(Guid RequestId, Guid CatalogItemId) : ShellMessage;

/// <summary>Chiusura di una voce del catalogo in esecuzione.</summary>
public sealed record CloseItem(Guid RequestId, Guid CatalogItemId) : ShellMessage;

/// <summary>Fine della sessione chiesta dal cliente.</summary>
public sealed record EndSession(Guid RequestId) : ShellMessage;

/// <summary>Chiamata del gestore.</summary>
public sealed record CallStaff(Guid RequestId) : ShellMessage;

/// <summary>Processo della finestra in primo piano letto dalla shell; null se nessuno (solo shell, Q61).</summary>
// Req: AG-04, FE-04
public sealed record ForegroundReport(int? ProcessId) : ShellMessage;

/// <summary>Esito di <see cref="CloseWindows"/>: finestre a cui è stato mandato <c>WM_CLOSE</c> (solo shell, Q73).</summary>
// Req: AG-10
public sealed record CloseWindowsDone(Guid OperationId, int WindowsSignalled) : ShellMessage;

// ---- agente → shell ----

/// <summary>Esito di una richiesta; <paramref name="ErrorCode"/> da <see cref="ShellProtocol.ErrorCodes"/>.</summary>
// Req: CV-03
public sealed record RequestResult(Guid RequestId, ShellRequestOutcome Outcome, string? ErrorCode) : ShellMessage;

/// <summary>Risposta a <see cref="GetSnapshot"/>.</summary>
public sealed record SnapshotResult(Guid RequestId, StationSnapshot Snapshot) : ShellMessage;

/// <summary>Cambio di stato della postazione.</summary>
public sealed record StateChanged(
    [property: JsonConverter(typeof(JsonStringEnumConverter<StationState>))] StationState State,
    Guid? SessionId) : ShellMessage;

/// <summary>Aggiornamento di tempo e importo stimati (TR-07).</summary>
// Req: TR-07
public sealed record SessionTickNotification(SessionTick Tick) : ShellMessage;

/// <summary>Il catalogo è cambiato: il frontend chiede una nuova fotografia.</summary>
// Req: FE-09
public sealed record CatalogChangedNotification(long CatalogVersion) : ShellMessage;

/// <summary>Avanzamento dell'avvio di una voce.</summary>
public sealed record LaunchProgress(Guid CatalogItemId, LaunchStep Step, string? ErrorCode) : ShellMessage;

/// <summary>Cosa c'è in primo piano, ricavato dall'agente da <see cref="ForegroundReport"/> (Q61).</summary>
// Req: AG-04, FE-04
public sealed record ForegroundChanged(bool ShellInForeground, bool GameInForeground, Guid? CatalogItemId) : ShellMessage;

/// <summary>Messaggio del gestore da mostrare al cliente.</summary>
public sealed record ShowMessage(string Text, DateTimeOffset ReceivedAt) : ShellMessage;

/// <summary>Cambio di stato della richiesta di accesso (CV-03).</summary>
// Req: CV-03
public sealed record AccessRequestChanged(AccessRequestStatus Status) : ShellMessage;

/// <summary>Collegamento dell'agente al server.</summary>
public sealed record ConnectivityChanged(bool ServerOnline) : ShellMessage;

/// <summary>Chiusura ordinata: la shell manda <c>WM_CLOSE</c> alle finestre di questi processi (solo shell, Q73).</summary>
// Req: AG-10
public sealed record CloseWindows(Guid OperationId, IReadOnlyList<int> ProcessIds) : ShellMessage;

// ---- shell → frontend ----

/// <summary>Informazioni della shell per il frontend: base delle immagini locali e versione (FE-11).</summary>
// Req: FE-11
public sealed record ShellInfo(string MediaBaseUrl, int ProtocolVersion) : ShellMessage;

/// <summary>
/// Stato della pipe shell↔agente, generato dalla shell per il frontend (piano 066). Mai accettato dalla pipe, mai
/// inoltrato all'agente.
/// </summary>
// Req: NF-04, AG-07
public sealed record AgentLinkChanged(bool Connected) : ShellMessage;
