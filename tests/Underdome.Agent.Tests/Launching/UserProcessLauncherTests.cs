using System.ComponentModel;
using Underdome.Agent.Launching;
using Underdome.Agent.Session;

namespace Underdome.Agent.Tests.Launching;

// Req: SC-01, SC-12, Q70 - piano 051, par. 5.1, criteri 1 e 4: filtro dell'ambiente solo in Wts, mai in CurrentUser.
[Collection(ProcessEnvironmentGroup.Name)]
public sealed class UserProcessLauncherTests
{
    private static readonly ClientSession Session = new(2, "S-1-5-21-1", "Cliente");

    private static TrustedEnvironment Trusted() => new(new Dictionary<string, string?>
    {
        ["ProgramFiles"] = @"C:\Program Files",
        ["Path"] = @"C:\Windows\system32",
    });

    [Theory]
    [Trait("Req", "SC-01")]
    [Trait("Req", "SC-12")]
    [InlineData(@"C:\Program Files\Underdome\Shell\Underdome.Shell.exe", null)]
    [InlineData(@"C:\Giochi\gioco.exe", "-novid")]
    public async Task Wts_EveryStart_PassesMachineFilter(string path, string? arguments)
    {
        Func<IReadOnlyList<KeyValuePair<string, string>>, IReadOnlyList<KeyValuePair<string, string>>>? captured = null;
        var launcher = new WtsUserProcessLauncher(TimeProvider.System, Trusted(), (sessionId, exe, line, directory, filter) =>
        {
            Assert.Equal(Session.SessionId, sessionId);
            Assert.Equal(path, exe);
            captured = filter;
            return 1234;
        });

        var launched = await launcher.StartAsync(Session, path, arguments, null, TestContext.Current.CancellationToken);

        Assert.Equal(1234, launched.ProcessId);
        Assert.NotNull(captured);
        var result = captured(
        [
            new("DOTNET_STARTUP_HOOKS", @"C:\Users\Cliente\x.dll"),
            new("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", "--remote-debugging-port=9222"),
            new("ProgramFiles", @"C:\Users\Cliente\pf"),
            new("APPDATA", @"C:\Users\Cliente\AppData\Roaming"),
        ]);
        Assert.Equal(
            [new("APPDATA", @"C:\Users\Cliente\AppData\Roaming"), new("Path", @"C:\Windows\system32"), new("ProgramFiles", @"C:\Program Files")],
            result);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task Wts_UnreadableEnvironmentBlock_StartFails()
    {
        var launcher = new WtsUserProcessLauncher(TimeProvider.System, Trusted(), (_, _, _, _, _) => throw new InvalidDataException("blocco"));

        var ex = await Assert.ThrowsAsync<UserProcessStartException>(
            () => launcher.StartAsync(Session, @"C:\Giochi\gioco.exe", null, null, TestContext.Current.CancellationToken));
        Assert.IsType<InvalidDataException>(ex.InnerException);
    }

    [Fact]
    [Trait("Req", "AG-12")]
    public async Task Wts_Win32Error_KeepsCode()
    {
        var launcher = new WtsUserProcessLauncher(TimeProvider.System, Trusted(), (_, _, _, _, _) => throw new Win32Exception(5));

        var ex = await Assert.ThrowsAsync<UserProcessStartException>(
            () => launcher.StartAsync(Session, @"C:\Giochi\gioco.exe", null, null, TestContext.Current.CancellationToken));
        Assert.Equal(5, ex.Win32Error);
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
    public void TrustedEnvironment_FromCurrentProcess_ReadsMachineVariables()
    {
        var trusted = TrustedEnvironment.FromCurrentProcess();

        Assert.Equal(ChildEnvironment.MachineVariables.Count, trusted.Values.Count);
        Assert.Equal(Environment.GetEnvironmentVariable("SystemRoot"), trusted.Values["systemroot"]);
    }
}

/// <summary>Test che cambiano l'ambiente del processo: mai in parallelo con altri.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessEnvironmentGroup
{
    public const string Name = "ProcessEnvironment";
}
