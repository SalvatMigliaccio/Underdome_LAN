using Underdome.Contracts.Stations;

namespace Underdome.Contracts.Agents;

/// <summary>Primo messaggio dell'agente dopo il collegamento all'hub (par. 4).</summary>
// Req: AG-02, WL-01, TR-04
public sealed record AgentHello(
    int ProtocolVersion,
    string AgentVersion,
    string MacAddress,
    StationState LocalState,
    Guid? OpenSessionId,
    long LastAckedSequence,
    Guid? LastExecutedCommandId,
    long CatalogVersion,
    DateTimeOffset BootedAt);

/// <summary>Risposta a <see cref="AgentHello"/>: ora e configurazione del server, comandi pendenti, stato autorevole
/// della postazione e sessione aperta (Q72, piano 034 par. 5.2; campi aggiunti in coda).</summary>
// Req: AG-02, AG-03, TR-07
public sealed record HelloResponse(
    DateTimeOffset ServerTime,
    StationConfig Config,
    long CatalogVersion,
    long ServerLastSequence,
    IReadOnlyList<CommandEnvelope> PendingCommands,
    StationState ServerState,
    SessionView? OpenSession);

/// <summary>Configurazione della postazione inviata dal server (tariffa e minimo servono solo alla stima, TR-07).</summary>
/// <param name="StationNumber">Numero della postazione.</param>
/// <param name="DisplayName">Nome mostrato della postazione.</param>
/// <param name="ProfileName">Nome del profilo assegnato (PN-13).</param>
/// <param name="OverlayCombo">Combinazione dell'overlay del profilo.</param>
/// <param name="RateCentsPerHour">Tariffa in centesimi all'ora, solo per la stima (TR-07).</param>
/// <param name="MinimumMinutes">Minimo di fatturazione in minuti, solo per la stima (TR-07).</param>
/// <param name="HeartbeatIntervalSeconds">Intervallo degli heartbeat.</param>
/// <param name="ExcludedInputDevices">Dispositivi di input esclusi dalla navigazione: sottostringhe confrontate senza
/// distinzione di maiuscole con l'identificativo del controller letto dal frontend (Gamepad API <c>id</c>); FE-07.
/// Campo in coda (piano 057): <c>null</c> (server vecchio o campo assente) equivale a nessuna esclusione.</param>
// Req: TR-01, TR-07, FE-07, NF-09
public sealed record StationConfig(
    int StationNumber,
    string DisplayName,
    string ProfileName,
    string OverlayCombo,
    long RateCentsPerHour,
    int MinimumMinutes,
    int HeartbeatIntervalSeconds,
    IReadOnlyList<string>? ExcludedInputDevices = null);
