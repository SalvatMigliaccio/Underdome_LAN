using System.Runtime.CompilerServices;

namespace Underdome.Shell.Tests.Support;

/// <summary>Percorsi del repository per i test che leggono sorgenti e fixture.</summary>
internal static class RepoPaths
{
    /// <summary>Radice del repository: risalendo dalla cartella dei test o, se compilati altrove, da questo sorgente.</summary>
    public static string Root => FindRoot(AppContext.BaseDirectory) ?? FindRoot(SourceDirectory()) ?? throw new DirectoryNotFoundException("Underdome.sln");

    private static string? FindRoot(string start)
    {
        var dir = new DirectoryInfo(start);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Underdome.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName;
    }

    private static string SourceDirectory([CallerFilePath] string path = "") => Path.GetDirectoryName(path) ?? string.Empty;

    public static string ShellSources => Path.Combine(Root, "src", "Underdome.Shell");

    public static string ShellFixtures => Path.Combine(Root, "tests", "fixtures", "shell-protocol");

    /// <summary>File sorgente della shell (esclusi bin e obj).</summary>
    public static IEnumerable<string> ShellSourceFiles(params string[] extensions) =>
        Directory.EnumerateFiles(ShellSources, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));
}
