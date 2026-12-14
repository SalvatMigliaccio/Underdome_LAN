using Underdome.Domain.Billing;
using static Underdome.Domain.Tests.Billing.SessionEventsBuilder;

namespace Underdome.Domain.Tests.Billing;

// Req: TR-07, TR-02, TR-05 - stima del conto per il cliente su una sessione aperta (piano 034, par. 5.4).
public sealed class SessionEstimatorTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);

    [Theory]
    [Trait("Req", "TR-07")]
    [Trait("Req", "TR-02")]
    [InlineData(20 * 60, 300, 150, true)]
    [InlineData(20 * 60, 400, 200, true)]
    [InlineData(30 * 60, 300, 150, false)]
    [InlineData(100 * 60, 300, 500, false)]
    [InlineData(100 * 60, 400, 667, false)]
    [InlineData(50 * 60, 400, 333, false)]
    [InlineData(72 * 60, 300, 360, false)]
    [InlineData(125 * 60, 300, 625, false)]
    [InlineData((40 * 60) + 30, 300, 203, false)]
    public void Estimate_RunningOpenSession_MatchesMandatoryBillingCases(
        int seconds, long rate, long expectedCents, bool minimumApplied)
    {
        var estimate = SessionEstimator.Estimate(0, Start, running: true, rate, 30, Start.AddSeconds(seconds));

        Assert.Equal(seconds, estimate.EffectiveSeconds);
        Assert.Equal(Math.Max(seconds, 1800), estimate.BilledSeconds);
        Assert.Equal(expectedCents, estimate.AmountCents);
        Assert.Equal(minimumApplied, estimate.MinimumApplied);
    }

    [Theory]
    [Trait("Req", "TR-07")]
    [InlineData(20 * 60, 300)]
    [InlineData(100 * 60, 400)]
    [InlineData(50 * 60, 400)]
    [InlineData(125 * 60, 300)]
    [InlineData((40 * 60) + 30, 300)]
    [InlineData((61 * 60) + 7, 400)]
    public void Estimate_AgreesWithBillingCalculatorForSameOpenSession(int seconds, long rate)
    {
        var now = T0.AddSeconds(seconds);
        var expected = BillingCalculator.Calculate(StartedAtT0().Build(), new BillingPolicy(rate, 30), now);

        var estimate = SessionEstimator.Estimate(0, T0, running: true, rate, 30, now);

        Assert.Equal(expected.EffectiveSeconds, estimate.EffectiveSeconds);
        Assert.Equal(expected.BilledSeconds, estimate.BilledSeconds);
        Assert.Equal(expected.AmountCents, estimate.AmountCents);
        Assert.Equal(expected.MinimumApplied, estimate.MinimumApplied);
    }

    [Fact]
    [Trait("Req", "TR-02")]
    [Trait("Req", "TR-07")]
    public void Estimate_NoGameYet_ReturnsMinimum()
    {
        var estimate = SessionEstimator.Estimate(0, Start, running: false, 300, 30, Start.AddMinutes(25));

        Assert.Equal(0, estimate.EffectiveSeconds);
        Assert.Equal(1800, estimate.BilledSeconds);
        Assert.Equal(150, estimate.AmountCents);
        Assert.True(estimate.MinimumApplied);
    }

    [Fact]
    [Trait("Req", "TR-05")]
    [Trait("Req", "TR-07")]
    public void Estimate_Paused_DoesNotAddElapsedTime()
    {
        var estimate = SessionEstimator.Estimate(2700, Start, running: false, 300, 30, Start.AddMinutes(10));

        Assert.Equal(2700, estimate.EffectiveSeconds);
        Assert.Equal(225, estimate.AmountCents);
        Assert.False(estimate.MinimumApplied);
    }

    [Fact]
    [Trait("Req", "TR-07")]
    public void Estimate_RunningFromKnownSeconds_AddsWholeElapsedSeconds()
    {
        var estimate = SessionEstimator.Estimate(2700, Start, running: true, 300, 30, Start.AddMinutes(15).AddMilliseconds(999));

        Assert.Equal(3600, estimate.EffectiveSeconds);
        Assert.Equal(300, estimate.AmountCents);
    }

    [Fact]
    [Trait("Req", "TR-07")]
    public void Estimate_ClockBehindAsOf_NeverProducesNegativeSeconds()
    {
        var estimate = SessionEstimator.Estimate(600, Start, running: true, 300, 30, Start.AddMinutes(-5));

        Assert.Equal(600, estimate.EffectiveSeconds);
        Assert.Equal(1800, estimate.BilledSeconds);
        Assert.Equal(150, estimate.AmountCents);
    }

    [Fact]
    [Trait("Req", "TR-07")]
    public void Estimate_NegativeKnownSeconds_IsClampedToZero()
    {
        var estimate = SessionEstimator.Estimate(-10, Start, running: false, 300, 30, Start);

        Assert.Equal(0, estimate.EffectiveSeconds);
    }

    [Theory]
    [Trait("Req", "TR-07")]
    [InlineData(-1, 30)]
    [InlineData(300, -1)]
    public void Estimate_NegativeRateOrMinimum_Throws(long rate, int minimum)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SessionEstimator.Estimate(0, Start, false, rate, minimum, Start));
    }
}
