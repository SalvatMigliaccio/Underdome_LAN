using System.ComponentModel;
using System.Security.AccessControl;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Win32.SafeHandles;
using Underdome.Agent.Configuration;
using Underdome.Agent.Connection;
using Underdome.Agent.Identity;
using Underdome.Agent.Launching;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Session;
using Underdome.Agent.Shell;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Tests.Launching;

// Req: SC-01, SC-12, Q70 - piano 051, par. 5.1, criteri 1 e 4; piano 054, par. 5.1, criteri 1, 2 e 4: filtro dell'ambiente
// (elenco ammesso) solo in Wts, mai in CurrentUser; piano 070, par. 5.2, criteri 1, 5 e 6: variabili ricavate dal profilo,
// nessun avvio senza profilo valido.
[Collection(ProcessEnvironmentGroup.Name)]
public sealed class UserProcessLauncherTests
{
    private static readonly ClientSession Session = new(2, "S-1-5-21-1", "Cliente");

    private static ChildEnvironmentPolicy Policy(FakeLogger<ChildEnvironmentPolicy>? logger = null, Action<AgentOptions>? configure = null) => new(
        new TrustedEnvironment(new Dictionary<string, string?>
        {
            ["ProgramFiles"] = @"C:\Program Files",
            ["Path"] = @"C:\Windows\system32",
            ["USERPROFILE"] = @"C:\Windows\system32\config\systemprofile",
        }),
        AgentUnit.Options(configure),
        logger ?? new FakeLogger<ChildEnvironmentPolicy>(),
        "PC04");

    private static AlertQueue NewAlerts() => new(new AgentClock(TimeProvider.System), AgentUnit.Options(), NullLogger<AlertQueue>.Instance);

    private static WtsUserProcessLauncher Launcher(
        SessionProcessStarter start,
        ChildEnvironmentPolicy? policy = null,
        Action<AgentOptions>? configure = null,
        AlertQueue? alerts = null,
        FakeLogger<WtsUserProcessLauncher>? logger = null,
        FakeProfileLocator? profiles = null) => new(
        TimeProvider.System,
        policy ?? Policy(),
        profiles ?? new FakeProfileLocator(),
        AgentUnit.Options(configure),
        alerts ?? NewAlerts(),
        logger ?? new FakeLogger<WtsUserProcessLauncher>(),
        start);

    [Theory]
    [Trait("Req", "SC-01")]
    [Trait("Req", "SC-12")]
    [InlineData(@"C:\Program Files\Underdome\Shell\Underdome.Shell.exe", null)]
    [InlineData(@"C:\Giochi\gioco.exe", "-novid")]
    public async Task Wts_EveryStart_PassesMachineFilter(string path, string? arguments)
    {
        Func<IReadOnlyList<KeyValuePair<string, string>>, IReadOnlyList<KeyValuePair<string, string>>>? captured = null;
        var logger = new FakeLogger<ChildEnvironmentPolicy>(new FakeLogCollector());
        var launcher = Launcher(
            (sessionId, exe, line, directory, filter, _, _) =>
            {
                Assert.Equal(Session.SessionId, sessionId);
                Assert.Equal(path, exe);
                captured = filter;
                return new SessionProcessStart(1234, null);
            },
            Policy(logger));

        var launched = await launcher.StartAsync(Session, path, arguments, null, TestContext.Current.CancellationToken);

        Assert.Equal(1234, launched.ProcessId);
        Assert.NotNull(captured);
        var result = captured(
        [
            new("DOTNET_STARTUP_HOOKS", @"C:\Users\Cliente\x.dll"),
            new("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", "--remote-debugging-port=9222"),
            new("ProgramFiles", @"C:\Users\Cliente\pf"),
            new("NODE_OPTIONS", "--require C:\\Users\\Cliente\\x.js"),
            new("QT_PLUGIN_PATH", @"C:\Users\Cliente\qt"),
            new("APPDATA", @"\\srv\share"),
            new("SESSIONNAME", @"\\127.0.0.1\s"),
            new("=C:", @"C:\"),
        ]);
        Assert.Equal(
        [
            new("APPDATA", @"C:\Users\Cliente\AppData\Roaming"),
            new("HOMEDRIVE", "C:"),
            new("HOMEPATH", @"\Users\Cliente"),
            new("LOCALAPPDATA", @"C:\Users\Cliente\AppData\Local"),
            new("LOGONSERVER", @"\\PC04"),
            new("Path", @"C:\Windows\system32"),
            new("ProgramFiles", @"C:\Program Files"),
            new("PUBLIC", @"C:\Users\Public"),
            new("TEMP", @"C:\Users\Cliente\AppData\Local\Temp"),
            new("TMP", @"C:\Users\Cliente\AppData\Local\Temp"),
            new("USERDOMAIN", "PC04"),
            new("USERNAME", "Cliente"),
            new("USERPROFILE", @"C:\Users\Cliente"),
        ],
            result);

        // Nel log solo i numeri delle variabili scartate, mai nomi ne' valori (piano 054, criterio 4; piano 070, criterio 6).
        var record = Assert.Single(logger.Collector.GetSnapshot(), r => r.Id.Name == "ChildEnvironmentFiltered");
        Assert.Equal(LogLevel.Debug, record.Level);
        Assert.Equal("8", record.GetStructuredStateValue("DiscardedCount"));
        Assert.Equal("1", record.GetStructuredStateValue("UnsafeCount"));
        Assert.All(logger.Collector.GetSnapshot(), r =>
        {
            Assert.DoesNotContain("NODE_OPTIONS", r.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"Users\Cliente", r.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("QT_PLUGIN_PATH", r.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("APPDATA", r.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("srv", r.Message, StringComparison.OrdinalIgnoreCase);
        });
    }

    public static TheoryData<string, bool> UnavailableProfiles => new()
    {
        { "missing", false },
        { "missing", true },
        { "temporary", false },
        { "temporary", true },
    };

    // Req: SC-01, SC-07 - piano 070, criterio 5: senza profilo valido (o con un profilo temporaneo) shell e voci non partono.
    [Theory]
    [Trait("Req", "SC-01")]
    [Trait("Req", "SC-07")]
    [MemberData(nameof(UnavailableProfiles))]
    public async Task Wts_ProfileUnavailable_NothingStarted(string reason, bool shell)
    {
        var starts = 0;
        var profiles = new FakeProfileLocator
        {
            Profile = reason == "missing" ? null : new ClientProfile(@"C:\Users\TEMP", null, IsTemporary: true, DirectoryCreatedUtc: null),
        };
        var logger = new FakeLogger<WtsUserProcessLauncher>();
        var alerts = NewAlerts();
        var launcher = Launcher(
            (_, _, _, _, _, _, _) =>
            {
                starts++;
                return new SessionProcessStart(1, null);
            },
            configure: o => o.Shell.RestrictProcessAccess = false,
            alerts: alerts,
            logger: logger,
            profiles: profiles);

        var ex = shell
            ? await Assert.ThrowsAsync<ProfileUnavailableException>(() => launcher.StartShellAsync(Session, @"C:\Program Files\Underdome\Shell\Underdome.Shell.exe", TestContext.Current.CancellationToken))
            : await Assert.ThrowsAsync<ProfileUnavailableException>(() => launcher.StartAsync(Session, @"C:\Giochi\gioco.exe", null, null, TestContext.Current.CancellationToken));

        Assert.IsAssignableFrom<UserProcessStartException>(ex);
        Assert.Equal(0, starts);
        Assert.Equal(Session.UserSid, Assert.Single(profiles.Requests));

        // Nessun effetto prima del controllo del profilo (nemmeno l'avviso shell-unrestricted); nel log sessione e motivo.
        Assert.Null(alerts.Peek());
        var record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal("ClientProfileUnavailable", record.Id.Name);
        Assert.Equal(reason, record.GetStructuredStateValue("Reason"));
        Assert.DoesNotContain(@"C:\", record.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task Wts_InvalidSessionSid_ProfileUnavailable()
    {
        var launcher = Launcher((_, _, _, _, _, _, _) => new SessionProcessStart(1, null));

        await Assert.ThrowsAsync<ProfileUnavailableException>(
            () => launcher.StartAsync(Session with { UserSid = "non-un-sid" }, @"C:\Giochi\gioco.exe", null, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task Wts_UnreadableEnvironmentBlock_StartFails()
    {
        var launcher = Launcher((_, _, _, _, _, _, _) => throw new InvalidDataException("blocco"));

        var ex = await Assert.ThrowsAsync<UserProcessStartException>(
            () => launcher.StartAsync(Session, @"C:\Giochi\gioco.exe", null, null, TestContext.Current.CancellationToken));
        Assert.IsType<InvalidDataException>(ex.InnerException);
    }

    [Fact]
    [Trait("Req", "AG-12")]
    public async Task Wts_Win32Error_KeepsCode()
    {
        var launcher = Launcher((_, _, _, _, _, _, _) => throw new Win32Exception(5));

        var ex = await Assert.ThrowsAsync<UserProcessStartException>(
            () => launcher.StartAsync(Session, @"C:\Giochi\gioco.exe", null, null, TestContext.Current.CancellationToken));
        Assert.Equal(5, ex.Win32Error);
    }

    // Req: SC-01, AG-07 - piano 069, par. 5.2, criterio 2: descrittore ristretto e handle di creazione solo per la shell.
    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "AG-07")]
    public async Task Wts_Shell_RestrictedDescriptorAndHandle_CatalogEntryWithoutBoth()
    {
        var calls = new List<(ProcessSecurity? Security, bool KeepHandle)>();
        var alerts = NewAlerts();
        var logger = new FakeLogger<WtsUserProcessLauncher>();
        var launcher = Launcher(
            (_, _, _, _, _, security, keepHandle) =>
            {
                calls.Add((security, keepHandle));
                return new SessionProcessStart(77, keepHandle ? new SafeProcessHandle(new IntPtr(77), ownsHandle: false) : null);
            },
            alerts: alerts,
            logger: logger);

        var shell = await launcher.StartShellAsync(Session, @"C:\Program Files\Underdome\Shell\Underdome.Shell.exe", TestContext.Current.CancellationToken);
        var game = await launcher.StartAsync(Session, @"C:\Giochi\gioco.exe", "-novid", null, TestContext.Current.CancellationToken);

        Assert.NotNull(shell.Handle);
        Assert.Null(game.Handle);
        Assert.Equal(2, calls.Count);
        var shellSecurity = Assert.IsType<ProcessSecurity>(calls[0].Security);
        Assert.True(calls[0].KeepHandle);
        Assert.Null(calls[1].Security);
        Assert.False(calls[1].KeepHandle);

        // Il descrittore passato e' quello di ShellProcessSecurity per il SID della sessione.
        var expected = ShellProcessSecurity.Create(Session.UserSid, restrictDefaultDacl: true);
        Assert.Equal(expected.ProcessDescriptor, shellSecurity.ProcessDescriptor);
        Assert.Equal(expected.ThreadDescriptor, shellSecurity.ThreadDescriptor);
        Assert.NotNull(new RawSecurityDescriptor(shellSecurity.ProcessDescriptor, 0).DiscretionaryAcl);

        // Piano 077, criterio 1: con le opzioni predefinite anche la DACL predefinita del token, solo per la shell.
        Assert.NotNull(shellSecurity.DefaultDacl);
        Assert.Equal(expected.DefaultDacl, shellSecurity.DefaultDacl);

        Assert.Null(alerts.Peek());
        Assert.Empty(logger.Collector.GetSnapshot());
    }

    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "NF-09")]
    public async Task Wts_RestrictProcessAccessFalse_NoDescriptor_WarningAndOneAlertPerRun()
    {
        var calls = new List<ProcessSecurity?>();
        var alerts = NewAlerts();
        var logger = new FakeLogger<WtsUserProcessLauncher>();
        var launcher = Launcher(
            (_, _, _, _, _, security, _) =>
            {
                calls.Add(security);
                return new SessionProcessStart(78, new SafeProcessHandle(new IntPtr(78), ownsHandle: false));
            },
            configure: o => o.Shell.RestrictProcessAccess = false,
            alerts: alerts,
            logger: logger);

        await launcher.StartShellAsync(Session, @"C:\Program Files\Underdome\Shell\Underdome.Shell.exe", TestContext.Current.CancellationToken);
        await launcher.StartShellAsync(Session, @"C:\Program Files\Underdome\Shell\Underdome.Shell.exe", TestContext.Current.CancellationToken);

        Assert.Equal(2, calls.Count);
        Assert.All(calls, Assert.Null);
        var warning = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal("ShellProcessAccessUnrestricted", warning.Id.Name);
        Assert.Equal(LogLevel.Warning, warning.Level);
        var alert = alerts.Peek();
        Assert.NotNull(alert);
        Assert.Equal(AgentAlertType.AgentError, alert.Type);
        Assert.Equal("shell-unrestricted", alert.Code);
        alerts.Remove(alert);
        Assert.Null(alerts.Peek());
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void Options_RestrictProcessAccess_DefaultsToTrue()
    {
        Assert.True(new AgentShellOptions().RestrictProcessAccess);
    }

    // Req: Q114, NF-09, AG-04 - piano 077, par. 5.1, criterio 2: ripiego RestrictDefaultDacl = false, mai silenzioso.
    [Fact]
    [Trait("Req", "Q114")]
    [Trait("Req", "NF-09")]
    [Trait("Req", "AG-04")]
    public async Task Wts_RestrictDefaultDaclFalse_DescriptorsWithoutDefaultDacl_WarningAndOneAlertPerRun()
    {
        var calls = new List<ProcessSecurity?>();
        var alerts = NewAlerts();
        var logger = new FakeLogger<WtsUserProcessLauncher>();
        var launcher = Launcher(
            (_, _, _, _, _, security, _) =>
            {
                calls.Add(security);
                return new SessionProcessStart(79, new SafeProcessHandle(new IntPtr(79), ownsHandle: false));
            },
            configure: o => o.Shell.RestrictDefaultDacl = false,
            alerts: alerts,
            logger: logger);

        await launcher.StartShellAsync(Session, @"C:\Program Files\Underdome\Shell\Underdome.Shell.exe", TestContext.Current.CancellationToken);
        await launcher.StartShellAsync(Session, @"C:\Program Files\Underdome\Shell\Underdome.Shell.exe", TestContext.Current.CancellationToken);

        Assert.Equal(2, calls.Count);
        var expected = ShellProcessSecurity.Create(Session.UserSid, restrictDefaultDacl: false);
        Assert.All(calls, security =>
        {
            Assert.NotNull(security);
            Assert.Equal(expected.ProcessDescriptor, security.ProcessDescriptor);
            Assert.Equal(expected.ThreadDescriptor, security.ThreadDescriptor);
            Assert.Null(security.DefaultDacl);
        });
        var warning = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal("ShellDefaultDaclUnrestricted", warning.Id.Name);
        Assert.Equal(1764, warning.Id.Id);
        Assert.Equal(LogLevel.Warning, warning.Level);
        var alert = alerts.Peek();
        Assert.NotNull(alert);
        Assert.Equal(AgentAlertType.AgentError, alert.Type);
        Assert.Equal("shell-default-dacl-unrestricted", alert.Code);
        alerts.Remove(alert);
        Assert.Null(alerts.Peek());
    }

    // Req: Q114 - piano 077, criterio 2: con RestrictProcessAccess = false comportamento del 069 invariato (nessuna DACL, solo shell-unrestricted).
    [Fact]
    [Trait("Req", "Q114")]
    public async Task Wts_RestrictProcessAccessFalse_IgnoresRestrictDefaultDacl_OnlyShellUnrestricted()
    {
        var calls = new List<ProcessSecurity?>();
        var alerts = NewAlerts();
        var logger = new FakeLogger<WtsUserProcessLauncher>();
        var launcher = Launcher(
            (_, _, _, _, _, security, _) =>
            {
                calls.Add(security);
                return new SessionProcessStart(80, new SafeProcessHandle(new IntPtr(80), ownsHandle: false));
            },
            configure: o =>
            {
                o.Shell.RestrictProcessAccess = false;
                o.Shell.RestrictDefaultDacl = false;
            },
            alerts: alerts,
            logger: logger);

        await launcher.StartShellAsync(Session, @"C:\Program Files\Underdome\Shell\Underdome.Shell.exe", TestContext.Current.CancellationToken);
        await launcher.StartShellAsync(Session, @"C:\Program Files\Underdome\Shell\Underdome.Shell.exe", TestContext.Current.CancellationToken);

        Assert.All(calls, Assert.Null);
        Assert.Equal("ShellProcessAccessUnrestricted", Assert.Single(logger.Collector.GetSnapshot()).Id.Name);
        var alert = alerts.Peek();
        Assert.NotNull(alert);
        Assert.Equal("shell-unrestricted", alert.Code);
        alerts.Remove(alert);
        Assert.Null(alerts.Peek());
    }

    // Req: SC-01 - piano 077, criterio 3: errore di SetTokenInformation (simulato dall'avvio nativo finto) = shell non avviata.
    [Fact]
    [Trait("Req", "SC-01")]
    public async Task Wts_DefaultDaclNotApplied_ShellStartFails_NoProcess()
    {
        var started = 0;
        var launcher = Launcher((_, _, _, _, _, security, _) =>
        {
            if (security?.DefaultDacl is not null)
            {
                // Come NativeSessions.StartProcessAsSessionUser: SetTokenInformation fallito prima di CreateProcessAsUserW.
                throw new Win32Exception(87);
            }

            started++;
            return new SessionProcessStart(81, null);
        });

        var ex = await Assert.ThrowsAsync<UserProcessStartException>(() =>
            launcher.StartShellAsync(Session, @"C:\Program Files\Underdome\Shell\Underdome.Shell.exe", TestContext.Current.CancellationToken));

        Assert.Equal(87, ex.Win32Error);
        Assert.Equal(0, started);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void Options_RestrictDefaultDacl_DefaultsToTrue()
    {
        Assert.True(new AgentShellOptions().RestrictDefaultDacl);
    }

    [Fact]
    [Trait("Req", "Q70")]
    public void CurrentUser_StartInfo_KeepsProcessEnvironmentUnfiltered()
    {
        // dev.ps1 -Only Station passa DOTNET_ENVIRONMENT e Shell__ClientUiDirectory alla shell tramite l'agente in CurrentUser.
        const string dotnetVariable = "DOTNET_UNDERDOME_TEST_051";
        const string shellVariable = "Shell__ClientUiDirectory";
        var previousShell = Environment.GetEnvironmentVariable(shellVariable);
        Environment.SetEnvironmentVariable(dotnetVariable, "Development");
        Environment.SetEnvironmentVariable(shellVariable, @"C:\dev\client-ui\dist");
        try
        {
            var info = CurrentUserProcessLauncher.CreateStartInfo(@"C:\dev\Underdome.Shell.exe", null, null);

            Assert.False(info.UseShellExecute);
            Assert.Equal("Development", info.Environment[dotnetVariable]);
            Assert.Equal(@"C:\dev\client-ui\dist", info.Environment[shellVariable]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(dotnetVariable, null);
            Environment.SetEnvironmentVariable(shellVariable, previousShell);
        }
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void TrustedEnvironment_FromCurrentProcess_ReadsWholeProcessEnvironment()
    {
        const string name = "UNDERDOME_TEST_054_MACHINE";
        Environment.SetEnvironmentVariable(name, "valore");
        try
        {
            var trusted = TrustedEnvironment.FromCurrentProcess();

            Assert.Equal("valore", trusted.Values[name.ToLowerInvariant()]);
            Assert.Equal(Environment.GetEnvironmentVariable("SystemRoot"), trusted.Values["systemroot"]);
            Assert.Equal(Environment.GetEnvironmentVariables().Count, trusted.Values.Count);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void Policy_UserVariablesFromConfiguration()
    {
        var policy = Policy();

        Assert.Equal(AgentTestHost.DefaultUserVariables.Length, policy.UserVariables.Count);
        Assert.Contains("sessionname", policy.UserVariables);
        Assert.DoesNotContain("OneDrive", policy.UserVariables);
    }
}

/// <summary>Test che cambiano l'ambiente del processo: mai in parallelo con altri.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessEnvironmentGroup
{
    public const string Name = "ProcessEnvironment";
}
