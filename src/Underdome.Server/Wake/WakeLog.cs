namespace Underdome.Server.Wake;

/// <summary>Messaggi di log del Wake-on-LAN e delle sveglie programmate (EventId 1300-1320).
/// Solo numeri di postazione, MAC e IP broadcast: mai segreti (regola 5 di CLAUDE.md).</summary>
internal static partial class WakeLog
{
    [LoggerMessage(EventId = 1300, EventName = "WakeSent", Level = LogLevel.Information,
        Message = "Postazione {StationNumber}: magic packet inviato a {Targets} (porta {Port}, {Repeat} invii, MAC {MacAddress}) (WL-01).")]
    public static partial void WakeSent(
        ILogger logger,
        int stationNumber,
        string targets,
        int port,
        int repeat,
        string macAddress);

    [LoggerMessage(EventId = 1301, EventName = "WakeDirectSent", Level = LogLevel.Information,
        Message = "Magic packet diretto per {MacAddress} inviato a {Targets} (porta {Port}, {Repeat} invii, via {Via}) (WL-01).")]
    public static partial void WakeDirectSent(
        ILogger logger,
        string macAddress,
        string targets,
        int port,
        int repeat,
        string via);

    [LoggerMessage(EventId = 1302, EventName = "WakeSendFailed", Level = LogLevel.Warning,
        Message = "Invio del magic packet per {Subject} verso {Target} non riuscito (WL-01).")]
    public static partial void WakeSendFailed(
        ILogger logger,
        string subject,
        string target,
        Exception exception);

    [LoggerMessage(EventId = 1303, EventName = "WakeSucceeded", Level = LogLevel.Information,
        Message = "Postazione {StationNumber}: accensione completata in {ElapsedMs} ms (WL-03).")]
    public static partial void WakeSucceeded(
        ILogger logger,
        int stationNumber,
        long elapsedMs);

    [LoggerMessage(EventId = 1304, EventName = "WakeTimedOut", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: nessun Hello entro il timeout di accensione; passata a Offline con avviso WakeFailed (WL-03).")]
    public static partial void WakeTimedOut(
        ILogger logger,
        int stationNumber);

    [LoggerMessage(EventId = 1305, EventName = "WakeScheduleFired", Level = LogLevel.Information,
        Message = "Sveglia {ScheduleId} eseguita per l'occorrenza {OccurrenceUtc} ({WokenCount} accensioni inviate, {MaintenanceCount} comandi manutenzione, ThenMaintenance={ThenMaintenance}) (WL-02).")]
    public static partial void ScheduleFired(
        ILogger logger,
        Guid scheduleId,
        DateTimeOffset occurrenceUtc,
        int wokenCount,
        int maintenanceCount,
        bool thenMaintenance);

    [LoggerMessage(EventId = 1306, EventName = "WakeScheduleSkipped", Level = LogLevel.Information,
        Message = "Sveglia {ScheduleId} saltata per l'occorrenza {OccurrenceUtc}: ritardo di {DelayMinutes} min oltre la finestra di {GraceMinutes} min (WL-02, Q31).")]
    public static partial void ScheduleSkipped(
        ILogger logger,
        Guid scheduleId,
        DateTimeOffset occurrenceUtc,
        int delayMinutes,
        int graceMinutes);

    [LoggerMessage(EventId = 1307, EventName = "WakeScheduleInvalidStations", Level = LogLevel.Warning,
        Message = "Sveglia {ScheduleId}: StationIdsJson non valido; sveglia saltata (WL-02).")]
    public static partial void ScheduleInvalidStations(
        ILogger logger,
        Guid scheduleId);

    [LoggerMessage(EventId = 1308, EventName = "WakeTimeoutMonitorFailed", Level = LogLevel.Error,
        Message = "Errore durante la verifica della scadenza delle accensioni Wake-on-LAN.")]
    public static partial void TimeoutMonitorFailed(
        ILogger logger,
        Exception exception);

    [LoggerMessage(EventId = 1309, EventName = "WakeScheduleCheckFailed", Level = LogLevel.Error,
        Message = "Errore durante il controllo delle sveglie programmate Wake-on-LAN.")]
    public static partial void ScheduleCheckFailed(
        ILogger logger,
        Exception exception);
}
