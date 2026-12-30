using Underdome.Agent.Tests.Architecture;

namespace Underdome.Agent.Tests;

// Req: AG-11, AG-13, D-05 - piano 047, par. 5.2-5.3: nessuna API o proprieta' vietata nei sorgenti di agente e shell,
// solo pacchetti NuGet ammessi, solo DLL native ammesse e nessun driver nel pacchetto della postazione.
public sealed class ForbiddenApiSourceScanTests
{
    // Piano 047, par. 5.2: l'elenco minimo che il file di dati deve sempre contenere (toglierne una voce fa fallire la suite).
    private static readonly string[] PlanTokens =
    [
        "SetWindowsHookEx", "SetWinEventHook", "RegisterHotKey", "RegisterRawInputDevices", "ReadProcessMemory",
        "WriteProcessMemory", "VirtualAllocEx", "VirtualProtectEx", "CreateRemoteThread", "NtCreateThreadEx", "QueueUserAPC",
        "SetThreadContext", "DebugActiveProcess", "LoadLibrary", "SendInput", "keybd_event", "mouse_event", "DeviceIoControl",
        ".MainModule", ".Modules", "PROCESS_VM_", "PROCESS_ALL_ACCESS", "PROCESS_CREATE_THREAD", "Topmost=\"True\"",
        "Topmost = true", "WS_EX_TOPMOST", "HWND_TOPMOST", "SetWindowPos", "SetParent", "SetWindowLong", "CreateService", "sc.exe",
    ];

    private static readonly string[] PlanPackages =
    [
        "Microsoft.Extensions.*", "Microsoft.AspNetCore.SignalR.Client", "Microsoft.Data.Sqlite",
        "System.Security.Cryptography.ProtectedData", "Microsoft.Web.WebView2",
    ];

    private static readonly string[] SharedMsBuildFiles = ["Directory.Build.props", "Directory.Packages.props", "Directory.Build.targets"];

    private static readonly string[] BinaryExtensions = [".dll", ".exe"];

    private static AnticheatConstraints Constraints { get; } = AnticheatConstraints.Load();

    [Fact]
    [Trait("Req", "AG-11")]
    [Trait("Req", "AG-13")]
    public void ConstraintsFile_ContainsEveryPlanToken_WithReason()
    {
        var tokens = Constraints.ForbiddenSourceTokens.Select(t => t.Token).ToList();
        Assert.All(PlanTokens, token => Assert.Contains(token, tokens));
        Assert.Equal(tokens.Count, tokens.Distinct(StringComparer.Ordinal).Count());
        Assert.All(Constraints.ForbiddenSourceTokens, t => Assert.False(string.IsNullOrWhiteSpace(t.Reason), t.Token));
        Assert.All(Constraints.AllowedPackages, p => Assert.False(string.IsNullOrWhiteSpace(p.Reason), p.Pattern));
        Assert.All(Constraints.AllowedNativeDlls, d => Assert.False(string.IsNullOrWhiteSpace(d.Reason), d.Name));
        Assert.All(Constraints.AllowedNativeExecutables, d => Assert.False(string.IsNullOrWhiteSpace(d.Reason), d.Name));
        Assert.All(Constraints.ForbiddenFileExtensions, e => Assert.False(string.IsNullOrWhiteSpace(e.Reason), e.Extension));
    }

    [Fact]
    [Trait("Req", "AG-11")]
    [Trait("Req", "D-05")]
    public void ConstraintsFile_PackagesAndNativeDlls_AreExactlyThePlanLists()
    {
        Assert.Equal(PlanPackages.Order(StringComparer.Ordinal), Constraints.AllowedPackages.Select(p => p.Pattern).Order(StringComparer.Ordinal));
        Assert.Equal(["WebView2Loader.dll", "e_sqlite3.dll"], Constraints.AllowedNativeDlls.Select(d => d.Name).Order(StringComparer.Ordinal));
        Assert.Contains(".sys", Constraints.ForbiddenFileExtensions.Select(e => e.Extension));
    }

    [Fact]
    [Trait("Req", "AG-11")]
    [Trait("Req", "AG-13")]
    public void StationSources_ContainNoForbiddenApiOrProperty()
    {
        var files = RepoFiles.StationSourceFiles(".cs", ".xaml");
        Assert.Contains(files, f => f.EndsWith("MainWindow.xaml", StringComparison.Ordinal));
        Assert.Contains(files, f => f.EndsWith(Path.Combine("Interop", "Kernel32.cs"), StringComparison.Ordinal));

        var violations = ForbiddenSourceScanner.ScanFiles(RepoFiles.Root, files, Constraints.ForbiddenSourceTokens);

        Assert.Empty(violations);
    }

    [Fact]
    [Trait("Req", "AG-11")]
    [Trait("Req", "AG-13")]
    public void Scanner_FlagsTopmostInTemporaryFile()
    {
        // Piano 047, par. 7: un file di prova con "Topmost = true" passato alla funzione di scansione viene segnalato.
        var directory = Directory.CreateTempSubdirectory("underdome-scan-");
        try
        {
            var file = Path.Combine(directory.FullName, "Overlay.cs");
            File.WriteAllText(file, "namespace Probe;\n\ninternal sealed class Overlay\n{\n    public void Show(dynamic w) { w.Topmost = true; }\n}\n");

            var violations = ForbiddenSourceScanner.ScanFiles(directory.FullName, [file], Constraints.ForbiddenSourceTokens);

            var violation = Assert.Single(violations);
            Assert.StartsWith("Overlay.cs:5: 'Topmost = true'", violation, StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [Trait("Req", "AG-11")]
    [InlineData("var m = process.MainModule;", ".MainModule")]
    [InlineData("[LibraryImport(\"user32.dll\", EntryPoint = \"SetWindowsHookExW\")]", "SetWindowsHookEx")]
    [InlineData("const uint Access = PROCESS_VM_READ;", "PROCESS_VM_")]
    [InlineData("<Window Topmost=\"True\">", "Topmost=\"True\"")]
    [InlineData("/// Usa SendInput per i tasti.", "SendInput")]
    [InlineData("// nota: ReadProcessMemory", "ReadProcessMemory")]
    public void Scanner_FlagsForbiddenToken_EvenInOrdinaryComments(string line, string token)
    {
        var violations = ForbiddenSourceScanner.ScanText("Probe.cs", line, Constraints.ForbiddenSourceTokens).ToList();
        Assert.Contains(violations, v => v.Contains($"'{token}'", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "AG-11")]
    public void Scanner_IgnoresOnlyReqCommentLines()
    {
        // Piano 047, par. 8: l'unica eccezione sono le righe "// Req: AG-1x" che citano un'API come divieto.
        const string text = "    // Req: AG-11 - vietati SetWindowsHookEx e ReadProcessMemory\n// Req: SC-01 SetWindowsHookEx\n";
        var violations = ForbiddenSourceScanner.ScanText("Probe.cs", text, Constraints.ForbiddenSourceTokens).ToList();
        var violation = Assert.Single(violations);
        Assert.StartsWith("Probe.cs:2:", violation, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "AG-11")]
    [Trait("Req", "D-05")]
    public void StationProjects_ReferenceOnlyAllowedPackages()
    {
        var projects = RepoFiles.StationProjectFiles();
        Assert.Contains(projects, p => p.EndsWith("Underdome.Agent.csproj", StringComparison.Ordinal));
        Assert.Contains(projects, p => p.EndsWith("Underdome.Shell.csproj", StringComparison.Ordinal));

        // Anche i file comuni dell'MSBuild: un PackageReference o GlobalPackageReference li' finirebbe in agente e shell.
        var shared = SharedMsBuildFiles
            .Select(name => Path.Combine(RepoFiles.Root, name))
            .Where(File.Exists);
        var references = RepoFiles.PackageReferences(projects.Concat(shared));
        Assert.Contains(references, r => r.Package == "Microsoft.Web.WebView2");

        var violations = references
            .Where(r => !Constraints.AllowedPackages.Any(p => p.Matches(r.Package)))
            .Select(r => $"{r.Project}: {r.Package}")
            .ToList();
        Assert.Empty(violations);
    }

    [Fact]
    [Trait("Req", "D-05")]
    public void AllowedPackagePattern_MatchesOnlyItsFamily()
    {
        var extensions = Assert.Single(Constraints.AllowedPackages, p => p.Pattern == "Microsoft.Extensions.*");
        Assert.True(extensions.Matches("Microsoft.Extensions.Hosting.WindowsServices"));
        Assert.False(extensions.Matches("Microsoft.ExtensionsEvil"));
        Assert.DoesNotContain(Constraints.AllowedPackages, p => p.Matches("Microsoft.AspNetCore.App"));
        Assert.DoesNotContain(Constraints.AllowedPackages, p => p.Matches("Microsoft.Data.Sqlite.Evil"));
    }

    [Fact]
    [Trait("Req", "AG-11")]
    [Trait("Req", "D-05")]
    public void PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers()
    {
        // Piano 047, par. 5.3: controlla il pacchetto di publish-station.ps1 se presente, altrimenti la prova si salta.
        var root = RepoFiles.StationArtifacts;
        if (!Directory.Exists(root))
        {
            Assert.Skip($"Pacchetto della postazione non trovato in '{root}': esegui ./scripts/publish-station.ps1 per controllare le DLL pubblicate.");
        }

        var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        Assert.Contains(files, f => Path.GetFileName(f) == "Underdome.Agent.dll");
        Assert.Contains(files, f => Path.GetFileName(f) == "Underdome.Shell.dll");
        // Piano 069 par. 5.1 e 072 par. 5.5 (qa M6): il pacchetto comprende il segnaposto della shell di Winlogon.
        Assert.Contains(files, f => Path.GetFileName(f) == "Underdome.SessionHost.dll");

        var forbiddenExtensions = Constraints.ForbiddenFileExtensions.Select(e => e.Extension).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var drivers = files.Where(f => forbiddenExtensions.Contains(Path.GetExtension(f))).Select(f => Path.GetRelativePath(root, f)).ToList();
        Assert.Empty(drivers);

        var allowedDlls = Constraints.AllowedNativeDlls.Select(d => d.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var allowedExes = Constraints.AllowedNativeExecutables.Select(d => d.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nativeViolations = files
            .Where(f => BinaryExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Where(RepoFiles.IsNativeBinary)
            .Where(f => !(string.Equals(Path.GetExtension(f), ".dll", StringComparison.OrdinalIgnoreCase)
                ? allowedDlls
                : allowedExes).Contains(Path.GetFileName(f)))
            .Select(f => Path.GetRelativePath(root, f))
            .ToList();
        Assert.Empty(nativeViolations);
    }
}
