using Underdome.Shell.Configuration;
using Underdome.Shell.Tests.Support;

namespace Underdome.Shell.Tests;

// Req: NF-09, SC-01 - piano 051, par. 5.3, criterio 8: solo i segnaposti delle cartelle note, mai l'ambiente.
[Collection(ProcessEnvironmentGroup.Name)]
public sealed class ShellPathExpanderTests
{
    private sealed class FakeFolders : IKnownFolders
    {
        public string ProgramFiles => @"X:\PF";

        public string ProgramData => @"X:\PD";

        public string LocalApplicationData => @"X:\Users\cliente\Local";
    }

    private static readonly ShellPathExpander Expander = new(new FakeFolders());

    [Theory]
    [Trait("Req", "NF-09")]
    [InlineData(@"%ProgramFiles%\Underdome\ClientUi", @"X:\PF\Underdome\ClientUi")]
    [InlineData(@"%programdata%\x", @"X:\PD\x")]
    [InlineData(@"%LOCALAPPDATA%\y", @"X:\Users\cliente\Local\y")]
    [InlineData(@"C:\fisso", @"C:\fisso")]
    [InlineData(@"  C:\spazi  ", @"C:\spazi")]
    [InlineData("", "")]
    public void TryExpand_AllowedPlaceholders_FromKnownFolders(string value, string expected)
    {
        // Anche con ProgramFiles ridefinita nel processo: i valori vengono dalle cartelle note.
        using var variables = new ProcessVariables(("ProgramFiles", @"C:\Users\Cliente\pf"), ("LOCALAPPDATA", @"C:\evil"));

        Assert.True(Expander.TryExpand(value, out var expanded));
        Assert.Equal(expected, expanded);
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [Trait("Req", "SC-01")]
    [InlineData(@"%USERPROFILE%\z")]
    [InlineData("%TEMP%")]
    [InlineData(@"C:\a%b")]
    [InlineData(@"%ProgramFiles%\a%")]
    [InlineData("%%")]
    public void TryExpand_OtherPlaceholders_Invalid(string value)
    {
        Assert.False(Expander.TryExpand(value, out var expanded));
        Assert.Equal(string.Empty, expanded);
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [InlineData(@"%USERPROFILE%\z")]
    [InlineData("%TEMP%")]
    [InlineData(@"C:\a%b")]
    public void Validator_OtherPlaceholder_Fails(string value)
    {
        var options = ValidOptions();
        options.ClientUiDirectory = value;

        var failures = ShellOptionsValidator.Collect(options, isDevelopment: false, Expander);

        Assert.Contains(failures, f => f.StartsWith("Shell:ClientUiDirectory contiene un segnaposto non ammesso", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void Validator_AllowedPlaceholders_Valid()
    {
        Assert.Empty(ShellOptionsValidator.Collect(ValidOptions(), isDevelopment: false, Expander));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void SystemFolders_IgnoreProcessEnvironment()
    {
        using var variables = new ProcessVariables(("ProgramFiles", @"C:\Users\Cliente\pf"), ("ProgramData", @"C:\Users\Cliente\pd"));

        Assert.True(ShellPathExpander.System.TryExpand(@"%ProgramFiles%\U", out var programFiles));
        Assert.True(ShellPathExpander.System.TryExpand(@"%ProgramData%\U", out var programData));
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "U"), programFiles);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "U"), programData);
        Assert.DoesNotContain("Cliente", programFiles, StringComparison.Ordinal);
        Assert.DoesNotContain("Cliente", programData, StringComparison.Ordinal);
    }

    private static ShellOptions ValidOptions() => new()
    {
        Pipe = new ShellPipeOptions { Name = "Underdome.Shell", ReconnectMilliseconds = 500 },
        AgentExecutablePath = @"%ProgramFiles%\Underdome\Agent\Underdome.Agent.exe",
        ClientUiDirectory = @"%ProgramFiles%\Underdome\ClientUi",
        MediaDirectory = @"%ProgramData%\Underdome\Cache\media",
        AppHost = "app.underdome.example",
        MediaHost = "media.underdome.example",
        WebView2 = new ShellWebView2Options { UserDataFolder = @"%LOCALAPPDATA%\Underdome\WebView2" },
        Foreground = new ShellForegroundOptions { PollMilliseconds = 1000 },
    };
}
