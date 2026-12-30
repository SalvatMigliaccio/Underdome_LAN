using System.Text.Json.Serialization;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;

namespace Underdome.Contracts.Shell;

/// <summary>Esito di una richiesta della shell o del frontend.</summary>
// Req: CV-03
[JsonConverter(typeof(JsonStringEnumConverter<ShellRequestOutcome>))]
public enum ShellRequestOutcome
{
    Accepted,
    Rejected,
    Failed,
}

/// <summary>Passi dell'avvio di una voce del catalogo mostrati al cliente.</summary>
// Req: FE-09, TR-03
[JsonConverter(typeof(JsonStringEnumConverter<LaunchStep>))]
public enum LaunchStep
{
    Requested,
    ProcessStarted,
    LauncherDetected,
    GameDetected,
    Failed,
    TimedOut,
}

/// <summary>Stato della richiesta di accesso visto dal cliente.</summary>
// Req: CV-03
[JsonConverter(typeof(JsonStringEnumConverter<AccessRequestStatus>))]
public enum AccessRequestStatus
{
    None,
    Pending,
    Rejected,
    Expired,
    Cancelled,
    Accepted,
}

/// <summary>Fotografia completa della postazione per il frontend (risposta a <see cref="GetSnapshot"/>).</summary>
/// <remarks><c>ExcludedInputDevices</c>: dispositivi di input da ignorare nella navigazione (profilo della postazione,
/// <c>StationConfig.ExcludedInputDevices</c>, piano 058): vuoto senza configurazione; <see langword="null"/> solo da un agente
/// precedente al piano 058. In coda: <see cref="ShellProtocol.Version"/> invariato.</remarks>
// Req: FE-09, TR-07, CV-03, FE-07
public sealed record StationSnapshot(
    int StationNumber,
    string DisplayName,
    [property: JsonConverter(typeof(JsonStringEnumConverter<StationState>))] StationState State,
    bool ServerOnline,
    SessionTick? Session,
    long RateCentsPerHour,
    int MinimumMinutes,
    AccessRequestStatus AccessRequest,
    long CatalogVersion,
    IReadOnlyList<ShellCatalogItem> Catalog,
    ShowMessage? PendingMessage,
    IReadOnlyList<string>? ExcludedInputDevices = null);

/// <summary>Tempo e importo della sessione per il cliente: solo visualizzazione, il conto lo fa il server (TR-07).</summary>
/// <remarks><c>IsFinal</c>: vero solo con la sessione chiusa dal server (stato <c>Closing</c>, piano 058): secondi e importo sono
/// esattamente quelli del conto del server, senza stima (<c>IsEstimate</c> falso). In coda:
/// <see cref="ShellProtocol.Version"/> invariato.</remarks>
// Req: TR-07, TR-02, PN-06
public sealed record SessionTick(
    Guid SessionId,
    bool TimeStarted,
    bool IsPaused,
    long EffectiveSeconds,
    long EstimatedAmountCents,
    bool IsEstimate,
    DateTimeOffset AsOf,
    bool IsFinal = false);

/// <summary>
/// Voce del catalogo per la shell: mai comando di avvio, argomenti o matcher (AG-07). Le immagini sono nomi di file
/// <c>&lt;sha256&gt;.&lt;ext&gt;</c> da comporre con <see cref="ShellInfo.MediaBaseUrl"/> (FE-11).
/// </summary>
// Req: AG-07, FE-09, FE-10, FE-11
public sealed record ShellCatalogItem(
    Guid Id,
    string Name,
    [property: JsonConverter(typeof(JsonStringEnumConverter<CatalogItemKind>))] CatalogItemKind Kind,
    [property: JsonConverter(typeof(JsonStringEnumConverter<CatalogLauncher>))] CatalogLauncher Launcher,
    string Description,
    string? CoverFileName,
    string? LogoFileName,
    string Row,
    int SortOrder);
