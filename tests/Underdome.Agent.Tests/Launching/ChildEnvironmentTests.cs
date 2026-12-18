using Underdome.Agent.Launching;

namespace Underdome.Agent.Tests.Launching;

// Req: SC-01, SC-03, SC-12 - piano 051, par. 5.1, criteri 1 e 2: ambiente dei processi avviati come cliente.
public sealed class ChildEnvironmentTests
{
    private static readonly Dictionary<string, string?> Trusted = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SystemRoot"] = @"C:\Windows",
        ["windir"] = @"C:\Windows",
        ["SystemDrive"] = "C:",
        ["ProgramFiles"] = @"C:\Program Files",
        ["ProgramFiles(x86)"] = @"C:\Program Files (x86)",
        ["ProgramW6432"] = null,
        ["CommonProgramFiles"] = @"C:\Program Files\Common Files",
        ["ProgramData"] = @"C:\ProgramData",
        ["ALLUSERSPROFILE"] = @"C:\ProgramData",
        ["ComSpec"] = @"C:\Windows\system32\cmd.exe",
        ["Path"] = @"C:\Windows\system32;C:\Windows",
    };

    [Theory]
    [Trait("Req", "SC-01")]
    [Trait("Req", "SC-12")]
    [InlineData("DOTNET_STARTUP_HOOKS")]
    [InlineData("dotnet_root")]
    [InlineData("CORECLR_ENABLE_PROFILING")]
    [InlineData("CORECLR_PROFILER_PATH")]
    [InlineData("COR_PROFILER")]
    [InlineData("COR_ENABLE_PROFILING")]
    [InlineData("COMPlus_EnableDiagnostics")]
    [InlineData("complus_x")]
    [InlineData("COREHOST_TRACE")]
    [InlineData("ASPNETCORE_ENVIRONMENT")]
    [InlineData("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS")]
    [InlineData("WebView2_Browser_Executable_Folder")]
    [InlineData("DOTNET_ENVIRONMENT")]
    [InlineData("DOTNET_ADDITIONAL_DEPS")]
    public void Sanitize_ForbiddenPrefix_Removed(string name)
    {
        var result = ChildEnvironment.Sanitize([new(name, "x"), new("USERNAME", "Cliente")], Trusted);

        Assert.DoesNotContain(result, v => string.Equals(v.Key, name, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result, v => v.Key == "USERNAME" && v.Value == "Cliente");
    }

    [Theory]
    [Trait("Req", "SC-01")]
    [InlineData("CORE_LIMIT")]
    [InlineData("CORPORATE")]
    [InlineData("DOTNETX")]
    [InlineData("WEBVIEW2")]
    [InlineData("COMPLUS")]
    public void Sanitize_SimilarNameWithoutPrefix_Kept(string name)
    {
        var result = ChildEnvironment.Sanitize([new(name, "1")], Trusted);

        Assert.Contains(result, v => v.Key == name && v.Value == "1");
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Sanitize_SystemFolders_ReplacedWithTrusted_OthersKept_SortedWithoutDuplicates()
    {
        KeyValuePair<string, string>[] source =
        [
            new("=C:", @"C:\"),
            new("USERPROFILE", @"C:\Users\Cliente"),
            new("ProgramFiles", @"C:\Users\Cliente\pf"),
            new("Path", @"C:\Users\Cliente\bin"),
            new("ComSpec", @"C:\x\cmd.exe"),
            new("ProgramW6432", @"C:\Users\Cliente\pw"),
            new("TEMP", @"C:\Users\Cliente\AppData\Local\Temp"),
            new("temp", @"C:\Users\Cliente\Temp2"),
            new("windir", @"C:\Users\Cliente\win"),
        ];

        var result = ChildEnvironment.Sanitize(source, Trusted);
        var map = result.ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(@"C:\Program Files", map["ProgramFiles"]);
        Assert.Equal(@"C:\Windows\system32;C:\Windows", map["Path"]);
        Assert.Equal(@"C:\Windows\system32\cmd.exe", map["ComSpec"]);
        Assert.Equal(@"C:\Windows", map["windir"]);
        Assert.False(map.ContainsKey("ProgramW6432"));
        Assert.Equal(@"C:\Users\Cliente", map["USERPROFILE"]);
        Assert.Equal(@"C:\", map["=C:"]);
        // Duplicati senza distinzione di maiuscole: l'ultima vince.
        Assert.Equal(@"C:\Users\Cliente\Temp2", map["TEMP"]);
        Assert.Equal(result.Count, map.Count);
        Assert.Equal(result.Select(v => v.Key).Order(StringComparer.OrdinalIgnoreCase), result.Select(v => v.Key));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Sanitize_SystemFolderMissingInUserBlock_GetsMachineValue()
    {
        var result = ChildEnvironment.Sanitize([new("USERNAME", "Cliente")], Trusted);

        Assert.Contains(result, v => v.Key == "SystemRoot" && v.Value == @"C:\Windows");
        Assert.DoesNotContain(result, v => v.Key == "ProgramW6432");
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Sanitize_MachineVariableWithoutTrustedValue_Removed()
    {
        var result = ChildEnvironment.Sanitize([new("CommonProgramW6432", @"C:\Users\Cliente\c")], new Dictionary<string, string?>());

        Assert.Empty(result);
    }

    [Fact]
    [Trait("Req", "AG-12")]
    public void ToNativeBlock_DoubleNullTerminated()
    {
        var block = ChildEnvironment.ToNativeBlock([new("A", "1"), new("=C:", @"C:\")]);

        Assert.Equal("A=1\0=C:=C:\\\0\0", new string(block));
        Assert.Equal("\0\0", new string(ChildEnvironment.ToNativeBlock([])));
    }

    [Fact]
    [Trait("Req", "AG-12")]
    public void ToNativeBlock_NullCharacterInValue_Throws() =>
        Assert.Throws<ArgumentException>(() => ChildEnvironment.ToNativeBlock([new("A", "1\0B=2")]));
}
