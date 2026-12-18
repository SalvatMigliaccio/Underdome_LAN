using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Underdome.Shell.Tests.Support;
using Underdome.Tests.Architecture;

namespace Underdome.Shell.Tests;

// Req: AG-11, AG-12, AG-13, SC-01 - vincoli anticheat della shell (piano 042, par. 5.8-5.9; criteri 1 e 8; piano 047).
// La scansione del sorgente per API e pattern vietati di agente e shell sta in
// tests/Underdome.Agent.Tests/ForbiddenApiSourceScanTests.cs (piano 047, par. 5.2).
public sealed partial class ShellArchitectureTests
{
    private const string InteropNamespace = "Underdome.Shell.Interop";

    private const BindingFlags AllDeclared =
        BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private static readonly string[] ForbiddenEntryPoints =
    [
        "SetWindowsHookEx", "SetWindowsHookExA", "SetWindowsHookExW", "SetWinEventHook", "RegisterHotKey",
        "SendInput", "keybd_event", "mouse_event", "SendMessageW", "SendMessageA", "SendMessage",
        "ReadProcessMemory", "WriteProcessMemory", "CreateRemoteThread", "CreateRemoteThreadEx", "VirtualAllocEx",
        "SetWindowPos", "SetForegroundWindow", "RegisterRawInputDevices",
    ];

    private static Assembly ShellAssembly => typeof(AssemblyMarker).Assembly;

    [Fact]
    [Trait("Req", "AG-12")]
    public void ShellAssembly_NativeImports_AreInAllowlist()
    {
        Assert.Empty(NativeImportInspector.NotInAllowlist(NativeImports(), NativeApiAllowlist.Entries));
    }

    [Fact]
    [Trait("Req", "AG-12")]
    public void ShellAllowlist_EveryEntry_IsStillImported()
    {
        // Piano 047, par. 5.1: l'elenco chiuso resta minimo, una voce non piu' usata fa fallire il test.
        Assert.Empty(NativeImportInspector.UnusedAllowlistEntries(NativeImports(), NativeApiAllowlist.Entries));
    }

    [Fact]
    [Trait("Req", "AG-11")]
    [Trait("Req", "AG-12")]
    public void ShellAssembly_NativeImports_ArePresentAndDetected()
    {
        // Il controllo dell'elenco chiuso deve vedere davvero gli import generati da LibraryImport.
        var imports = NativeImports().Select(i => i.Key).ToHashSet();
        Assert.Contains(("user32.dll", "PostMessageW"), imports);
        Assert.Contains(("kernel32.dll", "GetNamedPipeServerProcessId"), imports);
        Assert.True(imports.SetEquals(NativeApiAllowlist.Entries));
    }

    [Fact]
    [Trait("Req", "AG-12")]
    public void ShellAssembly_NativeImports_AreOnlyInInteropNamespace()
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
    [Trait("Req", "AG-13")]
    public void ShellAssembly_ForbiddenNativeApis_NeverImported()
    {
        Assert.DoesNotContain(NativeImports(), i => ForbiddenEntryPoints.Contains(i.EntryPoint, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    [Trait("Req", "AG-11")]
    [Trait("Req", "AG-10")]
    public void PostMessage_IsPrivate_AndCalledOnlyByRequestCloseWithWmClose()
    {
        var postMessage = Assert.Single(AllMethods(), m => m.GetCustomAttribute<LibraryImportAttribute>() is { } a && a.EntryPoint == "PostMessageW");
        Assert.True(postMessage.IsPrivate);

        var callers = Callers(postMessage).Select(m => m.Name).Distinct().ToList();
        Assert.Equal(["RequestClose"], callers);

        var user32 = postMessage.DeclaringType!;
        Assert.Equal(0x0010u, (uint)user32.GetField("WmClose", AllDeclared)!.GetRawConstantValue()!);
        var requestClose = Assert.Single(user32.GetMethods(AllDeclared), m => m.Name == "RequestClose");
        Assert.Equal([typeof(IntPtr)], requestClose.GetParameters().Select(p => p.ParameterType));
    }

    [Fact]
    [Trait("Req", "AG-11")]
    public void OpenProcess_IsPrivate_AndUsedOnlyForLimitedQuery()
    {
        var openProcess = Assert.Single(AllMethods(), m => m.GetCustomAttribute<LibraryImportAttribute>() is { } a && a.EntryPoint == "OpenProcess");
        Assert.True(openProcess.IsPrivate);
        Assert.Equal(["OpenProcessForQuery"], Callers(openProcess).Select(m => m.Name).Distinct());
        Assert.Equal(0x1000u, (uint)openProcess.DeclaringType!.GetField("ProcessQueryLimitedInformation", AllDeclared)!.GetRawConstantValue()!);
    }

    [Fact]
    [Trait("Req", "AG-11")]
    public void ShellAssembly_NeverReadsProcessModules()
    {
        // Process.MainModule e Process.Modules aprono il processo con diritti di lettura della memoria (AG-11).
        var forbidden = new[]
        {
            typeof(Process).GetProperty(nameof(Process.MainModule))!.GetMethod!,
            typeof(Process).GetProperty(nameof(Process.Modules))!.GetMethod!,
        };
        foreach (var method in forbidden)
        {
            Assert.Empty(Callers(method));
        }
    }

    [Fact]
    [Trait("Req", "AG-11")]
    public void ShellSources_NeverSetTopmost()
    {
        var violations = RepoPaths.ShellSourceFiles(".xaml", ".cs")
            .Where(f => TopmostTrue().IsMatch(File.ReadAllText(f)))
            .ToList();
        Assert.Empty(violations);

        var mainWindow = File.ReadAllText(Path.Combine(RepoPaths.ShellSources, "MainWindow.xaml"));
        Assert.Contains("Topmost=\"False\"", mainWindow, StringComparison.Ordinal);
        Assert.Contains("WindowStyle=\"None\"", mainWindow, StringComparison.Ordinal);
        Assert.Contains("WindowState=\"Maximized\"", mainWindow, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void ShellProject_ManifestAbsentOrAsInvoker()
    {
        var csproj = File.ReadAllText(Path.Combine(RepoPaths.ShellSources, "Underdome.Shell.csproj"));
        Assert.DoesNotContain("ApplicationManifest", csproj, StringComparison.OrdinalIgnoreCase);
        foreach (var manifest in RepoPaths.ShellSourceFiles(".manifest"))
        {
            var text = File.ReadAllText(manifest);
            Assert.DoesNotContain("requireAdministrator", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("highestAvailable", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void ShellCode_HasNoHardCodedHostsOrInstallPaths()
    {
        var violations = RepoPaths.ShellSourceFiles(".cs", ".xaml")
            .Where(f => Regex.IsMatch(File.ReadAllText(f), "app\\.underdome|media\\.underdome|%ProgramFiles%|%ProgramData%", RegexOptions.IgnoreCase))
            .Select(Path.GetFileName)
            .ToList();
        Assert.Empty(violations);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "NF-09")]
    public void ShellAssembly_NeverExpandsEnvironmentVariables()
    {
        // Piano 051, par. 5.3, criterio 8: i percorsi si espandono solo con l'elenco chiuso delle cartelle note.
        var expand = typeof(Environment).GetMethod(nameof(Environment.ExpandEnvironmentVariables), [typeof(string)])!;
        Assert.Empty(Callers(expand));
        Assert.DoesNotContain(
            RepoPaths.ShellSourceFiles(".cs"),
            f => File.ReadAllText(f).Contains("ExpandEnvironmentVariables", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void ShellRuntimeConfig_StartupHooksDisabled()
    {
        // Piano 051, par. 5.2, criterio 7: DOTNET_STARTUP_HOOKS ignorato dal runtime della shell.
        var path = Path.Combine(Path.GetDirectoryName(ShellAssembly.Location)!, "Underdome.Shell.runtimeconfig.json");
        Assert.True(File.Exists(path), path);
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        var value = document.RootElement.GetProperty("runtimeOptions").GetProperty("configProperties").GetProperty("System.StartupHookProvider.IsSupported");
        Assert.False(value.GetBoolean());

        var csproj = File.ReadAllText(Path.Combine(RepoPaths.ShellSources, "Underdome.Shell.csproj"));
        Assert.Contains("<StartupHookSupport>false</StartupHookSupport>", csproj, StringComparison.Ordinal);
    }

    [GeneratedRegex("Topmost\\s*=\\s*\"?\\s*true", RegexOptions.IgnoreCase)]
    private static partial Regex TopmostTrue();

    private static IEnumerable<MethodInfo> AllMethods() => NativeImportInspector.AllMethods(ShellAssembly);

    private static IEnumerable<MethodBase> AllMethodsAndConstructors() =>
        ShellAssembly.GetTypes().SelectMany(type => type.GetMethods(AllDeclared).Cast<MethodBase>().Concat(type.GetConstructors(AllDeclared)));

    /// <summary>Metodi della shell il cui IL chiama <paramref name="target"/> (call, callvirt, ldftn, newobj).</summary>
    private static List<MethodBase> Callers(MethodBase target)
    {
        var callers = new List<MethodBase>();
        foreach (var method in AllMethodsAndConstructors())
        {
            var il = method.GetMethodBody()?.GetILAsByteArray();
            if (il is null)
            {
                continue;
            }

            for (var i = 0; i < il.Length - 4; i++)
            {
                var isCall = il[i] == OpCodes.Call.Value || il[i] == OpCodes.Callvirt.Value || il[i] == OpCodes.Newobj.Value;
                var isLdftn = il[i] == 0xFE && i + 5 < il.Length && il[i + 1] == 0x06;
                if (!isCall && !isLdftn)
                {
                    continue;
                }

                var token = BitConverter.ToInt32(il, isLdftn ? i + 2 : i + 1);
                try
                {
                    var resolved = method.Module.ResolveMethod(token, method.DeclaringType?.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null);
                    if (resolved is not null && resolved.MetadataToken == target.MetadataToken && resolved.Module == target.Module)
                    {
                        callers.Add(method);
                        break;
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or BadImageFormatException)
                {
                    // Byte che non è un token di metodo.
                }
            }
        }

        return callers;
    }

    private static List<NativeImportInspector.NativeImport> NativeImports() => NativeImportInspector.Imports(ShellAssembly);
}
