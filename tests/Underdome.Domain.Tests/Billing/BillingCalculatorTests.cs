using Underdome.Domain.Billing;
using Underdome.Domain.Sessions;
using static Underdome.Domain.Tests.Billing.SessionEventsBuilder;

namespace Underdome.Domain.Tests.Billing;

// Req: TR-01, TR-02, TR-03, TR-04, TR-05, TR-06, PN-09, D-06, D-23 - casi di test del piano 005 (par. 7).
public sealed class BillingCalculatorTests
{
    private static readonly BillingPolicy Standard = new(300, 30);
    private static readonly BillingPolicy Simulator = new(400, 30);

    /// <summary>Un <c>now</c> lontano: non deve contare quando la sessione è chiusa.</summary>
    private static readonly DateTimeOffset FarFuture = T0.AddDays(3);

    private static BillingResult Calc(IReadOnlyCollection<SessionEvent> events, BillingPolicy policy, DateTimeOffset? now = null) =>
        BillingCalculator.Calculate(events, policy, now ?? FarFuture);

    // ---- Casi 1-8: formula e minimo (TR-02, D-06) ----

    // Caso 1
    [Fact]
    [Trait("Req", "TR-02")]
    public void Calculate_UnderMinimum20Min_Bills30MinAt150Cents()
    {
        var result = Calc(StartedAtT0().Closed(At(20)).Build(), Standard);

        Assert.Equal(150, result.AmountCents);
        Assert.Equal(1200, result.EffectiveSeconds);
        Assert.Equal(1800, result.BilledSeconds);
        Assert.True(result.MinimumApplied);
    }

    // Caso 2
    [Fact]
    [Trait("Req", "TR-02")]
    public void Calculate_SimulatorUnderMinimum20Min_Returns200Cents()
    {
        var result = Calc(StartedAtT0().Closed(At(20)).Build(), Simulator);

        Assert.Equal(200, result.AmountCents);
        Assert.True(result.MinimumApplied);
    }

    // Caso 3
    [Fact]
    [Trait("Req", "TR-02")]
    public void Calculate_ExactlyMinimum30Min_Returns150CentsWithoutMinimumFlag()
    {
        var result = Calc(StartedAtT0().Closed(At(30)).Build(), Standard);

        Assert.Equal(150, result.AmountCents);
        Assert.Equal(1800, result.EffectiveSeconds);
        Assert.Equal(1800, result.BilledSeconds);
        Assert.False(result.MinimumApplied);
    }

    // Casi 4-8
    [Theory]
    [Trait("Req", "TR-02")]
    [InlineData(300, 100, 500)] // caso 4: 1 h 40 min
    [InlineData(400, 100, 667)] // caso 5: 666,67
    [InlineData(400, 50, 333)]  // caso 6: 333,33
    [InlineData(300, 72, 360)]  // caso 7: 1 h 12 min
    [InlineData(300, 125, 625)] // caso 8: 2 h 05 min
    public void Calculate_DurationAboveMinimum_ReturnsRoundedAmount(long rateCentsPerHour, int minutes, long expectedCents)
    {
        var result = Calc(StartedAtT0().Closed(At(minutes)).Build(), new BillingPolicy(rateCentsPerHour, 30));

        Assert.Equal(expectedCents, result.AmountCents);
        Assert.Equal(minutes * 60L, result.EffectiveSeconds);
        Assert.Equal(minutes * 60L, result.BilledSeconds);
        Assert.False(result.MinimumApplied);
        Assert.False(result.IsOverridden);
    }

    // ---- Caso 9: nessun gioco (TR-02, criterio 3) ----

    [Fact]
    [Trait("Req", "TR-02")]
    [Trait("Req", "TR-03")]
    public void Calculate_NoGameStarted_BillsExactlyMinimum()
    {
        var events = new SessionEventsBuilder().Opened(T0).Closed(At(45)).Build();

        var result = Calc(events, Standard);

        Assert.Equal(150, result.AmountCents);
        Assert.Equal(0, result.EffectiveSeconds);
        Assert.Equal(1800, result.BilledSeconds);
        Assert.True(result.MinimumApplied);
        Assert.Null(result.TimeStartedAt);
        Assert.Equal(At(45), result.EndedAt);
    }

    // ---- Caso 10: pausa (TR-05) ----

    [Fact]
    [Trait("Req", "TR-05")]
    public void Calculate_PauseOf15MinIn60_Bills45MinAt225Cents()
    {
        var events = StartedAtT0().Pause(At(20)).Resume(At(35)).Closed(At(60)).Build();

        var result = Calc(events, Standard);

        Assert.Equal(225, result.AmountCents);
        Assert.Equal(2700, result.EffectiveSeconds);
        Assert.Equal(900, result.PausedSeconds);
    }

    // ---- Caso 11: la tariffa viene solo dalla politica (TR-01, D-23, criterio 7) ----

    [Fact]
    [Trait("Req", "TR-01")]
    [Trait("Req", "D-23")]
    public void Calculate_SameEventsDifferentPolicy_OnlyPolicyRateCounts()
    {
        var events = StartedAtT0().Closed(At(60)).Build();

        Assert.Equal(300, Calc(events, new BillingPolicy(300, 30)).AmountCents);
        Assert.Equal(500, Calc(events, new BillingPolicy(500, 30)).AmountCents);
    }

    [Fact]
    [Trait("Req", "TR-01")]
    [Trait("Req", "D-23")]
    public void SessionEventTypes_CarryNoRate()
    {
        var eventTypes = typeof(SessionEvent).Assembly.GetTypes()
            .Where(t => t == typeof(SessionEvent) || typeof(SessionEventData).IsAssignableFrom(t));

        var rateProperties = eventTypes
            .SelectMany(t => t.GetProperties())
            .Where(p => p.Name.Contains("Rate", StringComparison.OrdinalIgnoreCase)
                || p.Name.Contains("Minimum", StringComparison.OrdinalIgnoreCase))
            .Select(p => $"{p.DeclaringType?.Name}.{p.Name}")
            .ToList();

        Assert.Empty(rateProperties);
    }

    // ---- Caso 12: duplicati (TR-04) ----

    [Fact]
    [Trait("Req", "TR-04")]
    public void Calculate_DuplicatedEventsAfterReconnect_AreIdempotent()
    {
        var firstGameId = Guid.CreateVersion7();
        var gameStartedId = Guid.CreateVersion7();
        var gameStoppedId = Guid.CreateVersion7();
        var closedId = Guid.CreateVersion7();
        var events = new SessionEventsBuilder()
            .Opened(T0)
            .FirstGame(T0, firstGameId)
            .FirstGame(T0, firstGameId)
            .FirstGame(T0, firstGameId)
            .GameStarted(At(10), gameStartedId)
            .GameStarted(At(10), gameStartedId)
            .GameStopped(At(20), gameStoppedId)
            .GameStopped(At(20), gameStoppedId)
            .GameStarted(At(25))
            .Closed(At(60), closedId)
            .Closed(At(60), closedId)
            .Build();

        var result = Calc(events, Standard);

        Assert.Equal(300, result.AmountCents);
        Assert.Equal(3600, result.EffectiveSeconds);
    }

    // ---- Caso 13: inizio al primo gioco (TR-03, criterio 4) ----

    [Fact]
    [Trait("Req", "TR-03")]
    public void Calculate_WaitBeforeFirstGame_IsNotBilled()
    {
        var events = new SessionEventsBuilder().Opened(T0).FirstGame(At(10)).Closed(At(50)).Build();

        var result = Calc(events, Standard);

        Assert.Equal(200, result.AmountCents);
        Assert.Equal(2400, result.EffectiveSeconds);
        Assert.Equal(At(10), result.TimeStartedAt);
        Assert.Equal(At(50), result.EndedAt);
    }

    // ---- Caso 14: pausa a cavallo dell'inizio (TR-05) ----

    [Fact]
    [Trait("Req", "TR-05")]
    [Trait("Req", "TR-03")]
    public void Calculate_PauseOverlappingStart_SubtractsOnlyPartAfterStart()
    {
        var result = Calc(Case14Events(), Standard);

        Assert.Equal(55 * 60, result.EffectiveSeconds);
        Assert.Equal(275, result.AmountCents);
        Assert.Equal(300, result.PausedSeconds);
    }

    // ---- Casi 15, 16, 20, 21: buchi (TR-06) ----

    [Fact]
    [Trait("Req", "TR-06")]
    public void Calculate_GapResolvedNotBillable_IsSubtracted()
    {
        var events = StartedAtT0()
            .Gap(At(20), At(40), out var gapId)
            .ResolveGap(gapId, billable: false, At(45))
            .Closed(At(60))
            .Build();

        var result = Calc(events, Standard);

        Assert.Equal(200, result.AmountCents);
        Assert.Equal(2400, result.EffectiveSeconds);
        Assert.Equal(0, result.UnresolvedGaps);
        Assert.Equal(0, result.PausedSeconds);
    }

    [Fact]
    [Trait("Req", "TR-06")]
    public void Calculate_GapUnresolved_IsBilledAndCounted()
    {
        var events = StartedAtT0().Gap(At(20), At(40), out _).Closed(At(60)).Build();

        var result = Calc(events, Standard);

        Assert.Equal(300, result.AmountCents);
        Assert.Equal(1, result.UnresolvedGaps);
    }

    [Fact]
    [Trait("Req", "TR-06")]
    public void Calculate_GapResolvedBillable_IsBilled()
    {
        var events = StartedAtT0()
            .Gap(At(20), At(40), out var gapId)
            .ResolveGap(gapId, billable: true, At(45))
            .Closed(At(60))
            .Build();

        var result = Calc(events, Standard);

        Assert.Equal(300, result.AmountCents);
        Assert.Equal(0, result.UnresolvedGaps);
    }

    [Fact]
    [Trait("Req", "TR-06")]
    public void Calculate_GapResolvedTwice_LastResolutionWins()
    {
        var events = StartedAtT0()
            .Gap(At(20), At(40), out var gapId)
            .ResolveGap(gapId, billable: false, At(45))
            .ResolveGap(gapId, billable: true, At(50))
            .Closed(At(60))
            .Build();

        var result = Calc(events, Standard);

        Assert.Equal(300, result.AmountCents);
        Assert.Equal(0, result.UnresolvedGaps);
    }

    [Fact]
    [Trait("Req", "TR-06")]
    public void Calculate_GapResolvedAfterClose_StillApplies()
    {
        var events = StartedAtT0()
            .Gap(At(20), At(40), out var gapId)
            .Closed(At(60))
            .ResolveGap(gapId, billable: false, At(70))
            .Build();

        var result = Calc(events, Standard);

        Assert.Equal(200, result.AmountCents);
    }

    // ---- Casi 17, 25, 26, 27: correzioni (PN-09, Q05) ----

    [Fact]
    [Trait("Req", "PN-09")]
    public void Calculate_AdjustedWithAmount_OverridesAmountOnly()
    {
        var events = StartedAtT0().Closed(At(60)).Adjust(At(65), amountOverrideCents: 1000).Build();

        var result = Calc(events, Standard);

        Assert.Equal(1000, result.AmountCents);
        Assert.True(result.IsOverridden);
        Assert.Equal(3600, result.EffectiveSeconds);
        Assert.Equal(3600, result.BilledSeconds);
    }

    [Fact]
    [Trait("Req", "PN-09")]
    public void Calculate_AdjustedNewEnd_ReplacesClosedTime()
    {
        var events = StartedAtT0().Closed(At(90)).Adjust(At(95), newEnd: At(60)).Build();

        var result = Calc(events, Standard);

        Assert.Equal(300, result.AmountCents);
        Assert.Equal(At(60), result.EndedAt);
        Assert.False(result.IsOverridden);
    }

    [Fact]
    [Trait("Req", "PN-09")]
    public void Calculate_TwoAdjustments_StartAndEndApplyPerField()
    {
        var events = StartedAtT0()
            .Closed(At(120))
            .Adjust(At(121), newStart: At(30))
            .Adjust(At(122), newEnd: At(90))
            .Build();

        var result = Calc(events, Standard);

        Assert.Equal(At(30), result.TimeStartedAt);
        Assert.Equal(At(90), result.EndedAt);
        Assert.Equal(3600, result.EffectiveSeconds);
        Assert.Equal(300, result.AmountCents);
    }

    [Fact]
    [Trait("Req", "PN-09")]
    public void Calculate_LastAdjustmentWithoutAmount_AmountIsRecalculated()
    {
        var events = StartedAtT0()
            .Closed(At(90))
            .Adjust(At(91), amountOverrideCents: 1000)
            .Adjust(At(92), newEnd: At(60))
            .Build();

        var result = Calc(events, Standard);

        Assert.Equal(300, result.AmountCents);
        Assert.False(result.IsOverridden);
        Assert.Equal(At(60), result.EndedAt);
    }

    [Fact]
    [Trait("Req", "PN-09")]
    [Trait("Req", "TR-03")]
    public void Calculate_AdjustedNewStartWithoutFirstGame_StartsTime()
    {
        var events = new SessionEventsBuilder()
            .Opened(T0)
            .Closed(At(60))
            .Adjust(At(61), newStart: At(0))
            .Build();

        var result = Calc(events, Standard);

        Assert.Equal(T0, result.TimeStartedAt);
        Assert.Equal(300, result.AmountCents);
    }

    // ---- Casi 18, 19, 30, 31: sessione aperta, secondi, limiti (TR-02) ----

    [Fact]
    [Trait("Req", "TR-02")]
    public void Calculate_OpenSession_UsesNow()
    {
        var now = At(45);

        var result = Calc(StartedAtT0().Build(), Standard, now);

        Assert.Equal(225, result.AmountCents);
        Assert.Equal(2700, result.EffectiveSeconds);
        Assert.Equal(now, result.EndedAt);
    }

    [Fact]
    [Trait("Req", "TR-02")]
    public void Calculate_MinutesWithSeconds_RoundsHalfAwayFromZero()
    {
        var result = Calc(StartedAtT0().Closed(At(40, 30)).Build(), Standard);

        Assert.Equal(2430, result.EffectiveSeconds);
        Assert.Equal(203, result.AmountCents);
    }

    [Fact]
    [Trait("Req", "TR-02")]
    public void Calculate_OpenSessionNowBeforeFirstGame_BillsMinimum()
    {
        var events = new SessionEventsBuilder().Opened(T0).FirstGame(At(10)).Build();

        var result = Calc(events, Standard, At(5));

        Assert.Equal(0, result.EffectiveSeconds);
        Assert.Equal(150, result.AmountCents);
        Assert.True(result.MinimumApplied);
    }

    [Fact]
    [Trait("Req", "TR-02")]
    public void Calculate_ZeroMinimumNoGame_ReturnsZero()
    {
        var events = new SessionEventsBuilder().Opened(T0).Closed(At(45)).Build();

        var result = Calc(events, new BillingPolicy(300, 0));

        Assert.Equal(0, result.AmountCents);
        Assert.Equal(0, result.BilledSeconds);
        Assert.False(result.MinimumApplied);
    }

    [Fact]
    [Trait("Req", "TR-02")]
    public void Calculate_EmptyEvents_BillsMinimum()
    {
        var result = Calc([], Standard);

        Assert.Equal(150, result.AmountCents);
        Assert.Null(result.TimeStartedAt);
    }

    // ---- Casi 22, 23, 24: pause incoerenti e sovrapposte (TR-05, TR-06, Q05) ----

    [Fact]
    [Trait("Req", "TR-05")]
    public void Calculate_PauseNeverResumed_LastsUntilEnd()
    {
        var events = StartedAtT0().Pause(At(50)).Closed(At(60)).Build();

        var result = Calc(events, Standard);

        Assert.Equal(250, result.AmountCents);
        Assert.Equal(600, result.PausedSeconds);
    }

    [Fact]
    [Trait("Req", "TR-05")]
    [Trait("Req", "TR-06")]
    public void Calculate_PauseOverlappingNonBillableGap_SubtractsUnionOnce()
    {
        var events = StartedAtT0()
            .Pause(At(10))
            .Resume(At(20))
            .Gap(At(15), At(25), out var gapId)
            .ResolveGap(gapId, billable: false, At(30))
            .Closed(At(60))
            .Build();

        var result = Calc(events, Standard);

        Assert.Equal(45 * 60, result.EffectiveSeconds);
        Assert.Equal(225, result.AmountCents);
        Assert.Equal(600, result.PausedSeconds);
    }

    [Fact]
    [Trait("Req", "TR-05")]
    public void Calculate_DoublePauseAndExtraResume_AreIgnored()
    {
        var events = StartedAtT0()
            .Pause(At(10))
            .Pause(At(15))
            .Resume(At(20))
            .Resume(At(30))
            .Closed(At(60))
            .Build();

        var result = Calc(events, Standard);

        Assert.Equal(600, result.PausedSeconds);
        Assert.Equal(250, result.AmountCents);
    }

    [Fact]
    [Trait("Req", "TR-05")]
    public void Calculate_EventsAfterEnd_DoNotCount()
    {
        var events = StartedAtT0().Closed(At(60)).Pause(At(65)).Resume(At(70)).Build();

        var result = Calc(events, Standard);

        Assert.Equal(0, result.PausedSeconds);
        Assert.Equal(300, result.AmountCents);
    }

    // ---- Casi 32, 33: ordine e duplicati (TR-04, criterio 5) ----

    [Fact]
    [Trait("Req", "TR-04")]
    public void Calculate_ShuffledInput_GivesIdenticalResult()
    {
        var ordered = Case14Events();
        var expected = Calc(ordered, Standard);
        var orders = new List<IReadOnlyCollection<SessionEvent>>
        {
            ordered.Reverse().ToList(),
            ordered.Skip(2).Concat(ordered.Take(2)).ToList(),
            ordered.Where((_, i) => i % 2 == 1).Concat(ordered.Where((_, i) => i % 2 == 0)).ToList(),
            Shuffled(ordered, seed: 42),
            Shuffled(ordered.Concat(ordered).ToList(), seed: 7),
        };

        foreach (var order in orders)
        {
            Assert.Equal(expected, Calc(order, Standard));
        }
    }

    [Fact]
    [Trait("Req", "TR-04")]
    [Trait("Req", "TR-03")]
    public void Calculate_TwoDistinctFirstGameEvents_FirstOneWins()
    {
        var events = new SessionEventsBuilder()
            .Opened(T0)
            .FirstGame(At(10))
            .FirstGame(At(5))
            .Closed(At(65))
            .Build();

        var result = Calc(events, Standard);

        Assert.Equal(At(5), result.TimeStartedAt);
        Assert.Equal(300, result.AmountCents);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public void Calculate_SameTimestamp_OrdersBySequence()
    {
        // Pausa e ripresa allo stesso secondo: la sequenza decide l'ordine, la pausa dura 0.
        var id1 = Guid.CreateVersion7();
        var id2 = Guid.CreateVersion7();
        var events = StartedAtT0()
            .Add(new SessionEvent(id2, SessionEventType.Resumed, At(20), Sequence: 2))
            .Add(new SessionEvent(id1, SessionEventType.Paused, At(20), Sequence: 1))
            .Closed(At(60))
            .Build();

        var result = Calc(events, Standard);

        Assert.Equal(0, result.PausedSeconds);
        Assert.Equal(300, result.AmountCents);
    }

    // ---- Casi 28, 29: input non valido (criterio 8) ----

    [Theory]
    [Trait("Req", "TR-02")]
    [InlineData(-1, 30)]
    [InlineData(300, -1)]
    public void BillingPolicy_NegativeValue_Throws(long rateCentsPerHour, int minimumMinutes)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BillingPolicy(rateCentsPerHour, minimumMinutes));
    }

    [Theory]
    [Trait("Req", "TR-04")]
    [InlineData(SessionEventType.GapDetected)]
    [InlineData(SessionEventType.GapResolved)]
    [InlineData(SessionEventType.Adjusted)]
    public void Calculate_EventWithoutRequiredData_ThrowsWithEventId(SessionEventType type)
    {
        var badId = Guid.CreateVersion7();
        var events = StartedAtT0()
            .Add(new SessionEvent(badId, type, At(30)))
            .Closed(At(60))
            .Build();

        var ex = Assert.Throws<ArgumentException>(() => Calc(events, Standard));

        Assert.Contains(badId.ToString(), ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public void Calculate_EventWithWrongDataType_ThrowsWithEventId()
    {
        var badId = Guid.CreateVersion7();
        var events = StartedAtT0()
            .Add(new SessionEvent(badId, SessionEventType.GapDetected, At(30), Data: new GameData(null, null)))
            .Build();

        var ex = Assert.Throws<ArgumentException>(() => Calc(events, Standard));

        Assert.Contains(badId.ToString(), ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    [Trait("Req", "TR-06")]
    public void Calculate_GapWithToBeforeFrom_ThrowsWithEventId()
    {
        var badId = Guid.CreateVersion7();
        var events = StartedAtT0()
            .Add(new SessionEvent(badId, SessionEventType.GapDetected, At(40), Data: new GapDetectedData(At(40), At(20))))
            .Build();

        var ex = Assert.Throws<ArgumentException>(() => Calc(events, Standard));

        Assert.Contains(badId.ToString(), ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public void Calculate_NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => BillingCalculator.Calculate(null!, Standard, T0));
        Assert.Throws<ArgumentNullException>(() => BillingCalculator.Calculate([], null!, T0));
    }

    private static IReadOnlyList<SessionEvent> Case14Events() =>
        new SessionEventsBuilder()
            .Opened(T0)
            .Pause(At(5))
            .FirstGame(At(10))
            .Resume(At(15))
            .Closed(At(70))
            .Build();

    private static List<SessionEvent> Shuffled(IReadOnlyList<SessionEvent> events, int seed)
    {
        var copy = events.ToArray();
#pragma warning disable CA5394 // Permutazione di test riproducibile, non usata per sicurezza.
        new Random(seed).Shuffle(copy);
#pragma warning restore CA5394
        return copy.ToList();
    }
}
