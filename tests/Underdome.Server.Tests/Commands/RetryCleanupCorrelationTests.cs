using Underdome.Server.Persistence.Entities;
using Underdome.Server.Commands;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Commands;

// Req: D-22, SC-10, CV-01, TR-04 - scelta pura del "Riprova pulizia" da collegare a CleanupStarted (piano 050, par. 5.3).
// Test scritti prima del codice (piano 050, par. 7).
public sealed class RetryCleanupCorrelationTests
{
    private static readonly DateTimeOffset BlockedSince = TestData.T0;
    private static readonly DateTimeOffset EventAt = TestData.T0.AddMinutes(5);
    private static readonly TimeSpan Skew = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(60);
    private static readonly Guid Operator = Guid.Parse("0193a000-0000-7000-8000-0000000000aa");

    // Piano 074: ora del server all'ingestione. Nei casi del 050 e del 056 e' prima di ogni ExpiresAt
    // (comportamento invariato, criterio 3 del 074).
    private static readonly DateTimeOffset Now050 = BlockedSince;

    private static RetryCleanupCandidate Candidate(
        int id,
        DateTimeOffset issuedAt,
        CommandStatus status,
        Guid? issuedBy = null,
        bool noIssuer = false,
        DateTimeOffset? deliveredAt = null) =>
        new(
            Guid.Parse($"0193a000-0000-7000-8000-{id:D12}"),
            issuedAt,
            issuedAt.AddSeconds(30),
            deliveredAt,
            status,
            noIssuer ? null : issuedBy ?? Operator);

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_DeliveredAfterBlock_IsSelected()
    {
        var a = Candidate(1, BlockedSince.AddMinutes(1), CommandStatus.Delivered);

        var selected = RetryCleanupCorrelation.Select([a], BlockedSince, EventAt, Now050, Skew, Grace);

        Assert.Equal(a, selected);
    }

    [Theory]
    [InlineData(CommandStatus.Pending)]
    [InlineData(CommandStatus.Delivered)]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    [Trait("Req", "CV-02")]
    public void Select_AdmittedStatuses_AreSelected(CommandStatus status)
    {
        // Piano 056: Pending e Delivered come nel 050; i comandi Expired hanno regole proprie (sotto).
        var c = Candidate(2, BlockedSince.AddMinutes(1), status);

        Assert.Equal(c, RetryCleanupCorrelation.Select([c], BlockedSince, EventAt, Now050, Skew, Grace));
    }

    [Theory]
    [InlineData(CommandStatus.Succeeded)]
    [InlineData(CommandStatus.Failed)]
    [InlineData(CommandStatus.Rejected)]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_ClosedStatuses_AreNeverSelected(CommandStatus status)
    {
        var c = Candidate(3, BlockedSince.AddMinutes(1), status);

        Assert.Null(RetryCleanupCorrelation.Select([c], BlockedSince, EventAt, Now050, Skew, Grace));
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_IssuedBeforeBlock_IsNotSelected()
    {
        var d = Candidate(4, BlockedSince.AddTicks(-1), CommandStatus.Delivered);

        Assert.Null(RetryCleanupCorrelation.Select([d], BlockedSince, EventAt, Now050, Skew, Grace));
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_IssuedExactlyAtBlock_IsSelected()
    {
        var c = Candidate(5, BlockedSince, CommandStatus.Delivered);

        Assert.Equal(c, RetryCleanupCorrelation.Select([c], BlockedSince, EventAt, Now050, Skew, Grace));
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_IssuedAfterEventPlusSkew_IsNotSelected()
    {
        var e = Candidate(6, EventAt + Skew + TimeSpan.FromTicks(1), CommandStatus.Delivered);

        Assert.Null(RetryCleanupCorrelation.Select([e], BlockedSince, EventAt, Now050, Skew, Grace));
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_IssuedWithinSkewAfterEvent_IsSelected()
    {
        // L'orologio dell'agente puo' essere indietro fino a MaxClockSkewSeconds.
        var c = Candidate(7, EventAt + Skew, CommandStatus.Delivered);

        Assert.Equal(c, RetryCleanupCorrelation.Select([c], BlockedSince, EventAt, Now050, Skew, Grace));
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_WithoutIssuer_IsNotSelected()
    {
        var f = Candidate(8, BlockedSince.AddMinutes(1), CommandStatus.Delivered, noIssuer: true);

        Assert.Null(RetryCleanupCorrelation.Select([f], BlockedSince, EventAt, Now050, Skew, Grace));
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_TwoValid_PicksMostRecent()
    {
        var older = Candidate(9, BlockedSince.AddMinutes(1), CommandStatus.Pending);
        var newer = Candidate(10, BlockedSince.AddMinutes(2), CommandStatus.Delivered);

        Assert.Equal(newer, RetryCleanupCorrelation.Select([newer, older], BlockedSince, EventAt, Now050, Skew, Grace));
        Assert.Equal(newer, RetryCleanupCorrelation.Select([older, newer], BlockedSince, EventAt, Now050, Skew, Grace));
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_SameIssuedAt_TieBreaksOnCommandId()
    {
        var at = BlockedSince.AddMinutes(1);
        var low = Candidate(11, at, CommandStatus.Delivered);
        var high = Candidate(12, at, CommandStatus.Delivered);

        Assert.Equal(high, RetryCleanupCorrelation.Select([high, low], BlockedSince, EventAt, Now050, Skew, Grace));
        Assert.Equal(high, RetryCleanupCorrelation.Select([low, high], BlockedSince, EventAt, Now050, Skew, Grace));
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_ValidMixedWithInvalid_IgnoresInvalidEvenIfMoreRecent()
    {
        var valid = Candidate(13, BlockedSince.AddMinutes(1), CommandStatus.Delivered);
        var rejectedNewer = Candidate(14, BlockedSince.AddMinutes(2), CommandStatus.Rejected);
        var noIssuerNewer = Candidate(15, BlockedSince.AddMinutes(3), CommandStatus.Pending, noIssuer: true);

        Assert.Equal(valid, RetryCleanupCorrelation.Select([rejectedNewer, valid, noIssuerNewer], BlockedSince, EventAt, Now050, Skew, Grace));
    }

    [Fact]
    [Trait("Req", "D-22")]
    public void Select_NoCandidates_ReturnsNull()
    {
        Assert.Null(RetryCleanupCorrelation.Select([], BlockedSince, EventAt, Now050, Skew, Grace));
    }

    // ------------------------------------------------------------------ Piano 056 (Q95 = A)
    // skew 120 s, grace 60 s, ExpiresAt = IssuedAt + 30 s (piano 056, par. 7).

    private static readonly TimeSpan Skew056 = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan Grace056 = TimeSpan.FromSeconds(60);
    private static readonly DateTimeOffset Issued056 = BlockedSince.AddMinutes(1);
    private static readonly DateTimeOffset Expires056 = Issued056.AddSeconds(30);
    private static readonly DateTimeOffset Now056 = Issued056;

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select056_a_ExpiredNeverDelivered_IsNotSelected_ExplainExpiredNotDelivered()
    {
        var a = Candidate(20, Issued056, CommandStatus.Expired);
        var eventAt = Expires056.AddSeconds(-5);

        Assert.Null(RetryCleanupCorrelation.Select([a], BlockedSince, eventAt, Now056, Skew056, Grace056));
        Assert.Equal(
            RetryCleanupCorrelation.ReasonExpiredNotDelivered,
            RetryCleanupCorrelation.Explain([a], BlockedSince, eventAt, Now056, Skew056, Grace056));
    }

    [Fact]
    [Trait("Req", "CV-02")]
    [Trait("Req", "SC-10")]
    public void Select056_b_ExpiredDeliveredBeforeExpiry_EventWithinSkewPlusGrace_IsSelected()
    {
        var b = Candidate(21, Issued056, CommandStatus.Expired, deliveredAt: Issued056.AddSeconds(1));
        var eventAt = Expires056.AddSeconds(179);

        Assert.Equal(b, RetryCleanupCorrelation.Select([b], BlockedSince, eventAt, Now056, Skew056, Grace056));
        Assert.Null(RetryCleanupCorrelation.Explain([b], BlockedSince, eventAt, Now056, Skew056, Grace056));
    }

    [Fact]
    [Trait("Req", "CV-02")]
    [Trait("Req", "SC-10")]
    public void Select056_ExpiredDelivered_EventExactlyAtLimit_IsSelected()
    {
        var b = Candidate(22, Issued056, CommandStatus.Expired, deliveredAt: Issued056.AddSeconds(1));

        Assert.Equal(b, RetryCleanupCorrelation.Select([b], BlockedSince, Expires056 + Skew056 + Grace056, Now056, Skew056, Grace056));
    }

    [Fact]
    [Trait("Req", "CV-02")]
    [Trait("Req", "SC-10")]
    public void Select056_c_ExpiredDelivered_EventTooLate_IsNotSelected_ExplainExpiredTooLate()
    {
        var c = Candidate(23, Issued056, CommandStatus.Expired, deliveredAt: Issued056.AddSeconds(1));
        var eventAt = Expires056.AddSeconds(181);

        Assert.Null(RetryCleanupCorrelation.Select([c], BlockedSince, eventAt, Now056, Skew056, Grace056));
        Assert.Equal(
            RetryCleanupCorrelation.ReasonExpiredTooLate,
            RetryCleanupCorrelation.Explain([c], BlockedSince, eventAt, Now056, Skew056, Grace056));
    }

    [Fact]
    [Trait("Req", "CV-02")]
    [Trait("Req", "SC-10")]
    public void Select056_d_ExpiredDeliveredAfterExpiry_IsNotSelected()
    {
        // Dato incoerente: consegnato dopo la scadenza, l'agente non lo avrebbe eseguito.
        var d = Candidate(24, Issued056, CommandStatus.Expired, deliveredAt: Expires056.AddTicks(1));
        var eventAt = Expires056.AddSeconds(10);

        Assert.Null(RetryCleanupCorrelation.Select([d], BlockedSince, eventAt, Now056, Skew056, Grace056));
        Assert.Equal(
            RetryCleanupCorrelation.ReasonExpiredNotDelivered,
            RetryCleanupCorrelation.Explain([d], BlockedSince, eventAt, Now056, Skew056, Grace056));
    }

    [Fact]
    [Trait("Req", "CV-02")]
    [Trait("Req", "SC-10")]
    public void Select056_ExpiredDeliveredExactlyAtExpiry_IsSelected()
    {
        var d = Candidate(25, Issued056, CommandStatus.Expired, deliveredAt: Expires056);

        Assert.Equal(d, RetryCleanupCorrelation.Select([d], BlockedSince, Expires056.AddSeconds(10), Now056, Skew056, Grace056));
    }

    [Theory]
    [InlineData(CommandStatus.Delivered)]
    [InlineData(CommandStatus.Pending)]
    [Trait("Req", "AG-03")]
    public void Select056_ef_NotExpired_WithoutDeliveredAt_FarAfterExpiresAt_SelectedAsBefore(CommandStatus status)
    {
        // IssuedAt nel limite; ExpiresAt non conta per Pending/Delivered (comportamento del 050).
        var c = Candidate(26, Issued056, status);
        var eventAt = Expires056.AddSeconds(500);

        Assert.Equal(c, RetryCleanupCorrelation.Select([c], BlockedSince, eventAt, Now056, Skew056, Grace056));
        Assert.Null(RetryCleanupCorrelation.Explain([c], BlockedSince, eventAt, Now056, Skew056, Grace056));
    }

    [Fact]
    [Trait("Req", "SC-10")]
    public void Select056_h_NewerExpiredNeverDelivered_AndOlderDelivered_PicksDelivered()
    {
        var olderDelivered = Candidate(27, Issued056, CommandStatus.Delivered);
        var newerExpired = Candidate(28, Issued056.AddSeconds(10), CommandStatus.Expired);
        var eventAt = Expires056.AddSeconds(15);

        Assert.Equal(olderDelivered, RetryCleanupCorrelation.Select([newerExpired, olderDelivered], BlockedSince, eventAt, Now056, Skew056, Grace056));
        Assert.Equal(olderDelivered, RetryCleanupCorrelation.Select([olderDelivered, newerExpired], BlockedSince, eventAt, Now056, Skew056, Grace056));
    }

    [Fact]
    [Trait("Req", "D-22")]
    public void Explain_NoCandidates_IsNoCandidate()
    {
        Assert.Equal(
            RetryCleanupCorrelation.ReasonNoCandidate,
            RetryCleanupCorrelation.Explain([], BlockedSince, EventAt, Now056, Skew056, Grace056));
    }

    [Theory]
    [InlineData(CommandStatus.Rejected)]
    [InlineData(CommandStatus.Failed)]
    [Trait("Req", "D-22")]
    public void Explain_OnlyClosedOrOutOfWindow_IsNoCandidate(CommandStatus status)
    {
        var closed = Candidate(29, Issued056, status);
        var expiredBeforeBlock = Candidate(30, BlockedSince.AddSeconds(-1), CommandStatus.Expired);

        Assert.Equal(
            RetryCleanupCorrelation.ReasonNoCandidate,
            RetryCleanupCorrelation.Explain([closed, expiredBeforeBlock], BlockedSince, Expires056, Now056, Skew056, Grace056));
    }

    [Fact]
    [Trait("Req", "D-22")]
    public void Explain_TwoExcludedExpired_UsesMostRecent()
    {
        var olderTooLate = Candidate(31, Issued056, CommandStatus.Expired, deliveredAt: Issued056.AddSeconds(1));
        var newerNotDelivered = Candidate(32, Issued056.AddSeconds(5), CommandStatus.Expired);
        var eventAt = Expires056.AddSeconds(400);

        Assert.Equal(
            RetryCleanupCorrelation.ReasonExpiredNotDelivered,
            RetryCleanupCorrelation.Explain([olderTooLate, newerNotDelivered], BlockedSince, eventAt, Now056, Skew056, Grace056));
        Assert.Equal(
            RetryCleanupCorrelation.ReasonExpiredNotDelivered,
            RetryCleanupCorrelation.Explain([newerNotDelivered, olderTooLate], BlockedSince, eventAt, Now056, Skew056, Grace056));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [Trait("Req", "CV-02")]
    [Trait("Req", "NF-09")]
    public void Qa056_GraceZero_LimitIsExpiresAtPlusSkewOnly(int secondsAfterLimit, bool selected)
    {
        // Verifica QA: con Agents:RetryCleanupExpiredGraceSeconds = 0 (minimo ammesso) il limite e' ExpiresAt + skew.
        var c = Candidate(33, Issued056, CommandStatus.Expired, deliveredAt: Issued056.AddSeconds(1));
        var eventAt = Expires056 + Skew056 + TimeSpan.FromSeconds(secondsAfterLimit);

        Assert.Equal(selected ? c : null, RetryCleanupCorrelation.Select([c], BlockedSince, eventAt, Now056, Skew056, TimeSpan.Zero));
        Assert.Equal(
            selected ? null : RetryCleanupCorrelation.ReasonExpiredTooLate,
            RetryCleanupCorrelation.Explain([c], BlockedSince, eventAt, Now056, Skew056, TimeSpan.Zero));
    }

    // ------------------------------------------------------------------ Piano 074 (N-8)
    // Pending o Delivered con l'ora del server oltre ExpiresAt si valutano con le regole Expired del 056.

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select074_PendingOverdue_NeverDelivered_IsNotSelected_ExplainExpiredNotDelivered()
    {
        var p = Candidate(40, Issued056, CommandStatus.Pending);
        var now = Expires056.AddSeconds(1);
        var eventAt = Expires056.AddSeconds(-5);

        Assert.Null(RetryCleanupCorrelation.Select([p], BlockedSince, eventAt, now, Skew056, Grace056));
        Assert.Equal(
            RetryCleanupCorrelation.ReasonExpiredNotDelivered,
            RetryCleanupCorrelation.Explain([p], BlockedSince, eventAt, now, Skew056, Grace056));
    }

    [Fact]
    [Trait("Req", "CV-02")]
    [Trait("Req", "SC-10")]
    public void Select074_DeliveredOverdue_DeliveredBeforeExpiry_EventWithinLimit_IsSelected()
    {
        var d = Candidate(41, Issued056, CommandStatus.Delivered, deliveredAt: Issued056.AddSeconds(1));
        var now = Expires056.AddSeconds(10);
        var eventAt = Expires056.AddSeconds(5);

        Assert.Equal(d, RetryCleanupCorrelation.Select([d], BlockedSince, eventAt, now, Skew056, Grace056));
        Assert.Null(RetryCleanupCorrelation.Explain([d], BlockedSince, eventAt, now, Skew056, Grace056));
    }

    [Fact]
    [Trait("Req", "CV-02")]
    [Trait("Req", "SC-10")]
    public void Select074_DeliveredOverdue_EventTooLate_IsNotSelected_ExplainExpiredTooLate()
    {
        var d = Candidate(42, Issued056, CommandStatus.Delivered, deliveredAt: Issued056.AddSeconds(1));
        var now = Expires056.AddSeconds(10);
        var eventAt = Expires056.AddSeconds(181);

        Assert.Null(RetryCleanupCorrelation.Select([d], BlockedSince, eventAt, now, Skew056, Grace056));
        Assert.Equal(
            RetryCleanupCorrelation.ReasonExpiredTooLate,
            RetryCleanupCorrelation.Explain([d], BlockedSince, eventAt, now, Skew056, Grace056));
    }

    [Fact]
    [Trait("Req", "CV-02")]
    [Trait("Req", "SC-10")]
    public void Select074_DeliveredOverdue_WithoutDeliveredAt_IsNotSelected_ExplainExpiredNotDelivered()
    {
        // Riga anteriore al 056: Delivered senza data di consegna.
        var d = Candidate(43, Issued056, CommandStatus.Delivered);
        var now = Expires056.AddSeconds(10);
        var eventAt = Expires056.AddSeconds(5);

        Assert.Null(RetryCleanupCorrelation.Select([d], BlockedSince, eventAt, now, Skew056, Grace056));
        Assert.Equal(
            RetryCleanupCorrelation.ReasonExpiredNotDelivered,
            RetryCleanupCorrelation.Explain([d], BlockedSince, eventAt, now, Skew056, Grace056));
    }

    [Theory]
    [InlineData(CommandStatus.Pending)]
    [InlineData(CommandStatus.Delivered)]
    [Trait("Req", "AG-03")]
    public void Select074_NotYetOverdue_OneSecondBeforeExpiry_SelectedAsIn056(CommandStatus status)
    {
        var c = Candidate(44, Issued056, status);
        var now = Expires056.AddSeconds(-1);
        var eventAt = Expires056.AddSeconds(-5);

        Assert.Equal(c, RetryCleanupCorrelation.Select([c], BlockedSince, eventAt, now, Skew056, Grace056));
        Assert.Null(RetryCleanupCorrelation.Explain([c], BlockedSince, eventAt, now, Skew056, Grace056));
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select074_ExactlyAtExpiry_IsOverdue()
    {
        // Piano 074, par. 11 (decisione della sessione principale): scaduto con ExpiresAt <= now, come ExpireDueAsync.
        var p = Candidate(45, Issued056, CommandStatus.Pending);
        var eventAt = Expires056.AddSeconds(-5);

        Assert.Null(RetryCleanupCorrelation.Select([p], BlockedSince, eventAt, Expires056, Skew056, Grace056));
        Assert.Equal(
            RetryCleanupCorrelation.ReasonExpiredNotDelivered,
            RetryCleanupCorrelation.Explain([p], BlockedSince, eventAt, Expires056, Skew056, Grace056));
    }

    [Fact]
    [Trait("Req", "SC-10")]
    public void Select074_NewerOverduePending_AndOlderValidDelivered_PicksDelivered()
    {
        var olderDelivered = Candidate(46, Issued056, CommandStatus.Delivered, deliveredAt: Issued056.AddSeconds(1));
        var newerPending = Candidate(47, Issued056.AddSeconds(5), CommandStatus.Pending);
        var now = Expires056.AddSeconds(10);
        var eventAt = Expires056.AddSeconds(5);

        Assert.Equal(olderDelivered, RetryCleanupCorrelation.Select([newerPending, olderDelivered], BlockedSince, eventAt, now, Skew056, Grace056));
    }

    [Theory]
    [InlineData(CommandStatus.Pending, 1, CommandStatus.Expired)]
    [InlineData(CommandStatus.Delivered, 1, CommandStatus.Expired)]
    [InlineData(CommandStatus.Pending, 0, CommandStatus.Expired)]
    [InlineData(CommandStatus.Delivered, 0, CommandStatus.Expired)]
    [InlineData(CommandStatus.Pending, -1, CommandStatus.Pending)]
    [InlineData(CommandStatus.Delivered, -1, CommandStatus.Delivered)]
    [InlineData(CommandStatus.Succeeded, 10, CommandStatus.Succeeded)]
    [InlineData(CommandStatus.Expired, -10, CommandStatus.Expired)]
    [Trait("Req", "D-22")]
    public void EffectiveStatus074_OverdueOpenCommands_AreExpired(CommandStatus stored, int secondsAfterExpiry, CommandStatus expected)
    {
        Assert.Equal(
            expected,
            RetryCleanupCorrelation.EffectiveStatus(stored, Expires056, Expires056.AddSeconds(secondsAfterExpiry)));
    }
}
