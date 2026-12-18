using System.Reflection;
using System.Runtime.InteropServices;

namespace Underdome.Tests.Architecture;

/// <summary>
/// Import nativi (P/Invoke) dichiarati da un insieme di tipi, condiviso dai test di architettura di agente e shell
/// (piano 047, par. 5.1; file collegato anche in Underdome.Shell.Tests). Vede sia <c>DllImport</c> sia i metodi interni
/// generati da <c>LibraryImport</c>, che portano il flag <see cref="MethodAttributes.PinvokeImpl"/>.
/// </summary>
// Req: AG-11, AG-12
internal static class NativeImportInspector
{
    public const BindingFlags AllDeclared =
        BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    /// <summary>Un import nativo: metodo che lo dichiara, DLL (minuscolo, con estensione) e punto d'ingresso esatto.</summary>
    public sealed record NativeImport(MethodInfo Method, string Dll, string EntryPoint)
    {
        public (string Dll, string EntryPoint) Key => (Dll, EntryPoint);

        public override string ToString() => $"{Method.DeclaringType?.FullName}.{Method.Name} -> {Dll}!{EntryPoint}";
    }

    public static IEnumerable<MethodInfo> AllMethods(IEnumerable<Type> types) =>
        types.SelectMany(type => type.GetMethods(AllDeclared));

    public static IEnumerable<MethodInfo> AllMethods(Assembly assembly) => AllMethods(assembly.GetTypes());

    public static List<NativeImport> Imports(Assembly assembly) => Imports(assembly.GetTypes());

    public static List<NativeImport> Imports(IEnumerable<Type> types)
    {
        var result = new List<NativeImport>();
        foreach (var method in AllMethods(types).Where(IsNativeImport))
        {
            var dllImport = method.GetCustomAttribute<DllImportAttribute>();
            var library = method.GetCustomAttribute<LibraryImportAttribute>();
            var dll = (dllImport?.Value ?? library?.LibraryName ?? string.Empty).ToLowerInvariant();
            if (dll.Length > 0 && !dll.EndsWith(".dll", StringComparison.Ordinal))
            {
                dll += ".dll";
            }

            var entryPoint = dllImport?.EntryPoint ?? library?.EntryPoint ?? method.Name;
            result.Add(new NativeImport(method, dll, entryPoint));
        }

        return result;
    }

    /// <summary>Import presenti nel codice ma assenti dall'elenco chiuso.</summary>
    public static List<string> NotInAllowlist(IEnumerable<NativeImport> imports, IReadOnlySet<(string Dll, string EntryPoint)> allowlist) =>
        [.. imports.Where(i => !allowlist.Contains(i.Key)).Select(i => i.ToString()).Distinct().Order(StringComparer.Ordinal)];

    /// <summary>Voci dell'elenco chiuso che il codice non importa più: l'elenco deve restare minimo (piano 047, par. 5.1).</summary>
    public static List<string> UnusedAllowlistEntries(IEnumerable<NativeImport> imports, IReadOnlySet<(string Dll, string EntryPoint)> allowlist)
    {
        var used = imports.Select(i => i.Key).ToHashSet();
        return [.. allowlist.Where(e => !used.Contains(e)).Select(e => $"{e.Dll}!{e.EntryPoint}").Order(StringComparer.Ordinal)];
    }

    public static bool IsNativeImport(MethodBase method) =>
        (method.Attributes & MethodAttributes.PinvokeImpl) != 0
        || method.GetCustomAttribute<DllImportAttribute>() is not null;
}
