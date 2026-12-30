using Underdome.Agent.Cleanup;
using Underdome.Agent.Tests.Storage;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Cleanup;

// Req: SC-06, SC-07 - piano 071, par. 5.2 passo 4 e par. 5.4 (qa M6): la cancellazione condivisa dai passi 4 e 5 non esce mai dalla
// cartella confine, rifiuta confini pericolosi (radice di un'unita', rete) e rimuove i collegamenti senza seguirli.
// Solo file in %TEMP%\underdome-tests.
public sealed class SafeTreeDeleterTests : IDisposable
{
    private readonly TempDirectory _temp = new("safe-tree");

    public void Dispose() => _temp.Dispose();

    [Fact]
    [Trait("Req", "SC-07")]
    public void Delete_PathOutsideBoundary_ThrowsAndTouchesNothing()
    {
        var boundary = Directory.CreateDirectory(_temp.Combine("profilo")).FullName;
        var outside = Directory.CreateDirectory(_temp.Combine("fuori")).FullName;
        File.WriteAllText(Path.Combine(outside, "dato.txt"), "x");

        Assert.Throws<InvalidOperationException>(() => SafeTreeDeleter.Delete(outside, boundary));
        // Fratello con lo stesso prefisso testuale: non e' "dentro".
        var sibling = Directory.CreateDirectory(_temp.Combine("profilo-altro")).FullName;
        Assert.Throws<InvalidOperationException>(() => SafeTreeDeleter.Delete(sibling, boundary));
        // Risalita con "..": normalizzata e rifiutata.
        Assert.Throws<InvalidOperationException>(() => SafeTreeDeleter.Delete(Path.Combine(boundary, "..", "fuori"), boundary));

        Assert.True(File.Exists(Path.Combine(outside, "dato.txt")));
        Assert.True(Directory.Exists(sibling));
    }

    [Theory]
    [Trait("Req", "SC-07")]
    [InlineData(@"C:\")]
    [InlineData(@"\\srv\condivisa")]
    public void Delete_DangerousBoundary_Throws(string boundary)
    {
        var path = Path.Combine(boundary, "x");

        Assert.Throws<InvalidOperationException>(() => SafeTreeDeleter.Delete(path, boundary));
    }

    [Fact]
    [Trait("Req", "SC-06")]
    public void Delete_MissingPath_NothingToDo()
    {
        var boundary = Directory.CreateDirectory(_temp.Combine("profilo")).FullName;

        SafeTreeDeleter.Delete(Path.Combine(boundary, "assente"), boundary);

        Assert.True(Directory.Exists(boundary));
    }

    [Fact]
    [Trait("Req", "SC-06")]
    public void Delete_TreeWithReadOnlyFilesAndFolders_RemovedCompletely()
    {
        var boundary = Directory.CreateDirectory(_temp.Combine("profilo")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(boundary, "a", "b")).FullName;
        var file = Path.Combine(nested, "sola-lettura.txt");
        File.WriteAllText(file, "x");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        new DirectoryInfo(nested).Attributes |= FileAttributes.ReadOnly;

        SafeTreeDeleter.Delete(boundary, boundary);

        Assert.False(Directory.Exists(boundary));
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void Delete_JunctionInsideBoundary_OnlyLinkRemoved_TargetIntact()
    {
        var boundary = Directory.CreateDirectory(_temp.Combine("profilo")).FullName;
        var outside = Directory.CreateDirectory(_temp.Combine("esterna")).FullName;
        File.WriteAllText(Path.Combine(outside, "gioco.sav"), "x");
        var link = Path.Combine(boundary, "Documenti");
        if (!ProtectedDirectoriesTests.MakeJunction(link, outside))
        {
            Assert.Skip("mklink /J non disponibile su questa macchina.");
        }

        // Il collegamento stesso come bersaglio (caso di LauncherDataCleaner con uno schema che lo indica).
        SafeTreeDeleter.Delete(link, boundary);

        Assert.Null(SafeTreeDeleter.GetAttributesNoFollow(link));
        Assert.True(File.Exists(Path.Combine(outside, "gioco.sav")));
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void GetAttributesNoFollow_Junction_ReportsReparsePoint_MissingIsNull()
    {
        var boundary = Directory.CreateDirectory(_temp.Combine("profilo")).FullName;
        var outside = Directory.CreateDirectory(_temp.Combine("esterna")).FullName;
        var link = Path.Combine(boundary, "collegamento");
        if (!ProtectedDirectoriesTests.MakeJunction(link, outside))
        {
            Assert.Skip("mklink /J non disponibile su questa macchina.");
        }

        var attributes = SafeTreeDeleter.GetAttributesNoFollow(link);
        Directory.Delete(link, recursive: false); // solo il collegamento, prima del Dispose della cartella temporanea

        Assert.NotNull(attributes);
        Assert.True((attributes.Value & FileAttributes.ReparsePoint) != 0);
        Assert.Null(SafeTreeDeleter.GetAttributesNoFollow(Path.Combine(boundary, "assente")));
    }

    [Theory]
    [Trait("Req", "SC-07")]
    [InlineData(@"C:\Users\Cliente", @"C:\Users\Cliente", true)]
    [InlineData(@"C:\Users\Cliente\AppData", @"C:\Users\Cliente", true)]
    [InlineData(@"c:\users\cliente\appdata", @"C:\Users\Cliente\", true)]
    [InlineData(@"C:\Users\Cliente2", @"C:\Users\Cliente", false)]
    [InlineData(@"C:\Users\Cliente\..\Altro", @"C:\Users\Cliente", false)]
    [InlineData(@"C:\Users", @"C:\Users\Cliente", false)]
    public void IsInside_LexicalBoundary(string path, string boundary, bool inside) =>
        Assert.Equal(inside, SafeTreeDeleter.IsInside(path, boundary));

    // Piano 078, par. 5.5, criterio 7: una cartella che diventa collegamento tra l'elenco dei figli e la loro cancellazione fa fallire
    // l'operazione senza toccare la destinazione (punto di prova interno tra elenco e rilettura degli attributi).
    [Fact]
    [Trait("Req", "SC-07")]
    public void Delete_FolderSwappedForJunctionAfterEnumeration_IOExceptionTargetIntact()
    {
        var boundary = Directory.CreateDirectory(_temp.Combine("profilo")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(boundary, @"AppData\Local")).FullName;
        File.WriteAllText(Path.Combine(folder, "cache.bin"), "x");
        var outside = Directory.CreateDirectory(_temp.Combine("esterna")).FullName;
        File.WriteAllText(Path.Combine(outside, "cache.bin"), "dati");
        var probe = _temp.Combine("sonda");
        if (!ProtectedDirectoriesTests.MakeJunction(probe, outside))
        {
            Assert.Skip("mklink /J non disponibile su questa macchina.");
        }

        Directory.Delete(probe, recursive: false);
        var swapped = false;

        try
        {
            Assert.Throws<IOException>(() => SafeTreeDeleter.Delete(Path.Combine(boundary, "AppData"), boundary, path =>
            {
                if (!string.Equals(path, folder, StringComparison.OrdinalIgnoreCase) || swapped)
                {
                    return;
                }

                Directory.Delete(folder, recursive: true);
                swapped = ProtectedDirectoriesTests.MakeJunction(folder, outside);
            }));

            Assert.True(swapped);

            Assert.True(File.Exists(Path.Combine(outside, "cache.bin")));
            Assert.Equal("dati", File.ReadAllText(Path.Combine(outside, "cache.bin")));
        }
        finally
        {
            if (swapped && SafeTreeDeleter.GetAttributesNoFollow(folder) is { } attributes && (attributes & FileAttributes.ReparsePoint) != 0)
            {
                Directory.Delete(folder, recursive: false); // solo il collegamento
            }
        }
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void Delete_FolderUnchangedAfterEnumeration_Deleted()
    {
        var boundary = Directory.CreateDirectory(_temp.Combine("profilo")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(boundary, @"a\b")).FullName;
        File.WriteAllText(Path.Combine(folder, "f.txt"), "x");
        var visited = new List<string>();

        SafeTreeDeleter.Delete(Path.Combine(boundary, "a"), boundary, visited.Add);

        Assert.False(Directory.Exists(Path.Combine(boundary, "a")));
        Assert.Equal(2, visited.Count);
    }
}
