using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Agent.Hosting;
using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Configuration;

// Req: NF-09, SC-01, SC-13 - piano 036, criteri 1 e 2.
public sealed class AgentOptionsTests
{
    [Fact]
    [Trait("Req", "NF-09")]
    public async Task Run_CurrentUserOutsideDevelopment_ExitsWithCode3AndDedicatedEventId()
    {
        using var temp = new TempDirectory("agent-options");
        var logs = new FakeLogCollector();
        var host = AgentTestHost.Build(AgentTestHost.BaseSettings(temp.Path, "CurrentUser"), Environments.Production, logs, runtime: true);

        var code = await AgentHostRunner.RunAsync(host, TestContext.Current.CancellationToken);

        Assert.Equal(AgentExitCodes.InvalidConfiguration, code);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1002);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1001);
        Assert.False(Directory.Exists(temp.Combine("data")), "Nessun avvio parziale: la cartella dei dati non si crea.");
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void Validator_CurrentUserInDevelopment_Passes()
    {
        using var temp = new TempDirectory("agent-options");
        var logs = new FakeLogCollector();
        using var host = AgentTestHost.Build(AgentTestHost.BaseSettings(temp.Path, "CurrentUser"), Environments.Development, logs, runtime: false);

        Assert.True(AgentHostRunner.TryValidateOptions(host.Services, NullLoggerFor(host)));
    }

    public static TheoryData<string, string?, string?> InvalidServerSettings => new()
    {
        // Url non HTTPS.
        { "http", "http://192.168.1.10:5443", null },

        // Url con percorso.
        { "path", "https://192.168.1.10:5443/hub", null },

        // Certificato di sviluppo fuori da Development.
        { "devcert", "https://localhost:5443", "true" },
    };

    [Theory]
    [MemberData(nameof(InvalidServerSettings))]
    [Trait("Req", "SC-13")]
    public async Task Run_InvalidServerSettings_ExitsWithCode3(string label, string? url, string? trustDev)
    {
        using var temp = new TempDirectory("agent-options-" + label);
        var settings = AgentTestHost.BaseSettings(temp.Path, "Wts");
        settings["Agent:Server:Url"] = url;
        settings["Agent:Tls:TrustDevelopmentCertificate"] = trustDev;
        var logs = new FakeLogCollector();
        var host = AgentTestHost.Build(settings, Environments.Production, logs, runtime: true, s => s.AddSingleton<IAclInspector>(new FakeAclInspector()));

        var code = await AgentHostRunner.RunAsync(host, TestContext.Current.CancellationToken);

        Assert.Equal(AgentExitCodes.InvalidConfiguration, code);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1001);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Run_CaFingerprintDifferentFromFile_ExitsWithCode3()
    {
        using var temp = new TempDirectory("agent-options-ca");
        using var ca = TestCertificates.CreateCa();
        var caFile = temp.Combine("root.cer");
        await File.WriteAllBytesAsync(caFile, ca.RawData, TestContext.Current.CancellationToken);

        var settings = AgentTestHost.BaseSettings(temp.Path, "Wts");
        settings["Agent:Server:Url"] = "https://192.168.1.10:5443";
        settings["Agent:Server:CaCertificateFile"] = caFile;
        settings["Agent:Server:CaSha256"] = new string('A', 64);
        var logs = new FakeLogCollector();
        var host = AgentTestHost.Build(settings, Environments.Production, logs, runtime: true, s => s.AddSingleton<IAclInspector>(new FakeAclInspector()));

        var code = await AgentHostRunner.RunAsync(host, TestContext.Current.CancellationToken);

        Assert.Equal(AgentExitCodes.InvalidConfiguration, code);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1004);
        Assert.False(File.Exists(temp.Combine(Path.Combine("data", DataDirectories.JournalFileName))), "Il journal non si apre dopo un controllo fallito.");
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task Run_WtsDataDirectoryReadableByUsers_ExitsWithCode3()
    {
        using var temp = new TempDirectory("agent-options-acl");
        var dataDirectory = temp.Combine("data");
        Directory.CreateDirectory(dataDirectory);
        AclHelpers.GrantUsersRead(dataDirectory);

        var logs = new FakeLogCollector();
        var host = AgentTestHost.Build(AgentTestHost.BaseSettings(temp.Path, "Wts"), Environments.Production, logs, runtime: true);

        var code = await AgentHostRunner.RunAsync(host, TestContext.Current.CancellationToken);

        Assert.Equal(AgentExitCodes.InvalidConfiguration, code);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1003);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void Validator_WtsWithoutClientUser_Fails()
    {
        using var temp = new TempDirectory("agent-options-client");
        var settings = AgentTestHost.BaseSettings(temp.Path, "Wts");
        settings["Agent:ClientUserName"] = string.Empty;
        using var host = AgentTestHost.Build(settings, Environments.Production, new FakeLogCollector(), runtime: false);

        Assert.False(AgentHostRunner.TryValidateOptions(host.Services, NullLoggerFor(host)));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void Validator_DevelopmentCertificateWithRemoteHost_Fails()
    {
        using var temp = new TempDirectory("agent-options-dev-remote");
        var settings = AgentTestHost.BaseSettings(temp.Path, "CurrentUser");
        settings["Agent:Server:Url"] = "https://192.168.1.10:5443";
        settings["Agent:Tls:TrustDevelopmentCertificate"] = "true";
        using var host = AgentTestHost.Build(settings, Environments.Development, new FakeLogCollector(), runtime: false);

        Assert.False(AgentHostRunner.TryValidateOptions(host.Services, NullLoggerFor(host)));
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void CommandLine_EnrollCodeNeverReachesHostConfiguration()
    {
        var parsed = AgentCommandLine.Parse(
            ["enroll", "--server", "https://h:1", "--code", "ABCD-EFGH", "--Agent:Tls:TrustDevelopmentCertificate=true"],
            out var error);

        Assert.Null(error);
        Assert.NotNull(parsed);
        Assert.Equal(AgentCommand.Enroll, parsed.Command);
        Assert.DoesNotContain(parsed.HostArgs, a => a.Contains("ABCD-EFGH", StringComparison.Ordinal));
        Assert.Contains("ABCD-EFGH", parsed.CommandArgs);
        Assert.Equal(["--Agent:Tls:TrustDevelopmentCertificate=true"], parsed.HostArgs);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    [Trait("Req", "SC-10")]
    public void Validator_UnknownCleanupStep_Fails()
    {
        // Piano 038, par. 5.4: nome di passo sconosciuto = configurazione non valida (codice 3).
        using var temp = new TempDirectory("agent-options-cleanup");
        var settings = AgentTestHost.BaseSettings(temp.Path, "CurrentUser");
        settings["Agent:Cleanup:Steps:0"] = "DeleteEverything";
        using var host = AgentTestHost.Build(settings, Environments.Development, new FakeLogCollector(), runtime: false);

        Assert.False(AgentHostRunner.TryValidateOptions(host.Services, NullLoggerFor(host)));
    }

    [Fact]
    [Trait("Req", "SC-10")]
    public void AppSettings_PartialCleanupNotAcknowledgedInVersionedFiles()
    {
        // Q69: il consenso alla pulizia incompleta non sta mai nei file versionati.
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "appsettings*.json"))
        {
            Assert.DoesNotContain("\"PartialCleanupAcknowledged\": true", File.ReadAllText(file), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [Trait("Req", "AG-08")]
    [InlineData("Agent:Shell:RestartDelayMilliseconds", "4000")]
    [InlineData("Agent:Shell:CrashLoopDelayMilliseconds", "3000")]
    [InlineData("Agent:Shell:ExecutablePath", "shell.exe")]
    [InlineData("Agent:Shell:ExecutablePath", @"C:\Underdome\shell.bat")]
    public void Validator_ShellSettingsBeyondLimits_Fail(string key, string value)
    {
        // Piano 040, criterio 8: oltre il limite di AG-08 (3 s) o percorso non valido = codice 3.
        using var temp = new TempDirectory("agent-options-shell");
        var settings = AgentTestHost.BaseSettings(temp.Path, "CurrentUser");
        settings[key] = value;
        using var host = AgentTestHost.Build(settings, Environments.Development, new FakeLogCollector(), runtime: false);

        Assert.False(AgentHostRunner.TryValidateOptions(host.Services, NullLoggerFor(host)));
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void Validator_ShellAbsoluteExe_Passes()
    {
        using var temp = new TempDirectory("agent-options-shell-ok");
        var settings = AgentTestHost.BaseSettings(temp.Path, "CurrentUser");
        settings["Agent:Shell:ExecutablePath"] = @"%ProgramFiles%\Underdome\Shell\Underdome.Shell.exe";
        using var host = AgentTestHost.Build(settings, Environments.Development, new FakeLogCollector(), runtime: false);

        Assert.True(AgentHostRunner.TryValidateOptions(host.Services, NullLoggerFor(host)));
    }

    private static Microsoft.Extensions.Logging.ILogger NullLoggerFor(IHost host) =>
        host.Services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>().CreateLogger("test");
}
