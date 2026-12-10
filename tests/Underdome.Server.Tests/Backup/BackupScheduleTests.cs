using Underdome.Server.Backup;
using Underdome.Server.Time;

namespace Underdome.Server.Tests.Backup;

// Req: SV-03 - orario giornaliero nell'ora di Roma, ora legale come le sveglie del piano 014 (criterio 1).
public sealed class BackupScheduleTests
{
    private static readonly TimeZoneInfo Rome = TimeZoneInfo.FindSystemTimeZoneById("Europe/Rome");
    private static readonly TimeOnly FiveAm = new(5, 0);

    [Fact]
    [Trait("Req", "SV-03")]
    public void NextOccurrence_BeforeTodaysTime_IsTodayInRome()
    {
        // 04:59:30 a Roma in inverno (UTC+1) = 03:59:30 UTC.
        var now = new DateTimeOffset(2026, 12, 10, 3, 59, 30, TimeSpan.Zero);

        var next = BackupSchedule.NextOccurrence(now, FiveAm, Rome);

        Assert.Equal(new DateTimeOffset(2026, 12, 10, 4, 0, 0, TimeSpan.Zero), next);
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public void NextOccurrence_AtOrAfterTodaysTime_IsTomorrow()
    {
        var atFive = new DateTimeOffset(2026, 12, 10, 4, 0, 0, TimeSpan.Zero);

        Assert.Equal(atFive.AddDays(1), BackupSchedule.NextOccurrence(atFive, FiveAm, Rome));
        Assert.Equal(atFive.AddDays(1), BackupSchedule.NextOccurrence(atFive.AddSeconds(5), FiveAm, Rome));
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public void NextOccurrence_Summer_UsesDaylightOffset()
    {
        // 05:00 a Roma d'estate (UTC+2) = 03:00 UTC.
        var now = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);

        Assert.Equal(new DateTimeOffset(2026, 7, 1, 3, 0, 0, TimeSpan.Zero), BackupSchedule.NextOccurrence(now, FiveAm, Rome));
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public void NextOccurrence_NonexistentLocalTime_FiresAtFirstValidMinute()
    {
        // 29/03/2026: alle 02:00 di Roma si passa alle 03:00, le 02:30 non esistono → 03:00 (UTC+2) = 01:00 UTC.
        var now = new DateTimeOffset(2026, 3, 28, 12, 0, 0, TimeSpan.Zero);

        var next = BackupSchedule.NextOccurrence(now.AddHours(12), new TimeOnly(2, 30), Rome);

        Assert.Equal(new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.Zero), next);
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public void NextOccurrence_AmbiguousLocalTime_FiresOnceAtFirstOccurrence()
    {
        // 25/10/2026: le 02:30 di Roma esistono due volte (00:30 UTC in ora legale, 01:30 UTC in ora solare).
        var at = new TimeOnly(2, 30);
        var first = BackupSchedule.NextOccurrence(new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.Zero), at, Rome);
        var second = BackupSchedule.NextOccurrence(first, at, Rome);

        Assert.Equal(new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), first);
        Assert.Equal(new DateTimeOffset(2026, 10, 26, 1, 30, 0, TimeSpan.Zero), second); // il giorno dopo, non alle 01:30 UTC del 25
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(25.0, true)]
    [InlineData(24.5, true)]
    [InlineData(23.9, false)]
    [InlineData(2.0, false)]
    [Trait("Req", "SV-03")]
    public void NeedsCatchUp_DependsOnAgeOfLastSuccess(double? hoursAgo, bool expected)
    {
        var now = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset? last = hoursAgo is { } h ? now - TimeSpan.FromHours(h) : null;

        Assert.Equal(expected, BackupSchedule.NeedsCatchUp(now, last, TimeSpan.FromHours(24)));
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public void ServerTimeZone_ToUtc_ResolvesLocalMidnight()
    {
        Assert.Equal(
            new DateTimeOffset(2026, 12, 9, 23, 0, 0, TimeSpan.Zero),
            ServerTimeZone.ToUtc(new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Unspecified), Rome));
    }
}
