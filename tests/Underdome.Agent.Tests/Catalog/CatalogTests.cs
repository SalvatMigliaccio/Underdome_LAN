using System.Net;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Underdome.Agent.Catalog;
using Underdome.Agent.Configuration;
using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;
using Underdome.Domain.Catalog;

namespace Underdome.Agent.Tests.Catalog;

/// <summary>Componenti del piano 039 su journal e cartella temporanei, server HTTP finto.</summary>
internal sealed class CatalogKit : IAsyncDisposable
{
    private readonly TempDirectory _cache = new("agent-cache");

    public CatalogKit(AgentSessionMode mode = AgentSessionMode.CurrentUser, FakeFileSystemSecurity? fileSystem = null, SecurityIdentifier? clientSid = null)
    {
        Unit = new AgentUnit.Kit(AgentUnit.T0, o =>
        {
            o.CacheDirectory = _cache.Path;
            o.SessionMode = mode;
        });
        Store = new CatalogStore(Unit.Journal);
        FileSystem = fileSystem ?? new FakeFileSystemSecurity();
        var accounts = new FakeAccounts(clientSid);
        Directories = new ProtectedDirectories(Unit.OptionsValue, FileSystem, new FakeAclInspector(), accounts, NullLogger<ProtectedDirectories>.Instance);
        Media = new MediaCache(Http, accounts, Unit.Alerts, Directories, FileSystem, Unit.OptionsValue, MediaLogger);
        Sync = new CatalogSync(Http, Store, Media, Unit.ServerData, Unit.Alerts, Unit.OptionsValue, NullLogger<CatalogSync>.Instance);
    }

    public AgentUnit.Kit Unit { get; }

    public FakeFileSystemSecurity FileSystem { get; }

    public Microsoft.Extensions.Logging.Testing.FakeLogger<MediaCache> MediaLogger { get; } = new();

    public ProtectedDirectories Directories { get; }

    public string CacheDirectory => _cache.Path;

    public FakeAgentHttp Http { get; } = new();

    public CatalogStore Store { get; }

    public MediaCache Media { get; }

    public CatalogSync Sync { get; }

    public string MediaDirectory => Media.MediaDirectory;

    public async Task InitializeAsync()
    {
        await Unit.Journal.InitializeAsync(TestContext.Current.CancellationToken);
        Media.PrepareDirectory();
    }

    public List<AgentAlert> Alerts()
    {
        var alerts = new List<AgentAlert>();
        while (Unit.Alerts.Peek() is { } alert)
        {
            alerts.Add(alert);
            Unit.Alerts.Remove(alert);
        }

        return alerts;
    }

    public async ValueTask DisposeAsync()
    {
        Sync.Dispose();
        Store.Dispose();
        await Unit.DisposeAsync();
        _cache.Dispose();
    }
}

// Req: FE-11, SC-13 - piano 039, criterio 2.
public sealed class MediaCacheTests
{
    [Fact]
    [Trait("Req", "FE-11")]
    [Trait("Req", "SC-13")]
    public async Task ValidPng_SavedAsShaPng()
    {
        await using var kit = new CatalogKit();
        await kit.InitializeAsync();
        var png = CatalogSamples.Png();
        var sha = CatalogSamples.Sha(png);
        kit.Http.SetMedia(sha, png);

        await kit.Media.DownloadMissingAsync([sha], TestContext.Current.CancellationToken);

        Assert.Equal(sha + ".png", kit.Media.TryGetFileName(sha));
        Assert.Equal(png, await File.ReadAllBytesAsync(Path.Combine(kit.MediaDirectory, sha + ".png"), TestContext.Current.CancellationToken));
        Assert.Single(Directory.GetFiles(kit.MediaDirectory));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task BytesNotMatchingHash_DiscardedWithAlert()
    {
        await using var kit = new CatalogKit();
        await kit.InitializeAsync();
        var sha = CatalogSamples.Sha(CatalogSamples.Png(1));
        kit.Http.SetMedia(sha, CatalogSamples.Png(2));

        await kit.Media.DownloadMissingAsync([sha], TestContext.Current.CancellationToken);

        Assert.Null(kit.Media.TryGetFileName(sha));
        Assert.Empty(Directory.GetFiles(kit.MediaDirectory));
        Assert.Contains(kit.Alerts(), a => a.Code == "media-hash-mismatch");
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task SixMegabytes_Discarded()
    {
        await using var kit = new CatalogKit();
        await kit.InitializeAsync();
        var big = new byte[6 * 1024 * 1024];
        CatalogSamples.Png().CopyTo(big, 0);
        var sha = CatalogSamples.Sha(big);
        kit.Http.SetMedia(sha, big);

        await kit.Media.DownloadMissingAsync([sha], TestContext.Current.CancellationToken);

        Assert.Null(kit.Media.TryGetFileName(sha));
        Assert.Empty(Directory.GetFiles(kit.MediaDirectory));
    }

    [Fact]
    [Trait("Req", "FE-11")]
    public async Task Svg_Discarded()
    {
        await using var kit = new CatalogKit();
        await kit.InitializeAsync();
        var svg = "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"u8.ToArray();
        var sha = CatalogSamples.Sha(svg);
        kit.Http.SetMedia(sha, svg);

        await kit.Media.DownloadMissingAsync([sha], TestContext.Current.CancellationToken);

        Assert.Null(kit.Media.TryGetFileName(sha));
        Assert.Empty(Directory.GetFiles(kit.MediaDirectory));
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("..\\..\\agent.db")]
    [InlineData("0F343B0931126A20F133D67C2B018A3B5B1F7E1F2A1D8F0B8D5C3B2A19181716")]
    [Trait("Req", "SC-13")]
    public async Task InvalidSha_NoRequestSent(string sha)
    {
        await using var kit = new CatalogKit();
        await kit.InitializeAsync();

        await kit.Media.DownloadMissingAsync([sha], TestContext.Current.CancellationToken);

        Assert.Empty(kit.Http.Requests);
    }

    [Fact]
    [Trait("Req", "FE-11")]
    public async Task SyncRemovingItemWithCover_CoverFileDeleted_ForeignFilesDeleted()
    {
        await using var kit = new CatalogKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        var keepPng = CatalogSamples.Png(1);
        var dropPng = CatalogSamples.Png(2);
        kit.Http.SetMedia(CatalogSamples.Sha(keepPng), keepPng);
        kit.Http.SetMedia(CatalogSamples.Sha(dropPng), dropPng);
        var keep = CatalogSamples.Item("Resta", cover: CatalogSamples.Sha(keepPng));
        var drop = CatalogSamples.Item("Esce", cover: CatalogSamples.Sha(dropPng));
        kit.Http.SetCatalog(1, keep, drop);
        Assert.True(await kit.Sync.SyncAsync(ct));
        Assert.Equal(2, Directory.GetFiles(kit.MediaDirectory).Length);
        await File.WriteAllTextAsync(Path.Combine(kit.MediaDirectory, "estraneo.txt"), "x", ct);

        kit.Http.SetCatalog(2, keep);
        Assert.True(await kit.Sync.SyncAsync(ct));

        Assert.Equal([CatalogSamples.Sha(keepPng) + ".png"], Directory.GetFiles(kit.MediaDirectory).Select(Path.GetFileName));
        Assert.Null(kit.Media.TryGetFileName(CatalogSamples.Sha(dropPng)));
    }
}

// Req: AG-07, AG-09, FE-09 - piano 039, criteri 1 e 3.
public sealed class CatalogSyncTests
{
    [Fact]
    [Trait("Req", "AG-07")]
    [Trait("Req", "AG-09")]
    public async Task InvalidCommandAndInvalidMatcher_DiscardedOrReduced_WarningsOnceOverTwoSyncs()
    {
        await using var kit = new CatalogKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        var bad = CatalogSamples.Item("Cattivo", launchCommand: "cmd.exe /c");
        var wildcard = CatalogSamples.Item("Jolly", matchers: ["*.exe"]);
        kit.Http.SetCatalog(3, bad, wildcard);

        Assert.True(await kit.Sync.SyncAsync(ct));
        Assert.True(await kit.Sync.SyncAsync(ct));

        var item = Assert.Single(kit.Store.Items);
        Assert.Equal(wildcard.Id, item.Item.Id);
        Assert.Empty(item.Matchers);
        Assert.Empty(item.Item.ExecutableMatchers);
        var alerts = kit.Alerts();
        Assert.Single(alerts, a => a.Code == "invalid-catalog-item");
        Assert.Single(alerts, a => a.Code == "invalid-matcher");
        Assert.Single(alerts, a => a.Code == "game-without-matcher");
        Assert.DoesNotContain(alerts, a => a.Message!.Contains("cmd.exe", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    [Trait("Req", "FE-09")]
    public async Task Sync_SavedInJournal_ReloadedByNewStoreWithoutServer()
    {
        await using var kit = new CatalogKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        kit.Http.SetCatalog(5, CatalogSamples.Item("A", sortOrder: 2), CatalogSamples.Item("B", sortOrder: 1));
        Assert.True(await kit.Sync.SyncAsync(ct));

        using var reopened = new CatalogStore(kit.Unit.Journal);
        await reopened.EnsureLoadedAsync(ct);

        Assert.Equal(5, reopened.Version);
        Assert.Equal(["B", "A"], reopened.Items.Select(i => i.Item.Name));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task TooManyItems_WholeCatalogRejected_CacheKept()
    {
        await using var kit = new CatalogKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        kit.Http.SetCatalog(1, CatalogSamples.Item("A"));
        Assert.True(await kit.Sync.SyncAsync(ct));

        kit.Http.SetCatalog(2, [.. Enumerable.Range(0, 501).Select(i => CatalogSamples.Item("X" + i))]);

        Assert.False(await kit.Sync.SyncAsync(ct));
        Assert.Equal(1, kit.Store.Version);
        Assert.Contains(kit.Alerts(), a => a.Code == "invalid-catalog");
    }

    [Fact]
    [Trait("Req", "FE-09")]
    public async Task ServerError_CacheKept()
    {
        await using var kit = new CatalogKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        kit.Http.SetCatalog(1, CatalogSamples.Item("A"));
        Assert.True(await kit.Sync.SyncAsync(ct));
        kit.Http.Routes[AgentProtocol.CatalogPath] = () => new HttpResponseMessage(HttpStatusCode.InternalServerError);

        Assert.False(await kit.Sync.SyncAsync(ct));

        Assert.Single(kit.Store.Items);
    }
}

// Req: AG-07, SC-03 - piano 039, par. 5.1 (difesa in profondità sul comando di avvio).
public sealed class LaunchCommandShapeTests
{
    [Theory]
    [InlineData("steam://rungameid/730", null, true)]
    [InlineData("com.epicgames.launcher://apps/fn%3A4fe75bbc?action=launch&silent=true", null, false)]
    [InlineData("com.epicgames.launcher://apps/Fortnite?action=launch", null, true)]
    [InlineData("riotclient://launch", null, true)]
    [InlineData(@"D:\Games\Riot Client\RiotClientServices.exe", "--launch-product=league_of_legends", true)]
    [InlineData("cmd.exe /c", null, false)]
    [InlineData(@"C:\Windows\System32\cmd.exe", null, false)]
    [InlineData(@"\\server\share\game.exe", null, false)]
    [InlineData(@"D:\Games\..\x.exe", null, false)]
    [InlineData(@"D:\Games\game.exe:stream.exe", null, false)]
    [InlineData("steam://rungameid/730", "--x", false)]
    [InlineData("http://evil/x.exe", null, false)]
    [InlineData("steam://../../x", null, false)]
    [Trait("Req", "AG-07")]
    public void IsValid_FollowsServerRules(string command, string? arguments, bool expected)
    {
        Assert.Equal(expected, LaunchCommandShape.IsValid(command, arguments, out _, out _));
    }
}

// Req: FE-10 - piano 039, criterio 4 (Q66).
public sealed class InstalledDetectorTests
{
    public static TheoryData<string, string, string?, string?, bool> Cases => new()
    {
        { "exe esistente", @"D:\Games\A\a.exe", "file", null, true },
        { "exe assente", @"D:\Games\B\b.exe", null, null, false },
        { "uri + FullPath esistente", "com.epicgames.launcher://apps/Fortnite?action=launch", "matcher-file", null, true },
        { "uri + Folder assente", "com.epicgames.launcher://apps/Fortnite?action=launch", "matcher-folder-missing", null, false },
        { "uri + solo FileName, steam registrato", "steam://rungameid/730", "filename", "steam", true },
        { "uri + solo FileName, steam assente", "steam://rungameid/730", "filename", null, false },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    [Trait("Req", "FE-10")]
    public void Evaluate_FollowsRulesInOrder(string label, string command, string? setup, string? registered, bool expected)
    {
        var files = new FakeFileProbe();
        var protocols = new FakeProtocols();
        IReadOnlyList<string> matchers = ["game.exe"];
        switch (setup)
        {
            case "file":
                files.Files.Add(command);
                break;
            case "matcher-file":
                matchers = [@"D:\Games\Fortnite\FortniteClient-Win64-Shipping.exe"];
                files.Files.Add(matchers[0]);
                break;
            case "matcher-folder-missing":
                matchers = [@"D:\Games\Fortnite\", "FortniteClient-Win64-Shipping.exe"];
                protocols.Registered.Add("com.epicgames.launcher");
                break;
        }

        if (registered is not null)
        {
            protocols.Registered.Add(registered);
        }

        var item = CatalogSamples.Item(label, launchCommand: command, matchers: matchers);
        var check = new InstalledDetector(files, protocols).Evaluate(item, CatalogStore.ParseMatchers(matchers));

        Assert.Equal(expected, check.IsInstalled);
    }

    [Fact]
    [Trait("Req", "FE-10")]
    public void DriveRootFolderMatcher_InstalledIfDriveExists()
    {
        // D-34: la cartella può essere la radice di un'unità.
        var files = new FakeFileProbe { Directories = { @"D:\" } };
        var item = CatalogSamples.Item("Root", launchCommand: "steam://rungameid/1", matchers: [@"D:\"]);

        Assert.True(new InstalledDetector(files, new FakeProtocols()).Evaluate(item, CatalogStore.ParseMatchers(item.ExecutableMatchers)).IsInstalled);
    }
}

// Req: FE-10, AG-04 - piano 039, criterio 4 (invio quando cambia e dopo Hello).
public sealed class InstalledScannerTests
{
    [Fact]
    [Trait("Req", "AG-04")]
    public async Task ChangeAndHello_ReportedEachTime_UnchangedNotReported()
    {
        await using var kit = new CatalogKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        var item = CatalogSamples.Item("A", launchCommand: @"D:\Games\A\a.exe");
        await kit.Store.ReplaceAsync(1, [CatalogItemValidator.Validate(item).Item!], ct);
        var files = new FakeFileProbe();
        kit.Unit.Link.IsOnline = true;
        using var scanner = new InstalledScanner(
            kit.Store, new InstalledDetector(files, new FakeProtocols()), kit.Unit.Link, kit.Unit.Clock, kit.Unit.Time, kit.Unit.OptionsValue,
            NullLogger<InstalledScanner>.Instance);

        await scanner.ScanAsync(InstalledScanReason.Startup, ct);
        await scanner.ScanAsync(InstalledScanReason.Interval, ct);
        files.Files.Add(item.LaunchCommand);
        await scanner.ScanAsync(InstalledScanReason.Interval, ct);
        await scanner.ScanAsync(InstalledScanReason.Hello, ct);

        var reports = kit.Unit.Link.Installed.ToArray();
        Assert.Equal(3, reports.Length);
        Assert.False(Assert.Single(reports[0].Items).IsInstalled);
        Assert.True(Assert.Single(reports[1].Items).IsInstalled);
        Assert.True(Assert.Single(reports[2].Items).IsInstalled);

        var saved = Assert.Single((await kit.Unit.Journal.GetCatalogAsync(ct)).Items);
        Assert.True(saved.IsInstalled);
        Assert.NotNull(saved.CheckedAt);
    }

    [Fact]
    [Trait("Req", "AG-04")]
    public async Task Offline_ReportPendingUntilOnline()
    {
        await using var kit = new CatalogKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        await kit.Store.ReplaceAsync(1, [CatalogItemValidator.Validate(CatalogSamples.Item("A")).Item!], ct);
        using var scanner = new InstalledScanner(
            kit.Store, new InstalledDetector(new FakeFileProbe(), new FakeProtocols()), kit.Unit.Link, kit.Unit.Clock, kit.Unit.Time,
            kit.Unit.OptionsValue, NullLogger<InstalledScanner>.Instance);

        await scanner.ScanAsync(InstalledScanReason.Startup, ct);
        Assert.Empty(kit.Unit.Link.Installed);

        kit.Unit.Link.IsOnline = true;
        await scanner.ScanAsync(InstalledScanReason.Interval, ct);
        Assert.Single(kit.Unit.Link.Installed);
    }
}

// Req: FE-10, AG-07 - piano 039, criterio 5.
public sealed class ShellCatalogBuilderTests
{
    [Fact]
    [Trait("Req", "AG-07")]
    [Trait("Req", "FE-10")]
    public async Task OnlyInstalled_Ordered_CoverOnlyIfFilePresent_NoCommandsInJson()
    {
        await using var kit = new CatalogKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        var png = CatalogSamples.Png();
        var presentCover = CatalogSamples.Sha(png);
        var missingCover = CatalogSamples.Sha(CatalogSamples.Png(9));
        kit.Http.SetMedia(presentCover, png);
        await kit.Media.DownloadMissingAsync([presentCover], ct);

        var app = CatalogSamples.Item("Discord", launchCommand: @"C:\Apps\Discord\discord.exe", kind: CatalogItemKind.App, matchers: [], row: "apps", cover: missingCover);
        var game = CatalogSamples.Item("Fortnite", row: "games", sortOrder: 5, cover: presentCover);
        var notInstalled1 = CatalogSamples.Item("Warzone", row: "games", sortOrder: 1);
        var notInstalled2 = CatalogSamples.Item("Steam", launchCommand: @"C:\Steam\steam.exe", kind: CatalogItemKind.Launcher, matchers: [], row: "launchers");
        await kit.Store.ReplaceAsync(1, [.. new[] { app, game, notInstalled1, notInstalled2 }.Select(i => CatalogItemValidator.Validate(i).Item!)], ct);
        await kit.Store.SetInstalledAsync(
            new Dictionary<Guid, bool> { [app.Id] = true, [game.Id] = true, [notInstalled1.Id] = false, [notInstalled2.Id] = false },
            AgentUnit.T0,
            ct);

        var items = new ShellCatalogBuilder(kit.Store, kit.Media).Build();

        Assert.Equal(["Fortnite", "Discord"], items.Select(i => i.Name));
        Assert.Equal(presentCover + ".png", items[0].CoverFileName);
        Assert.Null(items[1].CoverFileName);
        var json = JsonSerializer.Serialize(items, JsonSerializerOptions.Web);
        Assert.DoesNotContain("launchCommand", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("executableMatchers", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("discord.exe", json, StringComparison.OrdinalIgnoreCase);
    }
}

// Req: SC-01, FE-11 - piano 039, criterio 6.
public sealed class MediaFolderAclTests
{
    [Fact]
    [Trait("Req", "SC-01")]
    public void Apply_SystemAndAdminsFull_ClientReadOnly_NoInheritance()
    {
        using var temp = new TempDirectory("media-acl");
        var path = temp.Combine("media");
        var users = new SecurityIdentifier("S-1-5-32-545");

        // Piano 052: la cartella nasce gia' con l'ACL (mai riapplicata a una cartella non verificata).
        new WindowsFileSystemSecurity().CreateProtected(path, MediaFolderAcl.Build(users), WindowsIdentity.GetCurrent().User!);
        try
        {
            var security = new DirectoryInfo(path).GetAccessControl();
            Assert.True(security.AreAccessRulesProtected);
            var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .ToList();
            Assert.Equal(3, rules.Count);
            Assert.All(rules, r => Assert.Equal(AccessControlType.Allow, r.AccessControlType));
            Assert.All(rules, r => Assert.False(r.IsInherited));
            Assert.Equal(FileSystemRights.FullControl, Rights(rules, WellKnownSidType.LocalSystemSid));
            Assert.Equal(FileSystemRights.FullControl, Rights(rules, WellKnownSidType.BuiltinAdministratorsSid));
            var client = Assert.Single(rules, r => r.IdentityReference.Equals(users)).FileSystemRights;
            Assert.Equal(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize, client);
            Assert.Equal((FileSystemRights)0, client & (FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership));
        }
        finally
        {
            // La cartella ora è solo di SYSTEM e Administrators: il proprietario (il test) la riapre per cancellarla.
            var directory = new DirectoryInfo(path);
            var reset = new DirectorySecurity();
            reset.AddAccessRule(new FileSystemAccessRule(
                WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            directory.SetAccessControl(reset);
        }
    }

    private static FileSystemRights Rights(List<FileSystemAccessRule> rules, WellKnownSidType type) =>
        Assert.Single(rules, r => r.IdentityReference.Equals(new SecurityIdentifier(type, null))).FileSystemRights;
}

// Req: FE-09, NF-04 - piano 039, par. 5.1 (journal v2, migrazione automatica da v1).
public sealed class CatalogJournalTests
{
    [Fact]
    [Trait("Req", "FE-09")]
    public async Task JournalV1_MigratedToV2_CatalogTableUsable()
    {
        using var temp = new TempDirectory("journal-v1");
        var path = temp.Combine("agent.db");
        await using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            var command = connection.CreateCommand();
            command.CommandText = JournalSchema.Migrations[0] + "INSERT INTO Meta (Key, Value) VALUES ('SchemaVersion', '1');";
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var journal = new AgentJournal(path, 500, TimeProvider.System);
        await journal.InitializeAsync(TestContext.Current.CancellationToken);

        Assert.Equal("2", await journal.GetMetaAsync(JournalMetaKeys.SchemaVersion, TestContext.Current.CancellationToken));
        var id = Guid.NewGuid();
        await journal.ReplaceCatalogAsync(4, [new CatalogCacheRow(id, "{}", "games", 0)], TestContext.Current.CancellationToken);
        await journal.SaveInstalledAsync([new InstalledItem(id, true)], AgentUnit.T0, TestContext.Current.CancellationToken);
        await journal.ReplaceCatalogAsync(5, [new CatalogCacheRow(id, "{\"x\":1}", "games", 1)], TestContext.Current.CancellationToken);

        var catalog = await journal.GetCatalogAsync(TestContext.Current.CancellationToken);
        Assert.Equal(5, catalog.CatalogVersion);
        var record = Assert.Single(catalog.Items);
        Assert.True(record.IsInstalled);
        Assert.Equal("{\"x\":1}", record.Json);
    }

    [Fact]
    [Trait("Req", "AG-09")]
    public void ParseMatchers_KeepsOnlyValid()
    {
        var matchers = CatalogStore.ParseMatchers(["*.exe", "game.exe", @"D:\Games\", "relative\\x.exe"]);

        Assert.Equal([ExecutableMatcherKind.FileName, ExecutableMatcherKind.Folder], matchers.Select(m => m.Kind));
    }
}
