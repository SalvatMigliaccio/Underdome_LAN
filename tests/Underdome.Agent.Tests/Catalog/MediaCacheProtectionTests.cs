using System.Security.Principal;
using Underdome.Agent.Configuration;
using Underdome.Agent.Tests.Storage;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Catalog;

// Req: SC-01, FE-11 - piano 052, par. 5.2-5.3, criteri 3, 5 e 7: cache delle immagini senza collegamenti seguiti.
public sealed class MediaCacheProtectionTests
{
    private static readonly SecurityIdentifier Client = new("S-1-5-21-1000000001-1000000002-1000000003-1001");

    [Theory]
    [Trait("Req", "FE-11")]
    [Trait("Req", "SC-01")]
    [InlineData("media-reparse")]
    [InlineData("cache-owner")]
    public async Task UnsafeCacheOrMedia_Unavailable_NoAclNoDownloadNoDelete_AlertOnce(string what)
    {
        var fs = new FakeFileSystemSecurity();
        await using var kit = new CatalogKit(AgentSessionMode.Wts, fs, Client);
        var media = FakeFileSystemSecurity.Key(kit.MediaDirectory);
        var cache = FakeFileSystemSecurity.Key(kit.CacheDirectory);
        Directory.CreateDirectory(media);
        var png = CatalogSamples.Png();
        var sha = CatalogSamples.Sha(png);
        await File.WriteAllBytesAsync(Path.Combine(media, sha + ".png"), png, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(media, "estraneo.txt"), "x", TestContext.Current.CancellationToken);
        if (what == "media-reparse")
        {
            fs.ReparsePoints.Add(media);
        }
        else
        {
            fs.Owners[cache] = Client;
        }

        fs.Mismatched.Add(cache);
        fs.Mismatched.Add(media);
        kit.Http.SetMedia(sha, png);

        await kit.InitializeAsync();
        kit.Media.PrepareDirectory();
        await kit.Media.DownloadMissingAsync([sha], TestContext.Current.CancellationToken);
        kit.Media.Prune([]);

        Assert.False(kit.Media.IsAvailable);
        Assert.Null(kit.Media.TryGetFileName(sha));
        Assert.Empty(kit.Http.Requests);
        Assert.Empty(fs.Calls);
        Assert.Equal(2, Directory.GetFiles(media).Length);
        Assert.Single(kit.Alerts(), a => a.Code == "unsafe-cache-directory");
    }

    [Fact]
    [Trait("Req", "FE-11")]
    public async Task SafeCache_Wts_CreatedProtectedAndAvailable()
    {
        var fs = new FakeFileSystemSecurity();
        await using var kit = new CatalogKit(AgentSessionMode.Wts, fs, Client);

        await kit.InitializeAsync();

        Assert.True(kit.Media.IsAvailable);
        Assert.Equal(["create:" + FakeFileSystemSecurity.Key(kit.MediaDirectory)], fs.Calls);
        Assert.Empty(kit.Alerts());
    }

    [Fact]
    [Trait("Req", "Q70")]
    public async Task CurrentUser_NoAclCalls()
    {
        var fs = new FakeFileSystemSecurity();
        await using var kit = new CatalogKit(AgentSessionMode.CurrentUser, fs);

        await kit.InitializeAsync();

        Assert.Empty(fs.Calls);
        Assert.True(Directory.Exists(kit.MediaDirectory));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "FE-11")]
    public async Task PruneAndRescan_OnlyRegularFiles()
    {
        var fs = new FakeFileSystemSecurity();
        await using var kit = new CatalogKit(fileSystem: fs);
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        var media = kit.MediaDirectory;
        var kept = CatalogSamples.Png(1);
        var unreferenced = CatalogSamples.Png(2);
        var linked = CatalogSamples.Png(3);
        await File.WriteAllBytesAsync(Path.Combine(media, CatalogSamples.Sha(kept) + ".png"), kept, ct);
        await File.WriteAllBytesAsync(Path.Combine(media, CatalogSamples.Sha(unreferenced) + ".png"), unreferenced, ct);
        await File.WriteAllTextAsync(Path.Combine(media, "nome-sbagliato.png"), "x", ct);
        Directory.CreateDirectory(Path.Combine(media, "x"));
        await File.WriteAllTextAsync(Path.Combine(media, "x", "dentro.txt"), "x", ct);
        var linkPath = Path.Combine(media, CatalogSamples.Sha(linked) + ".png");
        await File.WriteAllBytesAsync(linkPath, linked, ct);
        fs.ReparsePoints.Add(FakeFileSystemSecurity.Key(linkPath));

        kit.Media.Prune([CatalogSamples.Sha(kept), CatalogSamples.Sha(linked)]);
        kit.Media.Prune([CatalogSamples.Sha(kept), CatalogSamples.Sha(linked)]);

        Assert.Equal(
            new[] { CatalogSamples.Sha(kept) + ".png", CatalogSamples.Sha(linked) + ".png" }.Order(StringComparer.Ordinal),
            Directory.GetFiles(media).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.True(File.Exists(Path.Combine(media, "x", "dentro.txt")));
        Assert.NotNull(kit.Media.TryGetFileName(CatalogSamples.Sha(kept)));
        Assert.Null(kit.Media.TryGetFileName(CatalogSamples.Sha(linked)));
        var skipped = kit.MediaLogger.Collector.GetSnapshot().Where(r => r.Id.Id == 1817).Select(r => r.Message).ToList();
        Assert.Equal(2, skipped.Count);
        Assert.Contains(skipped, m => m.Contains(" x ", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task Prune_RealJunctionInMedia_TargetUntouched()
    {
        await using var kit = new CatalogKit();
        await kit.InitializeAsync();
        var target = Path.Combine(kit.CacheDirectory, "fuori");
        Directory.CreateDirectory(target);
        await File.WriteAllTextAsync(Path.Combine(target, "file-del-cliente.txt"), "x", TestContext.Current.CancellationToken);
        var link = Path.Combine(kit.MediaDirectory, "giunzione");
        if (!ProtectedDirectoriesTests.MakeJunction(link, target))
        {
            Assert.Skip("mklink /J non disponibile su questa macchina.");
        }

        kit.Media.Prune([]);

        Assert.True(Directory.Exists(link));
        Assert.True(File.Exists(Path.Combine(target, "file-del-cliente.txt")));
        Directory.Delete(link);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task Download_TargetIsReparsePoint_NotWritten()
    {
        var fs = new FakeFileSystemSecurity();
        await using var kit = new CatalogKit(fileSystem: fs);
        await kit.InitializeAsync();
        var png = CatalogSamples.Png();
        var sha = CatalogSamples.Sha(png);
        kit.Http.SetMedia(sha, png);
        fs.ReparsePoints.Add(FakeFileSystemSecurity.Key(Path.Combine(kit.MediaDirectory, sha + ".png")));

        await kit.Media.DownloadMissingAsync([sha], TestContext.Current.CancellationToken);

        Assert.Null(kit.Media.TryGetFileName(sha));
        Assert.Empty(Directory.GetFiles(kit.MediaDirectory));
        Assert.Contains(kit.MediaLogger.Collector.GetSnapshot(), r => r.Id.Id == 1817);
    }

    // Req: SC-01, FE-11 - piano 054, par. 5.5, criterio 11: mai scrittura attraverso un .tmp preesistente.
    [Fact]
    [Trait("Req", "SC-01")]
    public async Task Download_PreexistingTmpHardLink_ExternalFileUntouched()
    {
        await using var kit = new CatalogKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        var png = CatalogSamples.Png();
        var sha = CatalogSamples.Sha(png);
        kit.Http.SetMedia(sha, png);
        var external = Path.Combine(kit.CacheDirectory, "file-del-cliente.bin");
        await File.WriteAllTextAsync(external, "contenuto originale", ct);
        var temp = Path.Combine(kit.MediaDirectory, sha + ".png.tmp");
        if (!MakeHardLink(temp, external))
        {
            Assert.Skip("mklink /H non disponibile su questa macchina.");
        }

        await kit.Media.DownloadMissingAsync([sha], ct);

        Assert.Equal("contenuto originale", await File.ReadAllTextAsync(external, ct));
        Assert.Equal(png, await File.ReadAllBytesAsync(Path.Combine(kit.MediaDirectory, sha + ".png"), ct));
        Assert.False(File.Exists(temp));
        Assert.Equal(sha + ".png", kit.Media.TryGetFileName(sha));
    }

    [Fact]
    [Trait("Req", "FE-11")]
    public async Task Download_TmpNotDeletable_NothingWritten_Skipped()
    {
        await using var kit = new CatalogKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        var png = CatalogSamples.Png();
        var sha = CatalogSamples.Sha(png);
        kit.Http.SetMedia(sha, png);
        var temp = Path.Combine(kit.MediaDirectory, sha + ".png.tmp");
        await File.WriteAllTextAsync(temp, "bloccato", ct);

        using (new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await kit.Media.DownloadMissingAsync([sha], ct);
        }

        Assert.Equal("bloccato", await File.ReadAllTextAsync(temp, ct));
        Assert.False(File.Exists(Path.Combine(kit.MediaDirectory, sha + ".png")));
        Assert.Null(kit.Media.TryGetFileName(sha));
        Assert.Contains(kit.MediaLogger.Collector.GetSnapshot(), r => r.Id.Id == 1817 && r.Message.Contains(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "FE-11")]
    public async Task Download_StaleRegularTmp_ReplacedByNewContent()
    {
        await using var kit = new CatalogKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        var png = CatalogSamples.Png();
        var sha = CatalogSamples.Sha(png);
        kit.Http.SetMedia(sha, png);
        await File.WriteAllTextAsync(Path.Combine(kit.MediaDirectory, sha + ".png.tmp"), "residuo di un avvio interrotto", ct);

        await kit.Media.DownloadMissingAsync([sha], ct);

        Assert.Equal(png, await File.ReadAllBytesAsync(Path.Combine(kit.MediaDirectory, sha + ".png"), ct));
        Assert.False(File.Exists(Path.Combine(kit.MediaDirectory, sha + ".png.tmp")));
    }

    private static bool MakeHardLink(string link, string target)
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /H \"{link}\" \"{target}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (process is null)
            {
                return false;
            }

            process.WaitForExit(10_000);
            return process.HasExited && process.ExitCode == 0 && File.Exists(link);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
