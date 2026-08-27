using Hera.Modules.Accounting;

namespace Hera.Modules.Accounting.Tests;

/// <summary>
/// What each period state accepts. These three states existed as options long before they
/// behaved differently — SoftClosed and Closed were identical, so a soft close was really a
/// hard one and the distinction was decoration.
/// </summary>
public class PeriodPolicyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOpenPeriodAcceptsAnything(bool isAdjustment)
    {
        Assert.Empty(PeriodPolicy.Refusals(PeriodPolicy.Open, isAdjustment));
    }

    [Fact]
    public void ASoftClosedPeriodRefusesOrdinaryEntries()
    {
        var refusals = PeriodPolicy.Refusals(PeriodPolicy.SoftClosed, isAdjustment: false).ToList();

        var reason = Assert.Single(refusals);
        // The message has to say what to do about it, not just that it failed.
        Assert.Contains("adjustment", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ASoftClosedPeriodStillAcceptsAdjustments()
    {
        // The whole point of the state: corrections found while reviewing the month can still
        // land in it, so they are not misstated into the following month.
        Assert.Empty(PeriodPolicy.Refusals(PeriodPolicy.SoftClosed, isAdjustment: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AClosedPeriodRefusesEverythingIncludingAdjustments(bool isAdjustment)
    {
        Assert.Single(PeriodPolicy.Refusals(PeriodPolicy.Closed, isAdjustment));
    }

    [Fact]
    public void AnUnrecognisedStatusRefusesRatherThanPermits()
    {
        // A typo in a period's state should stop the books, not silently open them.
        Assert.Single(PeriodPolicy.Refusals("Fnord", isAdjustment: true));
    }

    [Theory]
    [InlineData("open")]
    [InlineData("OPEN")]
    [InlineData("softclosed")]
    public void StatusMatchingIsCaseInsensitive(string status)
    {
        // The status arrives from a JSONB field a user can edit, so casing is not guaranteed.
        Assert.Empty(PeriodPolicy.Refusals(status, isAdjustment: true));
    }
}
