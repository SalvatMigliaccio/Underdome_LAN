using Microsoft.Extensions.Configuration;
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
        var host = AgentTestHost.Build(settings, Environments.Production, logs, runtime: true, s => s.AddSingleton<IAclInspector>(new FakeAclInspector()).AddSingleton<IFileSystemSecurity>(new FakeFileSystemSecurity()));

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
        var host = AgentTestHost.Build(settings, Environments.Production, logs, runtime: true, s => s.AddSingleton<IAclInspector>(new FakeAclInspector()).AddSingleton<IFileSystemSecurity>(new FakeFileSystemSecurity()));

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
        // ACL reale (piano 036); proprietario e tipo delle cartelle dal finto (le cartelle temporanee sono dell'utente del test).
        var host = AgentTestHost.Build(AgentTestHost.BaseSettings(temp.Path, "Wts"), Environments.Production, logs, runtime: true,
            s => s.AddSingleton<IFileSystemSecurity>(new FakeFileSystemSecurity()));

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

    [Theory]
    [Trait("Req", "NF-09")]
    [Trait("Req", "SC-03")]
    [InlineData("Agent:Launch:DebounceSeconds", "0")]
    [InlineData("Agent:Launch:TimeoutSeconds", "0")]
    [InlineData("Agent:Processes:ScanIntervalSeconds", "0")]
    [InlineData("Agent:Launch:AllowedSchemes:4", "https")]
    [InlineData("Agent:Launch:ForbiddenHandlerExecutables:3", "cmd")]
    [InlineData("Agent:Launch:LauncherProcessNames:Origin:0", "origin.exe")]
    [InlineData("Agent:Launch:LauncherProcessNames:Steam:0", "steam")]
    public void Validator_LaunchSettingsInvalid_Fail(string key, string value)
    {
        // Piano 044, criterio 10: intervalli, schemi, launcher ed eseguibili vietati solo da configurazione, validati.
        using var temp = new TempDirectory("agent-options-launch");
        var settings = AgentTestHost.BaseSettings(temp.Path, "CurrentUser");
        settings[key] = value;
        using var host = AgentTestHost.Build(settings, Environments.Development, new FakeLogCollector(), runtime: false);

        Assert.False(AgentHostRunner.TryValidateOptions(host.Services, NullLoggerFor(host)));
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void AppSettings_LaunchAndProcesses_BoundFromVersionedFile()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false)
            .Build();
        var options = new Underdome.Agent.Configuration.AgentOptions();
        configuration.GetSection("Agent").Bind(options);

        Assert.Equal(10, options.Launch.DebounceSeconds);
        Assert.Equal(900, options.Launch.TimeoutSeconds);
        Assert.Equal(2, options.Processes.ScanIntervalSeconds);
        Assert.Equal(["steam", "com.epicgames.launcher", "battlenet", "riotclient"], options.Launch.AllowedSchemes);
        Assert.Contains("cmd.exe", options.Launch.ForbiddenHandlerExecutables);
        Assert.Contains("explorer.exe", options.Launch.ForbiddenHandlerExecutables);
        Assert.Equal(["RiotClientServices.exe", "Riot Client.exe"], options.Launch.LauncherProcessNames["Riot"]);
        Assert.Equal(["steam.exe"], options.Launch.LauncherProcessNames["steam"]);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    [Trait("Req", "AG-10")]
    [Trait("Req", "WL-05")]
    public void AppSettings_CloseAndShutdown_BoundFromVersionedFile()
    {
        // Piano 045, criterio 9: tempi della chiusura e dello spegnimento solo da configurazione.
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false)
            .Build();
        var options = new Underdome.Agent.Configuration.AgentOptions();
        configuration.GetSection("Agent").Bind(options);

        Assert.Equal(10, options.Close.GraceSeconds);
        Assert.Equal(2, options.Close.ShellAckTimeoutSeconds);
        Assert.Equal(500, options.Close.PollIntervalMilliseconds);
        Assert.Equal(5, options.Shutdown.DelaySeconds);
        // Piano 071, par. 5.3: il file versionato elenca i sei passi in ordine canonico.
        Assert.Equal(Underdome.Agent.Cleanup.CleanupStepNames.CanonicalOrder, options.Cleanup.Steps);
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [InlineData("Agent:Close:GraceSeconds", "0")]
    [InlineData("Agent:Close:ShellAckTimeoutSeconds", "0")]
    [InlineData("Agent:Close:PollIntervalMilliseconds", "50")]
    [InlineData("Agent:Shutdown:DelaySeconds", "0")]
    public void Validator_CloseAndShutdownSettingsInvalid_Fail(string key, string value)
    {
        using var temp = new TempDirectory("agent-options-close");
        var settings = AgentTestHost.BaseSettings(temp.Path, "CurrentUser");
        settings[key] = value;
        using var host = AgentTestHost.Build(settings, Environments.Development, new FakeLogCollector(), runtime: false);

        Assert.False(AgentHostRunner.TryValidateOptions(host.Services, NullLoggerFor(host)));
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [Trait("Req", "SC-10")]
    [InlineData("60", true)]
    [InlineData("12", false)]
    public void Validator_CloseClientApplicationsStep_NeedsStepTimeoutAboveCloseTime(string stepTimeout, bool valid)
    {
        using var temp = new TempDirectory("agent-options-close-step");
        var settings = AgentTestHost.BaseSettings(temp.Path, "CurrentUser");
        settings["Agent:Cleanup:Steps:0"] = "CloseClientApplications";
        settings["Agent:Cleanup:StepTimeoutSeconds"] = stepTimeout;
        using var host = AgentTestHost.Build(settings, Environments.Development, new FakeLogCollector(), runtime: false);

        Assert.Equal(valid, AgentHostRunner.TryValidateOptions(host.Services, NullLoggerFor(host)));
    }

    public static TheoryData<string, string[]> InvalidUserVariables => new()
    {
        { "vuoto", [] },
        { "nome vuoto", ["TEMP", ""] },
        { "con uguale", ["A=B"] },
        { "spazio iniziale", [" TEMP"] },
        { "prefisso vietato", ["DOTNET_X"] },
        { "nome vietato", ["NODE_OPTIONS"] },
        { "path minuscolo", ["path"] },
        { "troppo lungo", [new string('A', 256)] },
    };

    [Theory]
    [MemberData(nameof(InvalidUserVariables))]
    [Trait("Req", "NF-09")]
    [Trait("Req", "SC-01")]
    public void Validator_UserVariablesInvalid_FailsInWts_IgnoredInCurrentUser(string label, string[] names)
    {
        // Piano 054, criterio 3 (Q92): elenco ammesso validato solo in Wts.
        static Underdome.Agent.Configuration.AgentOptions Options(Underdome.Agent.Configuration.AgentSessionMode mode, string[] names)
        {
            var options = AgentUnit.Options(o => o.SessionMode = mode).Value;
            options.ChildEnvironment.UserVariables.Clear();
            foreach (var name in names)
            {
                options.ChildEnvironment.UserVariables.Add(name);
            }

            return options;
        }

        var wts = Underdome.Agent.Configuration.AgentOptionsValidator.Collect(Options(Underdome.Agent.Configuration.AgentSessionMode.Wts, names), Environments.Production);
        var currentUser = Underdome.Agent.Configuration.AgentOptionsValidator.Collect(Options(Underdome.Agent.Configuration.AgentSessionMode.CurrentUser, names), Environments.Development);

        Assert.True(wts.Any(f => f.Contains("Agent:ChildEnvironment:UserVariables", StringComparison.Ordinal)), label);
        Assert.DoesNotContain(currentUser, f => f.Contains("ChildEnvironment", StringComparison.Ordinal));
    }

    // Req: NF-09 - piano 070, par. 5.2, criterio 6: un nome ricavato dal profilo nell'elenco e' valido, si ignora con un
    // Information all'avvio (solo il numero, mai nomi).
    [Fact]
    [Trait("Req", "NF-09")]
    [Trait("Req", "Q70")]
    public void Validator_UserVariablesWithProfileDerivedName_ValidAndInformationLogged()
    {
        var options = AgentUnit.Options(o =>
        {
            o.SessionMode = Underdome.Agent.Configuration.AgentSessionMode.Wts;
            o.ChildEnvironment.UserVariables.Add("APPDATA");
            o.ChildEnvironment.UserVariables.Add("temp");
        });
        var failures = new List<string>();

        Underdome.Agent.Configuration.AgentOptionsValidator.CheckChildEnvironment(options.Value, failures);
        Assert.Empty(failures);

        var logger = new FakeLogger<Underdome.Agent.Launching.ChildEnvironmentPolicy>();
        _ = new Underdome.Agent.Launching.ChildEnvironmentPolicy(
            new Underdome.Agent.Launching.TrustedEnvironment(new Dictionary<string, string?>()), options, logger);

        var record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal("ProfileDerivedVariablesConfigured", record.Id.Name);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Information, record.Level);
        Assert.Contains("2", record.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("APPDATA", record.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void ChildEnvironmentPolicy_DefaultList_NoInformation()
    {
        var logger = new FakeLogger<Underdome.Agent.Launching.ChildEnvironmentPolicy>();
        _ = new Underdome.Agent.Launching.ChildEnvironmentPolicy(
            new Underdome.Agent.Launching.TrustedEnvironment(new Dictionary<string, string?>()), AgentUnit.Options(), logger);

        Assert.Empty(logger.Collector.GetSnapshot());
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void Validator_WtsDefaultSettings_Pass()
    {
        // Host Wts con le cartelle in %TEMP% (ProgramData finto, mai quello vero) e l'elenco ammesso valido.
        using var temp = new TempDirectory("agent-options-wts-ok");
        using var host = AgentTestHost.Build(AgentTestHost.BaseSettings(temp.Path, "Wts"), Environments.Production, new FakeLogCollector(), runtime: false);

        Assert.True(AgentHostRunner.TryValidateOptions(host.Services, NullLoggerFor(host)));
    }

    // Req: NF-09 - piano 077, par. 5.2: Agent:ClientGroups validato in Wts (codice 3), ignorato in CurrentUser.
    [Theory]
    [Trait("Req", "NF-09")]
    [InlineData("required-empty", "", "UnderdomeMaintainers")]
    [InlineData("required-in-forbidden", "UnderdomeClients", "underdomeclients")]
    [InlineData("backslash", @"PC\UnderdomeClients", "UnderdomeMaintainers")]
    [InlineData("forbidden-invalid", "UnderdomeClients", "Maint@iners")]
    public void Validator_ClientGroupsInvalid_FailsInWts_IgnoredInCurrentUser(string label, string required, string forbidden)
    {
        using var temp = new TempDirectory("agent-options-groups-" + label);
        var settings = AgentTestHost.BaseSettings(temp.Path, "Wts");
        settings["Agent:ClientGroups:Required"] = required;
        settings["Agent:ClientGroups:Forbidden:0"] = forbidden;
        using var host = AgentTestHost.Build(settings, Environments.Production, new FakeLogCollector(), runtime: false);

        Assert.False(AgentHostRunner.TryValidateOptions(host.Services, NullLoggerFor(host)));

        settings["Agent:SessionMode"] = "CurrentUser";
        using var devHost = AgentTestHost.Build(settings, Environments.Development, new FakeLogCollector(), runtime: false);
        Assert.True(AgentHostRunner.TryValidateOptions(devHost.Services, NullLoggerFor(devHost)));
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void AppSettings_ClientGroupsAndDefaultDacl_BoundFromVersionedFile()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false)
            .Build();
        var options = new Underdome.Agent.Configuration.AgentOptions();
        configuration.GetSection("Agent").Bind(options);

        Assert.Equal("UnderdomeClients", options.ClientGroups.Required);
        Assert.Equal(["UnderdomeMaintainers"], options.ClientGroups.Forbidden);
        Assert.True(options.Shell.RestrictProcessAccess);
        Assert.True(options.Shell.RestrictDefaultDacl);
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [Trait("Req", "AG-08")]
    [InlineData("Agent:Shell:ForeignShellExitTimeoutMilliseconds", "99")]
    [InlineData("Agent:Shell:ForeignShellExitTimeoutMilliseconds", "10001")]
    [InlineData("Agent:Pipe:SupervisedShellWaitMilliseconds", "-1")]
    [InlineData("Agent:Pipe:SupervisedShellWaitMilliseconds", "10001")]
    public void Validator_SupervisedShellTimesOutOfRange_Fail(string key, string value)
    {
        // Piano 054, par. 5.2: attese della shell estranea e del PID sorvegliato solo da configurazione, validate.
        using var temp = new TempDirectory("agent-options-supervised");
        var settings = AgentTestHost.BaseSettings(temp.Path, "CurrentUser");
        settings[key] = value;
        using var host = AgentTestHost.Build(settings, Environments.Development, new FakeLogCollector(), runtime: false);

        Assert.False(AgentHostRunner.TryValidateOptions(host.Services, NullLoggerFor(host)));
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void AppSettings_ChildEnvironmentAndSupervisedShell_BoundFromVersionedFile()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false)
            .Build();
        var options = new Underdome.Agent.Configuration.AgentOptions();
        configuration.GetSection("Agent").Bind(options);

        Assert.Equal(AgentTestHost.DefaultUserVariables, options.ChildEnvironment.UserVariables);
        Assert.Equal(2000, options.Shell.ForeignShellExitTimeoutMilliseconds);
        Assert.Equal(2000, options.Pipe.SupervisedShellWaitMilliseconds);
        var failures = new List<string>();
        Underdome.Agent.Configuration.AgentOptionsValidator.CheckChildEnvironment(options, failures);
        Assert.Empty(failures);
    }

    // Req: SC-09, NF-09 - piano 078, par. 5.4 (M-2): voci di partenza di Steam (file in piu') e Ubisoft Connect nel file versionato,
    // valide con le cartelle di sistema standard; nessuna voce per EA app (dati nel profilo, ProgramData vietata: Q131 = A).
    [Fact]
    [Trait("Req", "SC-09")]
    [Trait("Req", "NF-09")]
    public void AppSettings_LauncherData_SteamAndUbisoftValid()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false)
            .Build();
        var options = new Underdome.Agent.Configuration.AgentOptions();
        configuration.GetSection("Agent").Bind(options);

        // Nomi, radici e schemi esatti li verifica LauncherCleanupScenarioTests creando i file (dati in TestData, piano 078).
        Assert.Equal(2, options.Cleanup.LauncherData.Count);
        Assert.All(options.Cleanup.LauncherData, e => Assert.StartsWith(@"C:\Program Files (x86)\", e.Root, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(options.Cleanup.LauncherData.SelectMany(e => e.Patterns), p => p.Contains("savegames", StringComparison.OrdinalIgnoreCase));

        var failures = new List<string>();
        var folders = new Underdome.Agent.Configuration.SystemFolders(@"C:\ProgramData", @"C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)", @"C:\Users");
        Underdome.Agent.Configuration.AgentOptionsValidator.CheckLauncherData(options, folders, failures);
        Assert.Empty(failures);
    }

    // Req: SC-07, NF-09 - piano 078, par. 5.3, criterio 5 (M-1): Root dentro ProgramData o la cartella dei profili → codice 3;
    // dentro Program Files resta ammessa. Cartelle di sistema finte in %TEMP%.
    [Theory]
    [Trait("Req", "SC-07")]
    [Trait("Req", "NF-09")]
    [InlineData(@"ProgramData\EA Desktop", false)]
    [InlineData(@"ProgramData\Electronic Arts\EA Services", false)]
    [InlineData(@"Users\Public\x", false)]
    [InlineData(@"Users\Cliente\AppData\Local\Steam", false)]
    [InlineData(@"Program Files (x86)\Ubisoft\Ubisoft Game Launcher", true)]
    [InlineData(@"Program Files\Epic Games\x", true)]
    public void Validator_LauncherRootInsideProgramDataOrProfiles_Fails(string relative, bool valid)
    {
        using var kit = new CleanupStepKit();
        var options = AgentUnit.Options(o =>
        {
            o.SessionMode = Underdome.Agent.Configuration.AgentSessionMode.Wts;
            o.ClientUserName = "Cliente";
            o.DataDirectory = Path.Combine(kit.Folders.ProgramData, @"Underdome\Agent");
            o.CacheDirectory = Path.Combine(kit.Folders.ProgramData, @"Underdome\Cache");
            var entry = new Underdome.Agent.Configuration.AgentLauncherDataOptions { Launcher = "EA app", Root = kit.Temp.Combine(relative) };
            entry.Patterns.Add("logs");
            o.Cleanup.LauncherData.Add(entry);
        }).Value;

        var failures = new List<string>();
        Underdome.Agent.Configuration.AgentOptionsValidator.CheckLauncherData(options, kit.Folders, failures);

        Assert.Equal(valid, failures.Count == 0);
        if (!valid)
        {
            Assert.Contains(failures, f => f.StartsWith("Agent:Cleanup:LauncherData:0:Root", StringComparison.Ordinal));
        }
    }

    private static Microsoft.Extensions.Logging.ILogger NullLoggerFor(IHost host) =>
        host.Services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>().CreateLogger("test");
}
