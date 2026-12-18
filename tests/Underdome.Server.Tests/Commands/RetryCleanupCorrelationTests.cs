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
    private static readonly Guid Operator = Guid.Parse("0193a000-0000-7000-8000-0000000000aa");

    private static RetryCleanupCandidate Candidate(
        int id,
        DateTimeOffset issuedAt,
        CommandStatus status,
        Guid? issuedBy = null,
        bool noIssuer = false) =>
        new(Guid.Parse($"0193a000-0000-7000-8000-{id:D12}"), issuedAt, status, noIssuer ? null : issuedBy ?? Operator);

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_DeliveredAfterBlock_IsSelected()
    {
        var a = Candidate(1, BlockedSince.AddMinutes(1), CommandStatus.Delivered);

        var selected = RetryCleanupCorrelation.Select([a], BlockedSince, EventAt, Skew);

        Assert.Equal(a, selected);
    }

    [Theory]
    [InlineData(CommandStatus.Pending)]
    [InlineData(CommandStatus.Delivered)]
    [InlineData(CommandStatus.Expired)]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    [Trait("Req", "CV-02")]
    public void Select_AdmittedStatuses_AreSelected(CommandStatus status)
    {
        // Q86 = A: anche il comando gia' scaduto si collega.
        var c = Candidate(2, BlockedSince.AddMinutes(1), status);

        Assert.Equal(c, RetryCleanupCorrelation.Select([c], BlockedSince, EventAt, Skew));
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

        Assert.Null(RetryCleanupCorrelation.Select([c], BlockedSince, EventAt, Skew));
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_IssuedBeforeBlock_IsNotSelected()
    {
        var d = Candidate(4, BlockedSince.AddTicks(-1), CommandStatus.Delivered);

        Assert.Null(RetryCleanupCorrelation.Select([d], BlockedSince, EventAt, Skew));
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_IssuedExactlyAtBlock_IsSelected()
    {
        var c = Candidate(5, BlockedSince, CommandStatus.Delivered);

        Assert.Equal(c, RetryCleanupCorrelation.Select([c], BlockedSince, EventAt, Skew));
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_IssuedAfterEventPlusSkew_IsNotSelected()
    {
        var e = Candidate(6, EventAt + Skew + TimeSpan.FromTicks(1), CommandStatus.Delivered);

        Assert.Null(RetryCleanupCorrelation.Select([e], BlockedSince, EventAt, Skew));
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_IssuedWithinSkewAfterEvent_IsSelected()
    {
        // L'orologio dell'agente puo' essere indietro fino a MaxClockSkewSeconds.
        var c = Candidate(7, EventAt + Skew, CommandStatus.Delivered);

        Assert.Equal(c, RetryCleanupCorrelation.Select([c], BlockedSince, EventAt, Skew));
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_WithoutIssuer_IsNotSelected()
    {
        var f = Candidate(8, BlockedSince.AddMinutes(1), CommandStatus.Delivered, noIssuer: true);

        Assert.Null(RetryCleanupCorrelation.Select([f], BlockedSince, EventAt, Skew));
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_TwoValid_PicksMostRecent()
    {
        var older = Candidate(9, BlockedSince.AddMinutes(1), CommandStatus.Expired);
        var newer = Candidate(10, BlockedSince.AddMinutes(2), CommandStatus.Delivered);

        Assert.Equal(newer, RetryCleanupCorrelation.Select([newer, older], BlockedSince, EventAt, Skew));
        Assert.Equal(newer, RetryCleanupCorrelation.Select([older, newer], BlockedSince, EventAt, Skew));
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_SameIssuedAt_TieBreaksOnCommandId()
    {
        var at = BlockedSince.AddMinutes(1);
        var low = Candidate(11, at, CommandStatus.Delivered);
        var high = Candidate(12, at, CommandStatus.Delivered);

        Assert.Equal(high, RetryCleanupCorrelation.Select([high, low], BlockedSince, EventAt, Skew));
        Assert.Equal(high, RetryCleanupCorrelation.Select([low, high], BlockedSince, EventAt, Skew));
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public void Select_ValidMixedWithInvalid_IgnoresInvalidEvenIfMoreRecent()
    {
        var valid = Candidate(13, BlockedSince.AddMinutes(1), CommandStatus.Delivered);
        var rejectedNewer = Candidate(14, BlockedSince.AddMinutes(2), CommandStatus.Rejected);
        var noIssuerNewer = Candidate(15, BlockedSince.AddMinutes(3), CommandStatus.Pending, noIssuer: true);

        Assert.Equal(valid, RetryCleanupCorrelation.Select([rejectedNewer, valid, noIssuerNewer], BlockedSince, EventAt, Skew));
    }

    [Fact]
    [Trait("Req", "D-22")]
    public void Select_NoCandidates_ReturnsNull()
    {
        Assert.Null(RetryCleanupCorrelation.Select([], BlockedSince, EventAt, Skew));
    }
}
