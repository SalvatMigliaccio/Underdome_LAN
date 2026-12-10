using Underdome.Domain.Sessions;

namespace Underdome.Domain.Tests.Billing;

// Req: TR-04 - costruttore degli eventi di sessione per i test del calcolo (piano 005, 5.3).
internal sealed class SessionEventsBuilder
{
    /// <summary>Riferimento temporale dei casi di test del piano 005.</summary>
    public static readonly DateTimeOffset T0 = new(2026, 12, 12, 15, 0, 0, TimeSpan.Zero);

    private readonly List<SessionEvent> _events = [];

    /// <summary><c>Opened</c> e <c>FirstGameStarted</c> a <see cref="T0"/>: il caso base del piano.</summary>
    public static SessionEventsBuilder StartedAtT0() => new SessionEventsBuilder().Opened(T0).FirstGame(T0);

    public static DateTimeOffset At(int minutes, int seconds = 0) =>
        T0.AddMinutes(minutes).AddSeconds(seconds);

    public SessionEventsBuilder Opened(DateTimeOffset at, Guid? id = null) =>
        Add(new SessionEvent(id ?? NewId(), SessionEventType.Opened, at));

    public SessionEventsBuilder FirstGame(DateTimeOffset at, Guid? id = null) =>
        Add(new SessionEvent(id ?? NewId(), SessionEventType.FirstGameStarted, at, Data: new GameData(null, "game.exe")));

    public SessionEventsBuilder GameStarted(DateTimeOffset at, Guid? id = null) =>
        Add(new SessionEvent(id ?? NewId(), SessionEventType.GameStarted, at, Data: new GameData(null, "game.exe")));

    public SessionEventsBuilder GameStopped(DateTimeOffset at, Guid? id = null) =>
        Add(new SessionEvent(id ?? NewId(), SessionEventType.GameStopped, at, Data: new GameData(null, "game.exe")));

    public SessionEventsBuilder Pause(DateTimeOffset at, Guid? id = null) =>
        Add(new SessionEvent(id ?? NewId(), SessionEventType.Paused, at));

    public SessionEventsBuilder Resume(DateTimeOffset at, Guid? id = null) =>
        Add(new SessionEvent(id ?? NewId(), SessionEventType.Resumed, at));

    /// <summary>Buco tra <paramref name="from"/> e <paramref name="to"/>, rilevato a <paramref name="to"/>.</summary>
    public SessionEventsBuilder Gap(DateTimeOffset from, DateTimeOffset to, out Guid id)
    {
        id = NewId();
        return Add(new SessionEvent(id, SessionEventType.GapDetected, to, Data: new GapDetectedData(from, to)));
    }

    public SessionEventsBuilder ResolveGap(Guid gapEventId, bool billable, DateTimeOffset at) =>
        Add(new SessionEvent(NewId(), SessionEventType.GapResolved, at, Data: new GapResolvedData(gapEventId, billable)));

    public SessionEventsBuilder Adjust(
        DateTimeOffset at,
        DateTimeOffset? newStart = null,
        DateTimeOffset? newEnd = null,
        long? amountOverrideCents = null) =>
        Add(new SessionEvent(
            NewId(),
            SessionEventType.Adjusted,
            at,
            Data: new AdjustedData("correzione di prova", newStart, newEnd, amountOverrideCents)));

    public SessionEventsBuilder Closed(DateTimeOffset at, Guid? id = null) =>
        Add(new SessionEvent(id ?? NewId(), SessionEventType.Closed, at));

    public SessionEventsBuilder Add(SessionEvent sessionEvent)
    {
        _events.Add(sessionEvent);
        return this;
    }

    public IReadOnlyList<SessionEvent> Build() => _events.ToList();

    private static Guid NewId() => Guid.CreateVersion7();
}
