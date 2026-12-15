using System.Reflection;
using System.Runtime.InteropServices;

namespace Underdome.Agent.Tests;

// Req: D-03, AG-12 - confini dell'assembly dell'agente (docs/04-progettazione-tecnica.md par. 1, piani 002, 036, 037).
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
        var violations = NativeImports()
            .Where(i => !NativeApiAllowlist.Entries.Contains((i.Dll, i.EntryPoint)))
            .Select(i => $"{i.Method.DeclaringType?.FullName}.{i.Method.Name} -> {i.Dll}!{i.EntryPoint}")
            .ToList();

        Assert.Empty(violations);
    }

    [Fact]
    [Trait("Req", "AG-12")]
    public void AgentAssembly_NativeImports_AreOnlyInInteropNamespace()
    {
        var declared = AllMethods()
            .Where(m => IsNativeImport(m) || m.GetCustomAttribute<LibraryImportAttribute>() is not null)
            .Where(m => !(m.DeclaringType?.Namespace ?? string.Empty).StartsWith(InteropNamespace, StringComparison.Ordinal))
            .Select(m => $"{m.DeclaringType?.FullName}.{m.Name}")
            .ToList();

        Assert.Empty(declared);
    }

    private static IEnumerable<MethodInfo> AllMethods() =>
        AgentAssembly.GetTypes().SelectMany(type => type.GetMethods(AllDeclaredMethods));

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

    private static bool IsNativeImport(MethodInfo method) =>
        (method.Attributes & MethodAttributes.PinvokeImpl) != 0
        || method.GetCustomAttribute<DllImportAttribute>() is not null;
}
