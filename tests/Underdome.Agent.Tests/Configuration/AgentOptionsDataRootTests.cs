using Underdome.Agent.Configuration;

namespace Underdome.Agent.Tests.Configuration;

// Req: NF-09, SC-01 - piano 052, par. 5.1, criterio 6: radice dedicata, cache nella stessa radice (solo Wts).
public sealed class AgentOptionsDataRootTests
{
    public static TheoryData<string, string, string> Invalid => new()
    {
        { "cache-other-root", @"C:\Dati\Underdome\Agent", @"D:\Altro\Cache" },
        { "drive-root", @"C:\Agent", @"C:\Cache" },
        { "programdata", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Agent"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Cache") },
        { "programfiles", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Agent"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Cache") },
        { "windows", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Agent"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Cache") },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    [Trait("Req", "NF-09")]
    public void Wts_InvalidRoot_Fails(string label, string data, string cache)
    {
        var failures = new List<string>();
        AgentOptionsValidator.CheckDataRoot(new AgentOptions { SessionMode = AgentSessionMode.Wts, DataDirectory = data, CacheDirectory = cache }, failures);

        Assert.True(failures.Count > 0, label);
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [InlineData(@"%ProgramData%\Underdome\Agent", @"%ProgramData%\Underdome\Cache")]
    [InlineData(@"D:\Underdome\Agent\", @"D:\Underdome\Cache")]
    public void Wts_DedicatedRoot_Passes(string data, string cache)
    {
        var failures = new List<string>();
        AgentOptionsValidator.CheckDataRoot(new AgentOptions { SessionMode = AgentSessionMode.Wts, DataDirectory = data, CacheDirectory = cache }, failures);

        Assert.Empty(failures);
    }

    [Fact]
    [Trait("Req", "Q70")]
    public void CurrentUser_RootNotChecked()
    {
        var failures = AgentOptionsValidator.Collect(
            new AgentOptions { SessionMode = AgentSessionMode.CurrentUser, DataDirectory = @"C:\Agent", CacheDirectory = @"D:\Altro\Cache" },
            "Development");

        Assert.DoesNotContain(failures, f => f.Contains("DataDirectory", StringComparison.Ordinal) || f.Contains("CacheDirectory", StringComparison.Ordinal));
    }
}
