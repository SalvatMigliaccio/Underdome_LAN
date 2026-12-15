using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Underdome.Shell.Tests.Support;

namespace Underdome.Shell.Tests;

// Req: AG-11, AG-12, AG-13, SC-01 - vincoli anticheat della shell (piano 042, par. 5.8-5.9; criteri 1 e 8).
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
        var violations = NativeImports()
            .Where(i => !NativeApiAllowlist.Entries.Contains((i.Dll, i.EntryPoint)))
            .Select(i => $"{i.Method.DeclaringType?.FullName}.{i.Method.Name} -> {i.Dll}!{i.EntryPoint}")
            .ToList();

        Assert.Empty(violations);
    }

    [Fact]
    [Trait("Req", "AG-11")]
    [Trait("Req", "AG-12")]
    public void ShellAssembly_NativeImports_ArePresentAndDetected()
    {
        // Il controllo dell'elenco chiuso deve vedere davvero gli import generati da LibraryImport.
        var imports = NativeImports().Select(i => (i.Dll, i.EntryPoint)).ToHashSet();
        Assert.Contains(("user32.dll", "PostMessageW"), imports);
        Assert.Contains(("kernel32.dll", "GetNamedPipeServerProcessId"), imports);
        Assert.Equal(NativeApiAllowlist.Entries.Count, imports.Count);
    }

    [Fact]
    [Trait("Req", "AG-12")]
    public void ShellAssembly_NativeImports_AreOnlyInInteropNamespace()
    {
        var declared = AllMethods()
            .Where(m => IsNativeImport(m) || m.GetCustomAttribute<LibraryImportAttribute>() is not null)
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
    [Trait("Req", "AG-13")]
    public void ShellSources_NoHotKeysHooksOrSimulatedInput()
    {
        string[] forbidden = ["RegisterHotKey", "SetWindowsHookEx", "SetWinEventHook", "SendInput", "keybd_event", "mouse_event", "HwndSource.AddHook", "AddHook("];
        var violations = RepoPaths.ShellSourceFiles(".cs", ".xaml")
            .SelectMany(f => File.ReadAllLines(f).Select(line => (File: f, Line: line)))
            .Where(x => !x.Line.TrimStart().StartsWith("//", StringComparison.Ordinal))
            .Where(x => forbidden.Any(token => x.Line.Contains(token, StringComparison.Ordinal)))
            .Select(x => $"{Path.GetFileName(x.File)}: {x.Line.Trim()}")
            .ToList();
        Assert.Empty(violations);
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

    [GeneratedRegex("Topmost\\s*=\\s*\"?\\s*true", RegexOptions.IgnoreCase)]
    private static partial Regex TopmostTrue();

    private static IEnumerable<MethodInfo> AllMethods() =>
        ShellAssembly.GetTypes().SelectMany(type => type.GetMethods(AllDeclared));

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

    private static IEnumerable<(MethodInfo Method, string Dll, string EntryPoint)> NativeImports()
    {
        foreach (var method in AllMethods().Where(IsNativeImport))
        {
            var dllImport = method.GetCustomAttribute<DllImportAttribute>();
            var library = method.GetCustomAttribute<LibraryImportAttribute>();
            var dll = (dllImport?.Value ?? library?.LibraryName ?? string.Empty).ToLowerInvariant();
            if (dll.Length > 0 && !dll.EndsWith(".dll", StringComparison.Ordinal))
            {
                dll += ".dll";
            }

            var entryPoint = dllImport?.EntryPoint ?? library?.EntryPoint ?? method.Name;
            yield return (method, dll, entryPoint);
        }
    }

    private static bool IsNativeImport(MethodBase method) =>
        (method.Attributes & MethodAttributes.PinvokeImpl) != 0
        || method.GetCustomAttribute<DllImportAttribute>() is not null;
}
