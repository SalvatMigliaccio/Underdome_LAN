using System.Reflection;
using System.Runtime.InteropServices;

namespace Underdome.Agent.Tests;

// Req: D-03, AG-12 - confini dell'assembly dell'agente (docs/04-progettazione-tecnica.md par. 1, piano 002).
public sealed class ArchitectureTests
{
    private static readonly string[] ForbiddenForAgent =
    [
        "Underdome.Server",
        "Underdome.Shell",
        "Microsoft.AspNetCore",
        "Microsoft.EntityFrameworkCore",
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
            .Where(name => ForbiddenForAgent.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)))
            .ToList();

        Assert.Empty(violations);
    }

    // Segnaposto consapevole: in M4 va sostituito da un elenco chiuso di API native ammesse (AG-12).
    [Fact]
    [Trait("Req", "AG-12")]
    public void AgentAssembly_DeclaresNoNativeImports()
    {
        var violations = AgentAssembly
            .GetTypes()
            .SelectMany(type => type.GetMethods(AllDeclaredMethods).Select(method => (type, method)))
            .Where(pair => IsNativeImport(pair.method))
            .Select(pair => $"{pair.type.FullName}.{pair.method.Name}")
            .ToList();

        Assert.Empty(violations);
    }

    private static bool IsNativeImport(MethodInfo method) =>
        (method.Attributes & MethodAttributes.PinvokeImpl) != 0
        || method.GetCustomAttribute<DllImportAttribute>() is not null
        || method.GetCustomAttribute<LibraryImportAttribute>() is not null;
}
