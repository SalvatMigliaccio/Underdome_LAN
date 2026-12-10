namespace Underdome.Domain.Billing;

/// <summary>Intervallo semiaperto <c>[From, To)</c>.</summary>
internal readonly record struct TimeInterval(DateTimeOffset From, DateTimeOffset To)
{
    public bool IsEmpty => To <= From;
}

/// <summary>Unione e intersezione di intervalli di tempo, in tick interi (TR-02).</summary>
internal static class TimeIntervals
{
    /// <summary>Intersezione di ogni intervallo con <paramref name="window"/>, scartando quelli vuoti.</summary>
    public static List<TimeInterval> ClipTo(IEnumerable<TimeInterval> intervals, TimeInterval window)
    {
        var clipped = new List<TimeInterval>();
        foreach (var interval in intervals)
        {
            var from = interval.From > window.From ? interval.From : window.From;
            var to = interval.To < window.To ? interval.To : window.To;
            var part = new TimeInterval(from, to);
            if (!part.IsEmpty)
            {
                clipped.Add(part);
            }
        }

        return clipped;
    }

    /// <summary>Unione: intervalli ordinati e senza sovrapposizioni.</summary>
    public static List<TimeInterval> Union(IEnumerable<TimeInterval> intervals)
    {
        var merged = new List<TimeInterval>();
        foreach (var interval in intervals.Where(i => !i.IsEmpty).OrderBy(i => i.From).ThenBy(i => i.To))
        {
            if (merged.Count > 0 && interval.From <= merged[^1].To)
            {
                var last = merged[^1];
                merged[^1] = last with { To = interval.To > last.To ? interval.To : last.To };
            }
            else
            {
                merged.Add(interval);
            }
        }

        return merged;
    }

    /// <summary>Durata totale in tick; gli intervalli devono essere già disgiunti (vedi <see cref="Union"/>).</summary>
    public static long TotalTicks(IEnumerable<TimeInterval> disjointIntervals) =>
        disjointIntervals.Sum(i => (i.To - i.From).Ticks);
}
