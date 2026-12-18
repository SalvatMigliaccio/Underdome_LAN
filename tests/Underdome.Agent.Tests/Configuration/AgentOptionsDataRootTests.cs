using Underdome.Agent.Configuration;

namespace Underdome.Agent.Tests.Configuration;

// Req: NF-09, SC-01 - piano 052, par. 5.1, criterio 6 e piano 054, par. 5.4, criterio 10 (Q94): radice dedicata direttamente
// in ProgramData, cache diversa e non annidata, nella stessa radice (solo Wts). Solo percorsi: nessuna cartella viene toccata.
public sealed class AgentOptionsDataRootTests
{
    private static readonly string ProgramData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    public static TheoryData<string, string, string> Invalid => new()
    {
        { "cache-other-root", Path.Combine(ProgramData, "Underdome", "Agent"), @"D:\Altro\Cache" },
        { "drive-root", @"C:\Agent", @"C:\Cache" },
        { "programdata", Path.Combine(ProgramData, "Agent"), Path.Combine(ProgramData, "Cache") },
        { "programfiles", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Agent"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Cache") },
        { "windows", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Agent"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Cache") },
        { "cache-equals-data", Path.Combine(ProgramData, "Underdome", "Agent"), Path.Combine(ProgramData, "Underdome", "Agent") + @"\" },
        { "cache-equals-data-case", Path.Combine(ProgramData, "Underdome", "Agent"), Path.Combine(ProgramData, "UNDERDOME", "agent") },
        { "cache-inside-data", Path.Combine(ProgramData, "Underdome", "Agent"), Path.Combine(ProgramData, "Underdome", "Agent", "Cache") },
        { "data-inside-cache", Path.Combine(ProgramData, "Underdome", "Cache", "Agent"), Path.Combine(ProgramData, "Underdome", "Cache") },
        { "root-outside-programdata", @"D:\Dati\U\Agent", @"D:\Dati\U\Cache" },
        { "root-on-other-drive", @"D:\Underdome\Agent\", @"D:\Underdome\Cache" },
        { "root-nested-in-programdata", Path.Combine(ProgramData, "Altro", "Underdome", "Agent"), Path.Combine(ProgramData, "Altro", "Underdome", "Cache") },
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
    [InlineData(@"%ProgramData%\Sala\Agent\", @"%ProgramData%\Sala\Cache")]
    public void Wts_DedicatedRootInProgramData_Passes(string data, string cache)
    {
        var failures = new List<string>();
        AgentOptionsValidator.CheckDataRoot(new AgentOptions { SessionMode = AgentSessionMode.Wts, DataDirectory = data, CacheDirectory = cache }, failures);

        Assert.Empty(failures);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void Wts_CacheEqualsData_DedicatedMessage()
    {
        var failures = new List<string>();
        AgentOptionsValidator.CheckDataRoot(
            new AgentOptions { SessionMode = AgentSessionMode.Wts, DataDirectory = @"%ProgramData%\Underdome\Agent", CacheDirectory = @"%ProgramData%\Underdome\Agent" },
            failures);

        Assert.Contains("Agent:CacheDirectory deve essere diversa da Agent:DataDirectory.", failures);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void Wts_RootOutsideProgramData_DedicatedMessage()
    {
        var failures = new List<string>();
        AgentOptionsValidator.CheckDataRoot(
            new AgentOptions { SessionMode = AgentSessionMode.Wts, DataDirectory = @"D:\Dati\U\Agent", CacheDirectory = @"D:\Dati\U\Cache" },
            failures);

        Assert.Contains("La radice dei dati (padre di Agent:DataDirectory) deve stare direttamente in ProgramData.", failures);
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
