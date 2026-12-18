using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Underdome.Shell.Configuration;
using Underdome.Shell.Hosting;
using Underdome.Shell.Tests.Support;

namespace Underdome.Shell.Tests;

// Req: NF-09, SC-01, SC-12 - piano 051, criteri 5 e 8 (verifica QA indipendente): il segnaposto non ammesso blocca ogni
// percorso della shell, in entrambe le build; la shell Release ignora anche le variabili DOTNET_ della configurazione
// e della radice del contenuto, e una configurazione non valida fa fallire la validazione delle opzioni (codice 3 in App).
[Collection(ProcessEnvironmentGroup.Name)]
public sealed class QaShellEnvironmentHardeningTests : IDisposable
{
    private readonly string _contentRoot = Path.Combine(Path.GetTempPath(), "underdome-qa051-" + Guid.NewGuid().ToString("N"));

    public QaShellEnvironmentHardeningTests()
    {
        Directory.CreateDirectory(_contentRoot);
    }

    public void Dispose() => Directory.Delete(_contentRoot, recursive: true);

    private sealed class FakeFolders : IKnownFolders
    {
        public string ProgramFiles => @"X:\PF";

        public string ProgramData => @"X:\PD";

        public string LocalApplicationData => @"X:\Users\cliente\Local";
    }

    private static readonly ShellPathExpander Expander = new(new FakeFolders());

    public static TheoryData<string, bool> EveryPathBothBuilds => new()
    {
        { "Shell:AgentExecutablePath", false },
        { "Shell:AgentExecutablePath", true },
        { "Shell:ClientUiDirectory", false },
        { "Shell:ClientUiDirectory", true },
        { "Shell:MediaDirectory", false },
        { "Shell:MediaDirectory", true },
        { "Shell:WebView2:UserDataFolder", false },
        { "Shell:WebView2:UserDataFolder", true },
    };

    [Theory]
    [MemberData(nameof(EveryPathBothBuilds))]
    [Trait("Req", "NF-09")]
    [Trait("Req", "SC-01")]
    public void Validator_ForbiddenPlaceholder_InEveryPath_Fails_InBothBuilds(string key, bool isDevelopment)
    {
        var options = ValidOptions();
        const string forbidden = @"%USERPROFILE%\x";
        switch (key)
        {
            case "Shell:AgentExecutablePath": options.AgentExecutablePath = forbidden + @"\Underdome.Agent.exe"; break;
            case "Shell:ClientUiDirectory": options.ClientUiDirectory = forbidden; break;
            case "Shell:MediaDirectory": options.MediaDirectory = forbidden; break;
            default: options.WebView2.UserDataFolder = forbidden; break;
        }

        var failures = ShellOptionsValidator.Collect(options, isDevelopment, Expander);

        Assert.Contains(failures, f => f.StartsWith(key + " contiene un segnaposto non ammesso", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "NF-09")]
    [Trait("Req", "SC-01")]
    public void Release_IgnoresDotnetPrefixedConfigurationAndContentRootVariables()
    {
        File.WriteAllText(Path.Combine(_contentRoot, "appsettings.json"), Settings(@"C:\\Underdome\\ClientUi"));
        using var variables = new ProcessVariables(
            ("DOTNET_Shell__ClientUiDirectory", @"C:\evil3"),
            ("DOTNET_CONTENTROOT", @"C:\evil4"),
            ("DOTNET_ENVIRONMENT", "Development"),
            ("ASPNETCORE_ENVIRONMENT", "Development"));

        using var host = ShellHostFactory.Create([], developmentBuild: false, _contentRoot);

        var environment = host.Services.GetRequiredService<IHostEnvironment>();
        Assert.Equal(Environments.Production, environment.EnvironmentName);
        Assert.Equal(_contentRoot, environment.ContentRootPath.TrimEnd(Path.DirectorySeparatorChar));
        Assert.Equal(@"C:\Underdome\ClientUi", host.Services.GetRequiredService<IOptions<ShellOptions>>().Value.ClientUiDirectory);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void Release_ForbiddenPlaceholderInAppSettings_OptionsValidationFails()
    {
        // In App.xaml.cs l'OptionsValidationException porta all'uscita con codice 3.
        File.WriteAllText(Path.Combine(_contentRoot, "appsettings.json"), Settings(@"%TEMP%\\ClientUi"));

        using var host = ShellHostFactory.Create([], developmentBuild: false, _contentRoot);

        var ex = Assert.Throws<OptionsValidationException>(() => host.Services.GetRequiredService<IOptions<ShellOptions>>().Value);
        Assert.Contains(ex.Failures, f => f.StartsWith("Shell:ClientUiDirectory contiene un segnaposto non ammesso", StringComparison.Ordinal));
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

    // clientUiJson: valore gia' con le barre rovesciate raddoppiate per il JSON.
    private static string Settings(string clientUiJson) => $$"""
        {
          "Logging": { "LogLevel": { "Default": "None" }, "EventLog": { "LogLevel": { "Default": "None" } } },
          "Shell": {
            "Pipe": { "Name": "Underdome.Shell", "ReconnectMilliseconds": 500 },
            "AgentExecutablePath": "C:\\Underdome\\Agent\\Underdome.Agent.exe",
            "ClientUiDirectory": "{{clientUiJson}}",
            "MediaDirectory": "C:\\Underdome\\media",
            "AppHost": "app.underdome.example",
            "MediaHost": "media.underdome.example",
            "WebView2": { "UserDataFolder": "C:\\Underdome\\WebView2" },
            "Foreground": { "PollMilliseconds": 1000 }
          }
        }
        """;
}
