namespace Underdome.Server.Wake;

/// <summary>Maschera dei giorni della settimana per <c>WakeSchedule.DaysOfWeek</c> (bit <c>1 &lt;&lt; (int)DayOfWeek</c>).</summary>
// Req: WL-02
[Flags]
public enum WakeDaysOfWeek
{
    None = 0,
    Sunday = 1 << DayOfWeek.Sunday,
    Monday = 1 << DayOfWeek.Monday,
    Tuesday = 1 << DayOfWeek.Tuesday,
    Wednesday = 1 << DayOfWeek.Wednesday,
    Thursday = 1 << DayOfWeek.Thursday,
    Friday = 1 << DayOfWeek.Friday,
    Saturday = 1 << DayOfWeek.Saturday,
    MondayToSaturday = Monday | Tuesday | Wednesday | Thursday | Friday | Saturday,
    All = Sunday | Monday | Tuesday | Wednesday | Thursday | Friday | Saturday,
}

/// <summary>Helper sulla maschera dei giorni di una sveglia programmata.</summary>
// Req: WL-02
public static class WakeDaysOfWeekExtensions
{
    public static bool Includes(int daysOfWeekMask, DayOfWeek day)
        => (daysOfWeekMask & (1 << (int)day)) != 0;

    public static int ToMask(this WakeDaysOfWeek days) => (int)days;
}
