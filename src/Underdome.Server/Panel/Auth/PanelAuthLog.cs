using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Panel.Auth;

/// <summary>Eventi di log strutturati dell'autenticazione pannello e gestione operatori (piano 016; EventId 1400..1419).
/// Mai PIN, hash, pepper, cookie o token CSRF nei parametri.</summary>
// Req: PN-14, SC-14, SC-13, NF-06, D-30, D-31
internal static partial class PanelAuthLog
{
    [LoggerMessage(EventId = 1400, EventName = "PanelPinPepperUnusable", Level = LogLevel.Critical,
        Message = "SC-14: pepper PIN in {KeysDirectory} non utilizzabile ({Reason}); il server non parte e non rigenera il file (D-30).")]
    public static partial void PinPepperUnusable(ILogger logger, string keysDirectory, string reason);

    [LoggerMessage(EventId = 1401, EventName = "PanelKeysAclRejected", Level = LogLevel.Critical,
        Message = "SC-13: la cartella delle chiavi o i file protetti sono leggibili da Users, Authenticated Users o Everyone ({Paths}); il server non parte (D-31).")]
    public static partial void KeysAclRejected(ILogger logger, IReadOnlyList<string> paths);

    [LoggerMessage(EventId = 1402, EventName = "PanelKeysAclTooOpen", Level = LogLevel.Warning,
        Message = "SC-13: la cartella delle chiavi o i file protetti sono leggibili da gruppi ampi ({Paths}); ammesso solo in Development.")]
    public static partial void KeysAclTooOpen(ILogger logger, IReadOnlyList<string> paths);

    [LoggerMessage(EventId = 1403, EventName = "PanelPinPepperGenerated", Level = LogLevel.Information,
        Message = "Pepper PIN generato e cifrato con DPAPI in {KeysDirectory} (Q42).")]
    public static partial void PinPepperGenerated(ILogger logger, string keysDirectory);

    [LoggerMessage(EventId = 1404, EventName = "PanelLoginSucceeded", Level = LogLevel.Information,
        Message = "Accesso operatore riuscito: {OperatorId} ({OperatorName}, {Role}) da {RemoteIp}.")]
    public static partial void LoginSucceeded(ILogger logger, Guid operatorId, string operatorName, OperatorRole role, string? remoteIp);

    [LoggerMessage(EventId = 1405, EventName = "PanelLoginFailed", Level = LogLevel.Warning,
        Message = "Tentativo di accesso operatore fallito per {OperatorId} da {RemoteIp} ({Reason}).")]
    public static partial void LoginFailed(ILogger logger, Guid operatorId, string? remoteIp, string reason);

    [LoggerMessage(EventId = 1406, EventName = "PanelOperatorLockedOut", Level = LogLevel.Warning,
        Message = "Operatore {OperatorId} ({OperatorName}) bloccato per {LockoutMinutes} minuti dopo {FailedAttempts} tentativi falliti da {RemoteIp}.")]
    public static partial void OperatorLockedOut(ILogger logger, Guid operatorId, string operatorName, int lockoutMinutes, int failedAttempts, string? remoteIp);

    [LoggerMessage(EventId = 1407, EventName = "PanelLoginBlockedByLockout", Level = LogLevel.Warning,
        Message = "Accesso rifiutato per operatore bloccato {OperatorId} da {RemoteIp} (riprova tra {RetryAfterSeconds} s).")]
    public static partial void LoginBlockedByLockout(ILogger logger, Guid operatorId, string? remoteIp, int retryAfterSeconds);

    [LoggerMessage(EventId = 1408, EventName = "PanelLogout", Level = LogLevel.Information,
        Message = "Disconnessione operatore {OperatorId} (sessione {PanelSessionId} cancellata).")]
    public static partial void Logout(ILogger logger, Guid operatorId, Guid panelSessionId);

    [LoggerMessage(EventId = 1409, EventName = "PanelCsrfRejected", Level = LogLevel.Warning,
        Message = "SC-14: richiesta {Method} {Path} rifiutata per verifica CSRF ({Reason}).")]
    public static partial void CsrfRejected(ILogger logger, string method, string path, string reason);

    [LoggerMessage(EventId = 1410, EventName = "PanelSessionInvalidated", Level = LogLevel.Information,
        Message = "Sessione operatore {OperatorId} invalidata ({Reason}).")]
    public static partial void SessionInvalidated(ILogger logger, Guid operatorId, string reason);

    [LoggerMessage(EventId = 1411, EventName = "PanelOperatorCreated", Level = LogLevel.Information,
        Message = "Operatore {OperatorId} ({OperatorName}, {Role}) creato tramite {Via}.")]
    public static partial void OperatorCreated(ILogger logger, Guid operatorId, string operatorName, OperatorRole role, string via);

    [LoggerMessage(EventId = 1412, EventName = "PanelOperatorUpdated", Level = LogLevel.Information,
        Message = "Operatore {OperatorId} ({OperatorName}) aggiornato.")]
    public static partial void OperatorUpdated(ILogger logger, Guid operatorId, string operatorName);

    [LoggerMessage(EventId = 1413, EventName = "PanelOperatorPinChanged", Level = LogLevel.Information,
        Message = "PIN reimpostato per operatore {OperatorId} tramite {Via}.")]
    public static partial void OperatorPinChanged(ILogger logger, Guid operatorId, string via);

    [LoggerMessage(EventId = 1414, EventName = "PanelOperatorUnlocked", Level = LogLevel.Information,
        Message = "Blocco azzerato per operatore {OperatorId}.")]
    public static partial void OperatorUnlocked(ILogger logger, Guid operatorId);

    [LoggerMessage(EventId = 1415, EventName = "PanelOperatorSourceLockedOut", Level = LogLevel.Warning,
        Message = "Accessi dell'operatore {OperatorId} da {RemoteIp} bloccati per {LockoutMinutes} minuti dopo {Failures} tentativi falliti da quella sorgente (NF-04).")]
    public static partial void OperatorSourceLockedOut(ILogger logger, Guid operatorId, string remoteIp, int lockoutMinutes, int failures);

    [LoggerMessage(EventId = 1416, EventName = "PanelLoginBlockedBySourceLockout", Level = LogLevel.Warning,
        Message = "Accesso rifiutato per l'operatore {OperatorId} da {RemoteIp}: sorgente bloccata (riprova tra {RetryAfterSeconds} s).")]
    public static partial void LoginBlockedBySourceLockout(ILogger logger, Guid operatorId, string remoteIp, int retryAfterSeconds);
}
