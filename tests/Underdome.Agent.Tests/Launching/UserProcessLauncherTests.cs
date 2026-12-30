using System.ComponentModel;
using System.Security.AccessControl;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Win32.SafeHandles;
using Underdome.Agent.Configuration;
using Underdome.Agent.Connection;
using Underdome.Agent.Launching;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Session;
using Underdome.Agent.Shell;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Tests.Launching;

// Req: SC-01, SC-12, Q70 - piano 051, par. 5.1, criteri 1 e 4; piano 054, par. 5.1, criteri 1, 2 e 4: filtro dell'ambiente
// (elenco ammesso) solo in Wts, mai in CurrentUser.
[Collection(ProcessEnvironmentGroup.Name)]
public sealed class UserProcessLauncherTests
{
    private static readonly ClientSession Session = new(2, "S-1-5-21-1", "Cliente");

    private static ChildEnvironmentPolicy Policy(FakeLogger<ChildEnvironmentPolicy>? logger = null) => new(
        new TrustedEnvironment(new Dictionary<string, string?>
        {
            ["ProgramFiles"] = @"C:\Program Files",
            ["Path"] = @"C:\Windows\system32",
        }),
        AgentUnit.Options(),
        logger ?? new FakeLogger<ChildEnvironmentPolicy>());

    private static AlertQueue NewAlerts() => new(new AgentClock(TimeProvider.System), AgentUnit.Options(), NullLogger<AlertQueue>.Instance);

    private static WtsUserProcessLauncher Launcher(
        SessionProcessStarter start,
        ChildEnvironmentPolicy? policy = null,
        Action<AgentOptions>? configure = null,
        AlertQueue? alerts = null,
        FakeLogger<WtsUserProcessLauncher>? logger = null) => new(
        TimeProvider.System,
        policy ?? Policy(),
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
            new("APPDATA", @"C:\Users\Cliente\AppData\Roaming"),
        ]);
        Assert.Equal(
            [new("APPDATA", @"C:\Users\Cliente\AppData\Roaming"), new("Path", @"C:\Windows\system32"), new("ProgramFiles", @"C:\Program Files")],
            result);

        // Nel log solo il numero delle variabili scartate, mai nomi ne' valori (piano 054, criterio 4).
        var record = Assert.Single(logger.Collector.GetSnapshot(), r => r.Id.Name == "ChildEnvironmentFiltered");
        Assert.Equal(LogLevel.Debug, record.Level);
        Assert.Contains("5", record.Message, StringComparison.Ordinal);
        Assert.All(logger.Collector.GetSnapshot(), r =>
        {
            Assert.DoesNotContain("NODE_OPTIONS", r.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"Users\Cliente", r.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("QT_PLUGIN_PATH", r.Message, StringComparison.OrdinalIgnoreCase);
        });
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
        var expected = ShellProcessSecurity.Create(Session.UserSid);
        Assert.Equal(expected.ProcessDescriptor, shellSecurity.ProcessDescriptor);
        Assert.Equal(expected.ThreadDescriptor, shellSecurity.ThreadDescriptor);
        Assert.NotNull(new RawSecurityDescriptor(shellSecurity.ProcessDescriptor, 0).DiscretionaryAcl);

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
        Assert.Contains("onedrive", policy.UserVariables);
    }
}

/// <summary>Test che cambiano l'ambiente del processo: mai in parallelo con altri.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessEnvironmentGroup
{
    public const string Name = "ProcessEnvironment";
}
