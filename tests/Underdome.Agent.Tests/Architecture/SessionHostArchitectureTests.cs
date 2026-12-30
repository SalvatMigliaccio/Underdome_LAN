using System.Reflection;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Underdome.Agent.Tests.Architecture;
using Underdome.Tests.Architecture;

namespace Underdome.Agent.Tests;

// Req: AG-06, AG-11 - piano 069, par. 5.1, criterio 1 (Q112 = A): il segnaposto della shell di Winlogon non fa nulla.
public sealed class SessionHostArchitectureTests
{
    private const BindingFlags AllDeclared =
        BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private static Assembly SessionHostAssembly { get; } = Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "Underdome.SessionHost.dll"));

    [Fact]
    [Trait("Req", "AG-11")]
    public void SessionHost_HasNoNativeImports()
    {
        var imports = SessionHostAssembly.GetTypes()
            .SelectMany(t => t.GetMethods(AllDeclared))
            .Where(m => NativeImportInspector.IsNativeImport(m) || m.GetCustomAttribute<LibraryImportAttribute>() is not null || m.GetCustomAttribute<DllImportAttribute>() is not null)
            .Select(m => $"{m.DeclaringType?.FullName}.{m.Name}")
            .ToList();

        Assert.Empty(imports);
        Assert.Empty(NativeImportInspector.Imports(SessionHostAssembly));
    }

    [Fact]
    [Trait("Req", "AG-11")]
    public void SessionHost_ReferencesOnlyBaseClassLibrary()
    {
        var references = SessionHostAssembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToList();

        Assert.NotEmpty(references);
        Assert.All(references, name => Assert.True(
            name.StartsWith("System", StringComparison.Ordinal) || name is "mscorlib" or "netstandard",
            $"Riferimento non ammesso: {name}"));
        Assert.DoesNotContain(references, name => name.StartsWith("Underdome", StringComparison.Ordinal));
        Assert.DoesNotContain(references, name => name.StartsWith("Microsoft", StringComparison.Ordinal));
        Assert.DoesNotContain(references, name => name.Contains("Windows.Forms", StringComparison.Ordinal) || name.StartsWith("Presentation", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "AG-06")]
    public void SessionHost_HasExactlyOneTypeWithMain()
    {
        var entry = SessionHostAssembly.EntryPoint;
        Assert.NotNull(entry);
        var withMain = SessionHostAssembly.GetTypes()
            .Where(t => t.GetMethods(AllDeclared).Any(m => m.Name == "Main"))
            .ToList();

        Assert.Equal([entry.DeclaringType!], withMain);
    }

    [Fact]
    [Trait("Req", "AG-06")]
    [Trait("Req", "AG-11")]
    public void SessionHostProject_IsWinExe_NoPackagesNoProjectReferencesNoUiFramework()
    {
        var project = XDocument.Load(Path.Combine(RepoFiles.Root, "src", "Underdome.SessionHost", "Underdome.SessionHost.csproj"));
        string? Property(string name) => project.Descendants(name).Select(e => e.Value.Trim()).FirstOrDefault();

        Assert.Equal("WinExe", Property("OutputType"));
        Assert.Equal("true", Property("InvariantGlobalization"));
        Assert.Empty(project.Descendants("PackageReference"));
        Assert.Empty(project.Descendants("ProjectReference"));
        Assert.Empty(project.Descendants("Reference"));
        Assert.Null(Property("UseWPF"));
        Assert.Null(Property("UseWindowsForms"));
        Assert.Null(Property("AllowUnsafeBlocks"));
    }
}
