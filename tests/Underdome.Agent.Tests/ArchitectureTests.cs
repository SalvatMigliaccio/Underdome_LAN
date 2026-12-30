using System.Reflection;
using System.Runtime.InteropServices;
using Underdome.Agent.Tests.Architecture;
using Underdome.Tests.Architecture;

namespace Underdome.Agent.Tests;

// Req: D-03, AG-12 - confini dell'assembly dell'agente (docs/04-progettazione-tecnica.md par. 1, piani 002, 036, 037, 047).
// La scansione del sorgente per API e pattern vietati di agente e shell sta in ForbiddenApiSourceScanTests (piano 047).
public sealed class ArchitectureTests
{
    private const string InteropNamespace = "Underdome.Agent.Interop";

    private static readonly string[] ForbiddenForAgent =
    [
        "Underdome.Server",
        "Underdome.Shell",
        "Microsoft.AspNetCore",
        "Microsoft.EntityFrameworkCore",
    ];

    // Piano 037, par. 5.8: tra gli assembly Microsoft.AspNetCore* l'agente puo' usare solo il client SignalR.
    private static readonly string[] AllowedSignalRClient =
    [
        "Microsoft.AspNetCore.SignalR.Client",
        "Microsoft.AspNetCore.SignalR.Client.Core",
        "Microsoft.AspNetCore.SignalR.Common",
        "Microsoft.AspNetCore.SignalR.Protocols.Json",
        "Microsoft.AspNetCore.Http.Connections.Client",
        "Microsoft.AspNetCore.Http.Connections.Common",
        "Microsoft.AspNetCore.Connections.Abstractions",
    ];

    private const BindingFlags AllDeclaredMethods =
        BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private static Assembly AgentAssembly => typeof(AssemblyMarker).Assembly;

    [Fact]
    [Trait("Req", "D-03")]
    public void AgentAssembly_References_NoServerOrShell()
    {
        var violations = AgentAssembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name => !AllowedSignalRClient.Contains(name, StringComparer.Ordinal))
            .Where(name => ForbiddenForAgent.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)))
            .ToList();

        Assert.Empty(violations);
    }

    [Fact]
    [Trait("Req", "D-03")]
    public void AgentAssembly_AspNetCoreReferences_AreOnlySignalRClient()
    {
        var aspNetCore = AgentAssembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name => name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal))
            .ToList();

        Assert.All(aspNetCore, name => Assert.Contains(name, AllowedSignalRClient));
        Assert.Contains("Microsoft.AspNetCore.SignalR.Client.Core", aspNetCore);
    }

    [Fact]
    [Trait("Req", "D-03")]
    public void AgentDependencies_NoAspNetCoreServerAssembly()
    {
        // Anche le dipendenze transitive copiate nell'output: solo il client SignalR.
        var directory = Path.GetDirectoryName(AgentAssembly.Location)!;
        var violations = Directory.GetFiles(directory, "Microsoft.AspNetCore*.dll")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => !AllowedSignalRClient.Contains(name!, StringComparer.Ordinal))
            .ToList();

        Assert.Empty(violations);
    }

    [Fact]
    [Trait("Req", "AG-12")]
    public void AgentAssembly_NativeImports_AreInAllowlist()
    {
        Assert.Empty(NativeImportInspector.NotInAllowlist(NativeImports(), NativeApiAllowlist.Entries));
    }

    [Fact]
    [Trait("Req", "AG-12")]
    public void AgentAllowlist_EveryEntry_IsStillImported()
    {
        // Piano 047, par. 5.1: l'elenco chiuso resta minimo, una voce non piu' usata fa fallire il test.
        Assert.Empty(NativeImportInspector.UnusedAllowlistEntries(NativeImports(), NativeApiAllowlist.Entries));
    }

    [Fact]
    [Trait("Req", "AG-11")]
    public void NativeImportCheck_FlagsForbiddenHookImport_InProbeAssembly()
    {
        // Piano 047, par. 7: prova di regressione del controllo stesso con un LibraryImport("user32", "SetWindowsHookExW")
        // dichiarato solo nell'assembly dei test.
        var probeImports = NativeImportInspector.Imports([typeof(ForbiddenImportProbe)]);

        Assert.Contains(probeImports, i => i.Key == ("user32.dll", "SetWindowsHookExW"));
        var violations = NativeImportInspector.NotInAllowlist(probeImports, NativeApiAllowlist.Entries);
        Assert.Contains(violations, v => v.EndsWith("user32.dll!SetWindowsHookExW", StringComparison.Ordinal));
        Assert.DoesNotContain(probeImports, i => i.Method.DeclaringType?.Assembly == AgentAssembly);
    }

    [Fact]
    [Trait("Req", "AG-12")]
    public void AgentAssembly_NativeImports_AreOnlyInInteropNamespace()
    {
        var declared = AllMethods()
            .Where(m => NativeImportInspector.IsNativeImport(m) || m.GetCustomAttribute<LibraryImportAttribute>() is not null)
            .Where(m => !(m.DeclaringType?.Namespace ?? string.Empty).StartsWith(InteropNamespace, StringComparison.Ordinal))
            .Select(m => $"{m.DeclaringType?.FullName}.{m.Name}")
            .ToList();

        Assert.Empty(declared);
    }

    [Fact]
    [Trait("Req", "AG-11")]
    [Trait("Req", "AG-12")]
    public void AgentAssembly_NativeImports_ArePresentAndDetected()
    {
        // Il controllo dell'elenco chiuso deve vedere davvero gli import generati da LibraryImport (piano 040).
        var imports = NativeImports().Select(i => i.Key).ToHashSet();
        Assert.Contains(("kernel32.dll", "OpenProcess"), imports);
        Assert.Contains(("advapi32.dll", "CreateProcessAsUserW"), imports);
    }

    [Fact]
    [Trait("Req", "AG-11")]
    public void OpenProcess_OnlyThroughWrapperWithClosedRights()
    {
        // Piano 040, par. 5.5: OpenProcess privato, raggiungibile solo dal wrapper con l'enum chiuso dei diritti.
        var declared = AllMethods()
            .Where(m => m.GetCustomAttribute<LibraryImportAttribute>() is { } a && (a.EntryPoint ?? m.Name) == "OpenProcess")
            .ToList();
        var method = Assert.Single(declared);
        Assert.True(method.IsPrivate);

        // Piano 069, par. 5.3: enum combinabile ([Flags]) per l'adozione, sempre con gli stessi soli diritti (None e' rifiutato).
        var rights = AgentAssembly.GetType("Underdome.Agent.Interop.ProcessAccessRight", throwOnError: true)!;
        Assert.Equal(["None", "QueryLimitedInformation", "Synchronize", "Terminate"], Enum.GetNames(rights).Order());
        Assert.NotNull(rights.GetCustomAttribute<FlagsAttribute>());

        var wrapper = method.DeclaringType!.GetMethods(AllDeclaredMethods)
            .Where(m => m.Name == "OpenProcess" && !m.IsPrivate)
            .ToList();
        var parameters = Assert.Single(wrapper).GetParameters();
        Assert.Equal([typeof(int), rights], parameters.Select(p => p.ParameterType));
    }

    [Theory]
    [Trait("Req", "AG-11")]
    [InlineData(0)] // None
    [InlineData(4 | 1)] // Terminate | QueryLimitedInformation
    [InlineData(4 | 2)] // Terminate | Synchronize
    [InlineData(8)] // fuori dall'enum
    public void OpenProcess_TerminateNotCombinable_NoneAndUnknownRejected(int rights)
    {
        // Piano 069, par. 5.3: il wrapper rifiuta le combinazioni prima di qualunque chiamata nativa.
        Assert.Throws<ArgumentOutOfRangeException>(() => Interop.Kernel32.OpenProcess(Environment.ProcessId, (Interop.ProcessAccessRight)rights));
    }

    [Fact]
    [Trait("Req", "AG-11")]
    public void OpenProcess_QueryAndSynchronizeCombined_OpensOwnProcess()
    {
        using var handle = Interop.Kernel32.OpenProcess(
            Environment.ProcessId, Interop.ProcessAccessRight.QueryLimitedInformation | Interop.ProcessAccessRight.Synchronize);
        Assert.False(handle.IsInvalid);
        Assert.Equal(Environment.ProcessPath, Interop.NativeSessions.TryGetImagePath(handle), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Req", "AG-11")]
    public void AgentAssembly_ForbiddenNativeApis_NeverImported()
    {
        string[] forbidden =
        [
            "SetWindowsHookExW", "SetWindowsHookExA", "SetWindowsHookEx", "ReadProcessMemory", "WriteProcessMemory",
            "CreateRemoteThread", "CreateRemoteThreadEx", "VirtualAllocEx", "NtReadVirtualMemory", "NtWriteVirtualMemory",
        ];
        Assert.DoesNotContain(NativeImports(), i => forbidden.Contains(i.EntryPoint, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "SC-03")]
    public void LaunchingSources_NeverReadUserRegistry()
    {
        // Piano 044, criterio 2 (Q62): i gestori dei link si leggono solo da HKLM.
        string[] forbidden = ["HKEY_CURRENT_USER", "Registry.CurrentUser", "RegistryHive.CurrentUser", "HKCU"];
        var violations = AgentSourceFiles()
            .Where(file => file.Contains(Path.DirectorySeparatorChar + "Launching" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .SelectMany(file => forbidden.Where(token => File.ReadAllText(file).Contains(token, StringComparison.Ordinal)).Select(token => $"{file}: {token}"))
            .ToList();

        Assert.Empty(violations);
    }

    [Fact]
    [Trait("Req", "AG-11")]
    [Trait("Req", "AG-12")]
    public void TerminateRight_UsedOnlyByAppCloser()
    {
        // Piano 045, par. 5.4 e criterio 8: PROCESS_TERMINATE e TerminateProcess solo dalla chiusura delle applicazioni.
        var allowed = new[] { Path.Combine("Interop", "Kernel32.cs"), Path.Combine("Closing", "AppCloser.cs") };
        string[] tokens = ["ProcessAccessRight.Terminate", "Kernel32.TerminateProcess", "TerminateProcess("];
        var users = AgentSourceFiles()
            .Where(file => tokens.Any(token => File.ReadAllText(file).Contains(token, StringComparison.Ordinal)))
            .Select(file => Path.GetRelativePath(SourceRoot(), file))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(allowed.Order(StringComparer.Ordinal), users);
        Assert.Contains("ProcessAccessRight.Terminate", File.ReadAllText(Path.Combine(SourceRoot(), "Closing", "AppCloser.cs")), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "WL-05")]
    [Trait("Req", "AG-12")]
    public void RealShutdown_ReachableOnlyFromWindowsPowerApi()
    {
        // Piano 045, par. 5.3: InitiateShutdownW e il privilegio solo da NativePower, NativePower solo da WindowsPowerApi,
        // WindowsPowerApi creata solo nel ramo Wts della registrazione dei servizi.
        Assert.Equal(
            [Path.Combine("Interop", "NativePower.cs")],
            FilesContaining("AdvApi32.InitiateShutdown", "AdvApi32.AdjustTokenPrivileges", "AdvApi32.LookupPrivilegeValue", "OpenCurrentProcessToken")
                .Where(f => f != Path.Combine("Interop", "AdvApi32.cs")));
        Assert.Equal([Path.Combine("Power", "PowerApi.cs")], FilesContaining("NativePower."));
        Assert.Equal([Path.Combine("Hosting", "AgentHostBuilder.cs")], FilesContaining("new WindowsPowerApi("));
    }

    [Fact]
    [Trait("Req", "AG-12")]
    [Trait("Req", "SC-01")]
    public void EnvironmentBlockAndCreateProcessAsUser_CalledOnlyFromNativeSessions()
    {
        // Piano 051, par. 5.5: l'ambiente dei processi del cliente si costruisce e si filtra in un solo punto.
        Assert.Equal(
            [Path.Combine("Interop", "NativeSessions.cs")],
            FilesContaining("UserEnv.CreateEnvironmentBlock", "UserEnv.DestroyEnvironmentBlock", "AdvApi32.CreateProcessAsUser"));
        Assert.Equal([Path.Combine("Launching", "UserProcessLauncher.cs")], FilesContaining("NativeSessions.StartProcessAsSessionUser"));
        Assert.Equal([Path.Combine("Interop", "NativeSessions.cs")], FilesContaining("EnvironmentBlock.Read("));
    }

    [Fact]
    [Trait("Req", "AG-12")]
    [Trait("Req", "SC-07")]
    public void LogoffAndDeleteProfile_ReachableOnlyFromWtsImplementations()
    {
        // Piano 071, par. 5.7: DeleteProfileW solo da NativeProfiles, NativeProfiles solo da WindowsProfileApi; logout solo da
        // NativeSessions tramite WindowsWtsSessions; entrambe create solo nel ramo Wts della registrazione dei servizi.
        Assert.Equal([Path.Combine("Interop", "NativeProfiles.cs")], FilesContaining("UserEnv.DeleteProfile("));
        Assert.Equal([Path.Combine("Cleanup", "CleanupPlatform.cs")], FilesContaining("NativeProfiles."));
        Assert.Equal([Path.Combine("Interop", "NativeSessions.cs")], FilesContaining("WtsApi32.WTSLogoffSession", "WtsApi32.WTSEnumerateSessions"));
        Assert.Equal([Path.Combine("Cleanup", "CleanupPlatform.cs")], FilesContaining("NativeSessions.LogoffSession"));
        Assert.Equal([Path.Combine("Hosting", "AgentHostBuilder.cs")], FilesContaining("new WindowsProfileApi(", "new WindowsWtsSessions("));
    }

    [Fact]
    [Trait("Req", "AG-12")]
    [Trait("Req", "AG-11")]
    [Trait("Req", "SC-01")]
    public void SetTokenInformationAndLocalGroups_ReachableOnlyFromDeclaredCallers()
    {
        // Piano 077, par. 5.1-5.2: SetTokenInformation solo da NativeSessions (token duplicato per la shell); NetUserGetLocalGroups
        // solo da NativeLocalGroups, a sua volta solo dall'implementazione nativa di IClientGroupMembership, creata solo in Wts.
        Assert.Equal([Path.Combine("Interop", "NativeSessions.cs")], FilesContaining("AdvApi32.SetTokenInformation"));
        Assert.Equal([Path.Combine("Interop", "NetApi32.cs")], FilesContaining("NetApi32.NetUserGetLocalGroups", "NetApi32.NetApiBufferFree"));
        Assert.Equal([Path.Combine("Identity", "ClientGroupMembership.cs")], FilesContaining("NativeLocalGroups.GetLocalGroupNames", "NativeSessions.QuerySessionTokenGroups"));
        Assert.Equal([Path.Combine("Hosting", "AgentHostBuilder.cs")], FilesContaining("new NativeLocalGroupReader(", "new NativeTokenGroupReader("));
    }

    private static List<string> FilesContaining(params string[] tokens) =>
        [.. AgentSourceFiles()
            .Where(file => tokens.Any(token => File.ReadAllText(file).Contains(token, StringComparison.Ordinal)))
            .Select(file => Path.GetRelativePath(SourceRoot(), file))
            .Order(StringComparer.Ordinal)];

    private static string SourceRoot() =>
        Path.GetDirectoryName(AgentSourceFiles().First(f => f.EndsWith(Path.DirectorySeparatorChar + "AssemblyMarker.cs", StringComparison.Ordinal)))!;

    private static List<string> AgentSourceFiles()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Underdome.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        var source = Path.Combine(directory.FullName, "src", "Underdome.Agent");
        var separator = Path.DirectorySeparatorChar;
        var files = Directory.GetFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !f.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(files);
        return files;
    }

    private static IEnumerable<MethodInfo> AllMethods() => NativeImportInspector.AllMethods(AgentAssembly);

    private static List<NativeImportInspector.NativeImport> NativeImports() => NativeImportInspector.Imports(AgentAssembly);
}
