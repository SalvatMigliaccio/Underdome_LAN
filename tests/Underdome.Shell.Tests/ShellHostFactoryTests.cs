using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Underdome.Shell.Configuration;
using Underdome.Shell.Hosting;
using Underdome.Shell.Tests.Support;

namespace Underdome.Shell.Tests;

// Req: NF-09, SC-01, Q70 - piano 051, par. 5.2, criteri 5 e 6: la shell Release legge solo appsettings.json.
[Collection(ProcessEnvironmentGroup.Name)]
public sealed class ShellHostFactoryTests : IDisposable
{
    private const string FromAppSettings = @"C:\Underdome\ClientUi";
    private const string FromDevelopmentFile = @"C:\dev-file\ClientUi";
    private const string FromEnvironment = @"C:\evil";
    private const string FromCommandLine = @"C:\evil2";

    private static readonly string[] EvilArgs = [$"--Shell:ClientUiDirectory={FromCommandLine}", "--environment=Development"];

    private readonly string _contentRoot = Path.Combine(Path.GetTempPath(), "underdome-051-" + Guid.NewGuid().ToString("N"));
    private readonly ProcessVariables _variables = new(
        ("DOTNET_ENVIRONMENT", "Development"),
        ("Shell__ClientUiDirectory", FromEnvironment));

    public ShellHostFactoryTests()
    {
        Directory.CreateDirectory(_contentRoot);
        File.WriteAllText(Path.Combine(_contentRoot, "appsettings.json"), Settings(FromAppSettings));
        File.WriteAllText(Path.Combine(_contentRoot, "appsettings.Development.json"), Settings(FromDevelopmentFile));
    }

    public void Dispose()
    {
        _variables.Dispose();
        Directory.Delete(_contentRoot, recursive: true);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    [Trait("Req", "SC-01")]
    public void Release_IgnoresEnvironmentCommandLineAndDevelopmentFile()
    {
        using var host = ShellHostFactory.Create(EvilArgs, developmentBuild: false, _contentRoot);

        var environment = host.Services.GetRequiredService<IHostEnvironment>();
        Assert.False(environment.IsDevelopment());
        Assert.Equal(Environments.Production, environment.EnvironmentName);
        Assert.Equal(FromAppSettings, ClientUiDirectory(host));
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void Release_MissingAppSettings_Fails()
    {
        File.Delete(Path.Combine(_contentRoot, "appsettings.json"));

        Assert.Throws<FileNotFoundException>(() => ShellHostFactory.Create([], developmentBuild: false, _contentRoot));
    }

    [Fact]
    [Trait("Req", "Q70")]
    public void Debug_ReadsEnvironmentAsToday()
    {
        using var host = ShellHostFactory.Create([], developmentBuild: true, _contentRoot);

        Assert.Equal(Environments.Development, host.Services.GetRequiredService<IHostEnvironment>().EnvironmentName);
        Assert.Equal(FromEnvironment, ClientUiDirectory(host));
    }

    [Fact]
    [Trait("Req", "Q70")]
    public void Debug_CommandLineAndDevelopmentFile_StillRead()
    {
        using var host = ShellHostFactory.Create([$"--Shell:ClientUiDirectory={FromCommandLine}"], developmentBuild: true, _contentRoot);
        Assert.Equal(FromCommandLine, ClientUiDirectory(host));

        using var noEnv = new ProcessVariables(("Shell__ClientUiDirectory", null));
        using var fileHost = ShellHostFactory.Create([], developmentBuild: true, _contentRoot);
        Assert.Equal(FromDevelopmentFile, ClientUiDirectory(fileHost));
    }

    private static string ClientUiDirectory(IHost host) =>
        host.Services.GetRequiredService<IOptions<ShellOptions>>().Value.ClientUiDirectory;

    private static string Settings(string clientUi) => $$"""
        {
          "Logging": { "LogLevel": { "Default": "None" }, "EventLog": { "LogLevel": { "Default": "None" } } },
          "Shell": {
            "Pipe": { "Name": "Underdome.Shell", "ReconnectMilliseconds": 500 },
            "AgentExecutablePath": "C:\\Underdome\\Agent\\Underdome.Agent.exe",
            "ClientUiDirectory": "{{clientUi.Replace("\\", "\\\\", StringComparison.Ordinal)}}",
            "MediaDirectory": "C:\\Underdome\\media",
            "AppHost": "app.underdome.example",
            "MediaHost": "media.underdome.example",
            "WebView2": { "UserDataFolder": "C:\\Underdome\\WebView2" },
            "Foreground": { "PollMilliseconds": 1000 }
          }
        }
        """;
}
