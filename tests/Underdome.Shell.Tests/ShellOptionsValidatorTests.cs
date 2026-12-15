using Microsoft.Extensions.Configuration;
using Underdome.Shell.Configuration;

namespace Underdome.Shell.Tests;

// Req: NF-09 - piano 042, par. 5.1, criterio 9.
public sealed class ShellOptionsValidatorTests
{
    private static ShellOptions Valid() => new()
    {
        Pipe = new ShellPipeOptions { Name = "Underdome.Shell", ReconnectMilliseconds = 500 },
        AgentExecutablePath = @"C:\Program Files\Underdome\Agent\Underdome.Agent.exe",
        ClientUiDirectory = @"C:\Program Files\Underdome\ClientUi",
        MediaDirectory = @"C:\ProgramData\Underdome\Cache\media",
        AppHost = "app.underdome.example",
        MediaHost = "media.underdome.example",
        WebView2 = new ShellWebView2Options { UserDataFolder = @"C:\Users\cliente\AppData\Local\Underdome\WebView2" },
        Foreground = new ShellForegroundOptions { PollMilliseconds = 1000 },
    };

    [Fact]
    [Trait("Req", "NF-09")]
    public void Collect_Valid_NoFailures()
    {
        Assert.Empty(ShellOptionsValidator.Collect(Valid(), isDevelopment: false));
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void Collect_ShippedAppSettings_Valid()
    {
        // appsettings.json della shell con le variabili d'ambiente espanse.
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        Assert.True(File.Exists(path));
        var config = new ConfigurationBuilder().AddJsonFile(path).Build();
        var options = new ShellOptions();
        config.GetSection(ShellOptions.SectionName).Bind(options);
        Assert.Empty(ShellOptionsValidator.Collect(options, isDevelopment: false));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Collect_EmptyAgentPath_OnlyInDevelopment()
    {
        var options = Valid();
        options.AgentExecutablePath = string.Empty;
        Assert.Single(ShellOptionsValidator.Collect(options, isDevelopment: false));
        Assert.Empty(ShellOptionsValidator.Collect(options, isDevelopment: true));
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [InlineData("pipe")]
    [InlineData("reconnect")]
    [InlineData("relative")]
    [InlineData("host")]
    [InlineData("samehost")]
    [InlineData("poll")]
    public void Collect_InvalidValue_Fails(string what)
    {
        var options = Valid();
        switch (what)
        {
            case "pipe": options.Pipe.Name = @"\\.\pipe\x"; break;
            case "reconnect": options.Pipe.ReconnectMilliseconds = 0; break;
            case "relative": options.ClientUiDirectory = @"ClientUi"; break;
            case "host": options.AppHost = "localhost"; break;
            case "samehost": options.MediaHost = options.AppHost; break;
            case "poll": options.Foreground.PollMilliseconds = 10; break;
        }

        Assert.NotEmpty(ShellOptionsValidator.Collect(options, isDevelopment: false));
    }
}
