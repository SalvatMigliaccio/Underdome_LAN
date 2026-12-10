using Underdome.Server.Time;

namespace Underdome.Server.Backup;

/// <summary>Calcolo puro degli orari del backup (piano 015, par. 5.2): ora di Roma, ora legale come le
/// sveglie del piano 014 (ora inesistente → primo minuto valido, ora doppia → una volta sola).</summary>
// Req: SV-03
public static class BackupSchedule
{
    /// <summary>Primo istante UTC strettamente successivo a <paramref name="afterUtc"/> in cui, nell'ora
    /// locale di <paramref name="zone"/>, sono le <paramref name="dailyAt"/>.</summary>
    public static DateTimeOffset NextOccurrence(DateTimeOffset afterUtc, TimeOnly dailyAt, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(afterUtc, zone).DateTime);

        // Una data al giorno: con l'ora doppia ne esce un solo istante, quindi il backup parte una volta.
        for (var day = localDate.AddDays(-1); ; day = day.AddDays(1))
        {
            var candidate = ServerTimeZone.ToUtc(day.ToDateTime(dailyAt), zone);
            if (candidate > afterUtc)
            {
                return candidate;
            }
        }
    }

    /// <summary>Vero se all'avvio serve un backup di recupero: nessun backup riuscito o l'ultimo e'
    /// piu' vecchio di <paramref name="catchUpAfter"/>.</summary>
    public static bool NeedsCatchUp(DateTimeOffset nowUtc, DateTimeOffset? lastSucceededUtc, TimeSpan catchUpAfter)
        => lastSucceededUtc is not { } last || nowUtc - last > catchUpAfter;
}
