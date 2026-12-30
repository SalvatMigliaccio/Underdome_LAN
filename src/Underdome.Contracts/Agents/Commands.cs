using System.Text.Json.Serialization;

namespace Underdome.Contracts.Agents;

/// <summary>Tipo di comando verso l'agente: elenco chiuso (AG-03), piu' <c>BeginCleanup</c> (D-27).
/// I valori numerici viaggiano nel protocollo e il server li salva come testo: non rinominare, aggiungere in fondo.</summary>
// Req: AG-03
public enum CommandType
{
    GrantAccess = 0,
    DenyAccess = 1,
    OpenSession = 2,
    EndSession = 3,
    PauseSession = 4,
    ResumeSession = 5,
    Lock = 6,
    ShowMessage = 7,
    CloseApp = 8,
    Shutdown = 9,
    Restart = 10,
    EnterMaintenance = 11,
    ExitMaintenance = 12,
    RetryCleanup = 13,
    BeginCleanup = 14,
}

/// <summary>Esito di un comando dichiarato dall'agente.</summary>
// Req: AG-03, NF-02
public enum CommandOutcome
{
    Succeeded = 0,
    Failed = 1,
    Rejected = 2,
    Expired = 3,
}

/// <summary>Motivo del rifiuto di una richiesta di accesso.</summary>
public enum AccessDenialReason
{
    Rejected = 0,
    Expired = 1,
}

/// <summary>Comando con id (idempotente) e scadenza.</summary>
// Req: AG-03, NF-02
public sealed record CommandEnvelope(
    Guid CommandId,
    CommandType Type,
    CommandPayload? Payload,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt);

/// <summary>Esito di un comando (metodo <c>CommandResult</c> dell'hub).</summary>
public sealed record CommandResultMessage(Guid CommandId, CommandOutcome Outcome, string? ErrorCode);

/// <summary>Base dei payload dei comandi: elenco chiuso, discriminatore <c>kind</c>; un valore sconosciuto
/// e' un errore di deserializzazione.</summary>
// Req: AG-03
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(GrantAccessPayload), "GrantAccess")]
[JsonDerivedType(typeof(DenyAccessPayload), "DenyAccess")]
[JsonDerivedType(typeof(SessionPayload), "Session")]
[JsonDerivedType(typeof(ShowMessagePayload), "ShowMessage")]
[JsonDerivedType(typeof(CloseAppPayload), "CloseApp")]
[JsonDerivedType(typeof(RetryCleanupPayload), "RetryCleanup")]
public abstract record CommandPayload;

/// <summary>Payload di <c>GrantAccess</c>.</summary>
public sealed record GrantAccessPayload(Guid AccessRequestId, Guid SessionId) : CommandPayload;

/// <summary>Payload di <c>DenyAccess</c>.</summary>
public sealed record DenyAccessPayload(Guid AccessRequestId, AccessDenialReason Reason) : CommandPayload;

/// <summary>Payload di <c>OpenSession</c>, <c>EndSession</c>, <c>PauseSession</c>, <c>ResumeSession</c>, <c>BeginCleanup</c>.</summary>
public sealed record SessionPayload(Guid SessionId) : CommandPayload;

/// <summary>Payload di <c>ShowMessage</c>.</summary>
public sealed record ShowMessagePayload(string Text) : CommandPayload;

/// <summary>Payload di <c>CloseApp</c>.</summary>
public sealed record CloseAppPayload(Guid CatalogItemId) : CommandPayload;

/// <summary>Payload facoltativo di <c>RetryCleanup</c> (piano 076, I-3): il server lo invia solo con
/// <c>SkipRedirectionCheck = true</c>; senza payload la pulizia esegue il controllo dei reindirizzamenti come prima
/// (compatibilita' con agenti non aggiornati, D-15).</summary>
// Req: AG-03, SC-06, D-22
public sealed record RetryCleanupPayload(bool SkipRedirectionCheck) : CommandPayload;
