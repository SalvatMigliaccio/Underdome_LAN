using System.Security.Principal;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Cleanup;

// Req: SC-07 - piano 071, par. 5.2 (guardie del SID) e criterio 3: solo account locali della macchina con RID >= 1000, non 500.
public sealed class ClientSidGuardTests
{
    [Theory]
    [Trait("Req", "SC-07")]
    [InlineData("S-1-5-18", false)]
    [InlineData("S-1-5-19", false)]
    [InlineData("S-1-5-20", false)]
    [InlineData("S-1-5-21-1-2-3-500", false)]
    [InlineData("S-1-5-21-1-2-3-999", false)]
    [InlineData("S-1-5-21-9-8-7-1001", false)]
    [InlineData("S-1-5-32-545", false)]
    [InlineData("S-1-5-21-1-2-3-1001", true)]
    public void Check_Sid_AllowedOnlyLocalUserAccount(string sid, bool allowed)
    {
        using var kit = new CleanupStepKit();

        var reason = kit.Guard.Check(new SecurityIdentifier(sid));

        Assert.Equal(allowed, reason is null);
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void ResolveAllowedClientSid_RejectedOrMissing_NullWithError()
    {
        using var kit = new CleanupStepKit();
        kit.UseAccounts(new SecurityIdentifier("S-1-5-21-1-2-3-500"));
        Assert.Null(kit.Guard.ResolveAllowedClientSid("DeleteClientProfile"));

        kit.UseAccounts(null);
        Assert.Null(kit.Guard.ResolveAllowedClientSid("DeleteClientProfile"));

        var errors = kit.GuardLogger.Collector.GetSnapshot().Where(r => r.Id.Id == 1612).ToList();
        Assert.Equal(2, errors.Count);
        Assert.All(errors, r => Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Error, r.Level));
    }
}
