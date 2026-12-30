using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Xml.Linq;

namespace Underdome.Agent.Tests.Architecture;

/// <summary>Elenchi chiusi di <c>anticheat-constraints.json</c> (piano 047, par. 5.2-5.3), ognuno con il motivo.</summary>
internal sealed record AnticheatConstraints(
    IReadOnlyList<ForbiddenToken> ForbiddenSourceTokens,
    IReadOnlyList<AllowedPackage> AllowedPackages,
    IReadOnlyList<AllowedFile> AllowedNativeDlls,
    IReadOnlyList<AllowedFile> AllowedNativeExecutables,
    IReadOnlyList<ForbiddenExtension> ForbiddenFileExtensions)
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static AnticheatConstraints Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Architecture", "anticheat-constraints.json");
        return JsonSerializer.Deserialize<AnticheatConstraints>(File.ReadAllText(path), Options)
            ?? throw new InvalidDataException(path);
    }
}

internal sealed record ForbiddenToken(string Token, string Reason);

internal sealed record AllowedPackage(string Pattern, string Reason)
{
    /// <summary><c>Prefisso.*</c> ammette i pacchetti che iniziano con <c>Prefisso.</c>; altrimenti il nome esatto.</summary>
    public bool Matches(string packageId) =>
        Pattern.EndsWith(".*", StringComparison.Ordinal)
            ? packageId.StartsWith(Pattern[..^1], StringComparison.OrdinalIgnoreCase)
            : string.Equals(packageId, Pattern, StringComparison.OrdinalIgnoreCase);
}

internal sealed record AllowedFile(string Name, string Reason);

internal sealed record ForbiddenExtension(string Extension, string Reason);

/// <summary>
/// Scansione per testo dei sorgenti di agente e shell (piano 047, par. 5.2). L'unica eccezione sono le righe di commento
/// <c>// Req: AG-1x</c> che citano un'API come divieto (par. 8): ogni altra occorrenza, anche in un commento, e' violazione.
/// </summary>
// Req: AG-11, AG-13
internal static class ForbiddenSourceScanner
{
    private const string AllowedCommentPrefix = "// Req: AG-1";

    public static IEnumerable<string> ScanText(string displayPath, string text, IEnumerable<ForbiddenToken> tokens)
    {
        var tokenList = tokens.ToList();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.TrimStart().StartsWith(AllowedCommentPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var token in tokenList.Where(t => line.Contains(t.Token, StringComparison.Ordinal)))
            {
                yield return $"{displayPath}:{i + 1}: '{token.Token}' ({token.Reason})";
            }
        }
    }

    public static List<string> ScanFiles(string root, IEnumerable<string> files, IEnumerable<ForbiddenToken> tokens)
    {
        var tokenList = tokens.ToList();
        return [.. files.SelectMany(f => ScanText(Path.GetRelativePath(root, f), File.ReadAllText(f), tokenList))];
    }
}

/// <summary>Percorsi del repository e file di agente e shell (esclusi bin e obj).</summary>
internal static class RepoFiles
{
    public static string Root
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Underdome.sln")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new DirectoryNotFoundException("Underdome.sln");
        }
    }

    /// <summary>Progetti del pacchetto della postazione; <c>Underdome.SessionHost</c> dal piano 069 (shell di Winlogon).</summary>
    public static string[] StationProjects => ["Underdome.Agent", "Underdome.Shell", "Underdome.SessionHost"];

    public static List<string> StationSourceFiles(params string[] extensions)
    {
        var separator = Path.DirectorySeparatorChar;
        return [.. StationProjects
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(Root, "src", p), "*", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{separator}obj{separator}", StringComparison.OrdinalIgnoreCase)
                && !f.Contains($"{separator}bin{separator}", StringComparison.OrdinalIgnoreCase))
            .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>I <c>.csproj</c> di agente e shell e dei progetti che riferiscono, ricorsivamente (finiscono nel pacchetto).</summary>
    public static List<string> StationProjectFiles()
    {
        var pending = new Stack<string>(StationProjects.Select(p => Path.Combine(Root, "src", p, p + ".csproj")));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (pending.Count > 0)
        {
            var project = Path.GetFullPath(pending.Pop());
            if (!seen.Add(project))
            {
                continue;
            }

            foreach (var reference in XDocument.Load(project).Descendants("ProjectReference"))
            {
                var include = reference.Attribute("Include")?.Value.Replace('\\', Path.DirectorySeparatorChar);
                if (!string.IsNullOrEmpty(include))
                {
                    pending.Push(Path.Combine(Path.GetDirectoryName(project)!, include));
                }
            }
        }

        return [.. seen.Order(StringComparer.Ordinal)];
    }

    public static List<(string Project, string Package)> PackageReferences(IEnumerable<string> projectFiles) =>
        [.. projectFiles.SelectMany(p => XDocument.Load(p).Descendants()
            .Where(e => e.Name.LocalName is "PackageReference" or "GlobalPackageReference")
            .Select(e => (Path.GetFileName(p), e.Attribute("Include")?.Value ?? e.Attribute("Update")?.Value ?? string.Empty)))];

    /// <summary>Cartella del pacchetto di <c>publish-station.ps1</c> (variabile <c>UNDERDOME_STATION_ARTIFACTS</c> o <c>artifacts/station</c>).</summary>
    public static string StationArtifacts =>
        Environment.GetEnvironmentVariable("UNDERDOME_STATION_ARTIFACTS") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Root, "artifacts", "station");

    /// <summary>Vero se il file e' un PE senza metadati .NET (codice nativo); vero anche se non e' un PE leggibile.</summary>
    public static bool IsNativeBinary(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var reader = new PEReader(stream);
            return !reader.HasMetadata;
        }
        catch (BadImageFormatException)
        {
            return true;
        }
    }
}
