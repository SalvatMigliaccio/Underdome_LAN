using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Underdome.Contracts.Agents;
using Underdome.Server.Catalog;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Agents;
using Underdome.Server.Tests.Persistence;
using Underdome.Server.Tests.Sessions;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: PN-10, FE-09, FE-10, FE-11, AG-07, AG-09, TR-03, SC-03, SC-13, SC-14, NF-04, NF-06, SV-02
// Verifica QA indipendente del piano 019: migrazione AddCatalogAndMedia, media upload/serving,
// CRUD catalogo + SignalR su tutte le mutazioni, isolamento agente, validazione comandi e ReportInstalled.
public sealed class QaCatalogMediaTests
{
    private const string PreviousMigrationId = "20261211143000_AddStationPendingShutdown";
    private const string CatalogMigrationId = "20261212114845_AddCatalogAndMedia";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly string[] Cs2Matchers = ["cs2.exe"];
    private static readonly string[] DotaMatchers = ["dota2.exe"];

    [Fact]
    [Trait("Req", "PN-10")]
    [Trait("Req", "FE-09")]
    [Trait("Req", "FE-10")]
    [Trait("Req", "FE-11")]
    [Trait("Req", "SV-02")]
    [Trait("Req", "NF-04")]
    public async Task UpgradeToAddCatalogAndMedia_CreatesVacuumBackupPreservesDataAndAppliesSchema()
    {
        var ct = TestContext.Current.CancellationToken;
        using var dataDir = new TempDirectory("qa-mig-019");
        try
        {
            var dbFile = Path.Combine(dataDir.Path, "db", "underdome.db");
            var backupDir = Path.Combine(dataDir.Path, "backups");
            Directory.CreateDirectory(Path.GetDirectoryName(dbFile)!);

            var connStr = DatabaseLocation.BuildConnectionString(dbFile);
            var optionsBuilder = new DbContextOptionsBuilder<UnderdomeDbContext>();
            UnderdomeDbContextOptions.Configure(optionsBuilder, connStr);
            await using (var preDb = new UnderdomeDbContext(optionsBuilder.Options))
            {
                var migrator = preDb.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(PreviousMigrationId, ct);
            }

            SqliteConnection.ClearAllPools();

            var ticks = TestData.T0.UtcTicks;
            var profileId = Guid.CreateVersion7(TestData.T0);
            var stationId = Guid.CreateVersion7(TestData.T0.AddSeconds(1));
            var rateId = Guid.CreateVersion7(TestData.T0.AddSeconds(2));
            var pId = profileId.ToString("D").ToUpperInvariant();
            var stId = stationId.ToString("D").ToUpperInvariant();
            var rId = rateId.ToString("D").ToUpperInvariant();

            await SqliteTestHelpers.ExecuteAsync(
                dbFile,
                $$"""
                INSERT INTO Settings (Key, Value, UpdatedAt) VALUES ('Billing.MinimumMinutes', '30', {{ticks}});
                INSERT INTO Settings (Key, Value, UpdatedAt) VALUES ('AccessRequest.TimeoutSeconds', '300', {{ticks}});
                INSERT INTO Settings (Key, Value, UpdatedAt) VALUES ('Panel.InactivityMinutes', '15', {{ticks}});
                INSERT INTO Settings (Key, Value, UpdatedAt) VALUES ('Alerts.SessionHourly', 'true', {{ticks}});
                INSERT INTO Settings (Key, Value, UpdatedAt) VALUES ('Wake.TimeoutSeconds', '180', {{ticks}});
                INSERT INTO Settings (Key, Value, UpdatedAt) VALUES ('CatalogVersion', '0', {{ticks}});

                INSERT INTO StationProfiles (Id, Name, OverlayCombo, ExcludedInputDevicesJson)
                VALUES ('{{pId}}', 'Normale', 'Select+Start', '[]');

                INSERT INTO Stations (Id, Number, DisplayName, ProfileId, LastAgentSequence, EnrollmentEpoch, IsEnabled, CurrentState, StateVersion)
                VALUES ('{{stId}}', 1, 'Postazione 1', '{{pId}}', 0, 0, 1, 'Off', 0);

                INSERT INTO StationRates (Id, StationId, CentsPerHour, EffectiveFrom)
                VALUES ('{{rId}}', '{{stId}}', 300, {{ticks}});
                """);

            var time = new TimerTimeProvider(TestData.T0.AddHours(1));
            await using (var factory = SessionTestHelpers.CreateHost(time, new Dictionary<string, string?>
            {
                ["Storage:DataDirectory"] = dataDir.Path,
            }))
            {
                _ = factory.Services;

                await factory.WithDbAsync(async db =>
                {
                    Assert.False(db.Database.HasPendingModelChanges());
                    Assert.Empty(await db.Database.GetPendingMigrationsAsync(ct));

                    var preservedStation = await db.Stations.AsNoTracking().SingleAsync(s => s.Id == stationId, ct);
                    Assert.Equal("Postazione 1", preservedStation.DisplayName);
                    Assert.Empty(await db.CatalogItems.AsNoTracking().ToListAsync(ct));
                    Assert.Empty(await db.MediaFiles.AsNoTracking().ToListAsync(ct));
                    return 0;
                });
            }

            SqliteConnection.ClearAllPools();

            var backupFile = Assert.Single(Directory.GetFiles(backupDir, "pre-migration-*.db"));
            Assert.StartsWith($"pre-migration-{PreviousMigrationId}-", Path.GetFileName(backupFile), StringComparison.Ordinal);
            Assert.Equal(["ok"], await SqliteTestHelpers.ScalarListAsync(backupFile, "PRAGMA integrity_check"));

            var backupTables = await SqliteTestHelpers.ScalarListAsync(backupFile, "SELECT name FROM sqlite_master WHERE type = 'table'");
            Assert.DoesNotContain("CatalogItems", backupTables);
            Assert.DoesNotContain("MediaFiles", backupTables);

            var applied = await SqliteTestHelpers.ScalarListAsync(dbFile, "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId");
            Assert.Contains(PreviousMigrationId, applied);
            Assert.Contains(CatalogMigrationId, applied);

            var tables = await SqliteTestHelpers.ScalarListAsync(dbFile, "SELECT name FROM sqlite_master WHERE type = 'table'");
            Assert.Contains("MediaFiles", tables);
            Assert.Contains("CatalogItems", tables);
            Assert.Contains("CatalogAssignments", tables);
            Assert.Contains("StationInstalledItems", tables);

            var mediaShaIndex = await SqliteTestHelpers.ScalarListAsync(dbFile, "SELECT name FROM pragma_index_info('IX_MediaFiles_Sha256')");
            Assert.Equal(["Sha256"], mediaShaIndex);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    [Fact]
    [Trait("Req", "PN-10")]
    [Trait("Req", "FE-11")]
    [Trait("Req", "SC-13")]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-06")]
    public async Task UploadMedia_EnforcesAuthCsrfLimitsAndMagicByteExtension()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var staff = await PanelAuthTestHost.SeedOperatorAsync(factory, "Staff", "654321", OperatorRole.Operator);
        var pc1 = await FakeAgent.EnrollAsync(factory, 1);

        var (adminHttp, adminCsrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _adminHttp = adminHttp;
        var (staffHttp, staffCsrf, _) = await FakePanelClient.LoginAsync(factory, staff.Id, "654321");
        using var _staffHttp = staffHttp;
        using var anonHttp = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);
        using var agentHttp = CreateAgentClient(factory, pc1.Token);
        var ct = TestContext.Current.CancellationToken;

        var validPng = TestImageFactory.CreatePng(200, 200);

        // 1. Anonimo e agente -> 401
        using (var res = await UploadRawAsync(anonHttp, csrf: null, validPng, "a.png", "image/png", ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        using (var res = await UploadRawAsync(agentHttp, csrf: null, validPng, "a.png", "image/png", ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        // 2. Operator non-Admin -> 403; Admin senza CSRF -> 403
        using (var res = await UploadRawAsync(staffHttp, staffCsrf, validPng, "a.png", "image/png", ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        using (var res = await UploadRawAsync(adminHttp, csrf: null, validPng, "a.png", "image/png", ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        // 3. Dimensioni > 4096x4096, file vuoto, GIF, HTML, PNG troncato -> 400
        var invalidPayloads = new (byte[] Bytes, string FileName, string Mime)[]
        {
            (TestImageFactory.CreatePng(4097, 100), "wide.png", "image/png"),
            (TestImageFactory.CreatePng(100, 4097), "tall.png", "image/png"),
            ([], "empty.png", "image/png"),
            (Encoding.ASCII.GetBytes("GIF89a\x01\x00\x01\x00\x00\x00\x00;"), "anim.png", "image/png"),
            (Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>"), "xss.png", "image/png"),
            ([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00], "trunc.png", "image/png"),
        };

        foreach (var (bytes, fileName, mime) in invalidPayloads)
        {
            using var res = await UploadRawAsync(adminHttp, adminCsrf, bytes, fileName, mime, ct);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // 4. JPEG reale caricato con nome "spoofed.png" e Content-Type "image/png":
        // il server deve rilevare image/jpeg dai magic byte e salvare <sha256>.jpg.
        var jpegBytes = TestImageFactory.CreateJpeg(800, 600);
        string jpegSha;
        using (var res = await UploadRawAsync(adminHttp, adminCsrf, jpegBytes, "spoofed.png", "image/png", ct))
        {
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            jpegSha = doc.RootElement.GetProperty("sha256").GetString()!;
            Assert.Equal("image/jpeg", doc.RootElement.GetProperty("contentType").GetString());
            Assert.Equal(800, doc.RootElement.GetProperty("width").GetInt32());
            Assert.Equal(600, doc.RootElement.GetProperty("height").GetInt32());
        }

        var mediaDir = Path.Combine(factory.DataDirectory, "media");
        Assert.True(File.Exists(Path.Combine(mediaDir, $"{jpegSha}.jpg")));
        Assert.False(File.Exists(Path.Combine(mediaDir, $"{jpegSha}.png")));

        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.Contains(audits, a => a.Action == AuditActions.MediaUploaded && a.ActorId == admin.Id);
    }

    [Fact]
    [Trait("Req", "FE-11")]
    [Trait("Req", "SC-13")]
    [Trait("Req", "PN-10")]
    public async Task MediaServing_EnforcesAuthHeadersTraversalAndAgentIsolationOnCoverLogoAndDelete()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var staff = await PanelAuthTestHost.SeedOperatorAsync(factory, "Staff", "654321", OperatorRole.Operator);
        var pc1 = await FakeAgent.EnrollAsync(factory, 1);
        var pc2 = await FakeAgent.EnrollAsync(factory, 2);

        var (adminHttp, adminCsrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _adminHttp = adminHttp;
        var (staffHttp, _, _) = await FakePanelClient.LoginAsync(factory, staff.Id, "654321");
        using var _staffHttp = staffHttp;
        using var anonHttp = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);
        using var pc1Http = CreateAgentClient(factory, pc1.Token);
        using var pc2Http = CreateAgentClient(factory, pc2.Token);
        var ct = TestContext.Current.CancellationToken;

        var coverBytes = TestImageFactory.CreatePng(600, 900);
        var logoBytes = TestImageFactory.CreateWebpVp8X(256, 256);

        var (coverId, coverSha) = await UploadAndReadAsync(adminHttp, adminCsrf, coverBytes, "cover.png", "image/png", ct);
        var (logoId, logoSha) = await UploadAndReadAsync(adminHttp, adminCsrf, logoBytes, "logo.webp", "image/webp", ct);

        // Anonimo e agente non accedono a /api/media/{sha}
        using (var res = await anonHttp.GetAsync($"/api/media/{coverSha}", ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        using (var res = await pc1Http.GetAsync($"/api/media/{coverSha}", ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        // Operator non-admin puo' leggere /api/media/{sha}
        using (var res = await staffHttp.GetAsync($"/api/media/{coverSha}", ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            AssertMediaSecurityHeaders(res, coverSha);
        }

        // Prima dell'assegnazione al catalogo, PC 1 riceve 404 su /agent/media/{sha}
        using (var res = await pc1Http.GetAsync($"{AgentProtocol.MediaPathPrefix}/{coverSha}", ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }

        // Crea voce con cover e logo assegnata solo a PC 1
        var itemId = await CreateCatalogItemAsync(adminHttp, adminCsrf, "Counter-Strike 2", Cs2Matchers, [pc1.StationId], coverId, logoId, ct);

        // PC 1 scarica sia cover che logo con header sicuri e supporto ETag 304
        using (var res = await pc1Http.GetAsync($"{AgentProtocol.MediaPathPrefix}/{logoSha}", ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("image/webp", res.Content.Headers.ContentType?.MediaType);
            AssertMediaSecurityHeaders(res, logoSha);
            Assert.Equal(logoBytes, await res.Content.ReadAsByteArrayAsync(ct));
        }

        using (var req304 = new HttpRequestMessage(HttpMethod.Get, $"{AgentProtocol.MediaPathPrefix}/{logoSha}"))
        {
            req304.Headers.IfNoneMatch.Add(new EntityTagHeaderValue($"\"{logoSha}\""));
            using var res = await pc1Http.SendAsync(req304, ct);
            Assert.Equal(HttpStatusCode.NotModified, res.StatusCode);
            AssertMediaSecurityHeaders(res, logoSha);
        }

        // PC 2 (non assegnato) riceve 404 sia su cover che su logo
        using (var res = await pc2Http.GetAsync($"{AgentProtocol.MediaPathPrefix}/{coverSha}", ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }

        using (var res = await pc2Http.GetAsync($"{AgentProtocol.MediaPathPrefix}/{logoSha}", ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }

        // Path traversal, backslash, lunghezza != 64, non-hex su /api/media e /agent/media -> 400 o 404
        var badSegments = new[]
        {
            "../../db/underdome.db",
            "%2e%2e%2fdb%2funderdome.db",
            "%2e%2e%5cdb%5cunderdome.db",
            coverSha[..63],
            coverSha + "a",
            new string('g', 64),
            coverSha.ToUpperInvariant(),
        };

        foreach (var bad in badSegments)
        {
            using (var resPanel = await staffHttp.GetAsync($"/api/media/{bad}", ct))
            {
                Assert.True(
                    resPanel.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound,
                    $"Atteso 400/404 su /api/media/{bad}, ricevuto {resPanel.StatusCode}");
            }

            using (var resAgent = await pc1Http.GetAsync($"{AgentProtocol.MediaPathPrefix}/{bad}", ct))
            {
                Assert.True(
                    resAgent.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound,
                    $"Atteso 400/404 su /agent/media/{bad}, ricevuto {resAgent.StatusCode}");
            }
        }

        // Dopo soft-delete della voce di PC 1, anche /agent/media restituisce 404 per PC 1
        using (var delReq = SendWithCsrf(HttpMethod.Delete, $"/api/catalog/{itemId}", adminCsrf))
        using (var delRes = await adminHttp.SendAsync(delReq, ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, delRes.StatusCode);
        }

        using (var res = await pc1Http.GetAsync($"{AgentProtocol.MediaPathPrefix}/{coverSha}", ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }

        using (var res = await pc1Http.GetAsync($"{AgentProtocol.MediaPathPrefix}/{logoSha}", ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "FE-09")]
    [Trait("Req", "SC-13")]
    public async Task AgentCatalog_UsesOnlyClaimStationIdAndIgnoresQueryTampering()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var pc1 = await FakeAgent.EnrollAsync(factory, 1);
        var pc2 = await FakeAgent.EnrollAsync(factory, 2);

        var (adminHttp, adminCsrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _adminHttp = adminHttp;
        using var pc2Http = CreateAgentClient(factory, pc2.Token);
        using var invalidBearerHttp = CreateAgentClient(factory, "invalid-token-value");
        var ct = TestContext.Current.CancellationToken;

        var item1 = await CreateCatalogItemAsync(adminHttp, adminCsrf, "Only PC1", Cs2Matchers, [pc1.StationId], null, null, ct);
        var item2 = await CreateCatalogItemAsync(adminHttp, adminCsrf, "Only PC2", DotaMatchers, [pc2.StationId], null, null, ct);

        using (var res = await invalidBearerHttp.GetAsync(AgentProtocol.CatalogPath, ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        // Anche passando ?stationId=<pc1> con token di PC 2, il server restituisce solo il catalogo di PC 2
        using (var res = await pc2Http.GetAsync($"{AgentProtocol.CatalogPath}?stationId={pc1.StationId}", ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Contains("no-store", res.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            var catalog = await res.Content.ReadFromJsonAsync<AgentCatalogResponse>(WebJson, ct);
            Assert.NotNull(catalog);
            var onlyItem = Assert.Single(catalog.Items);
            Assert.Equal(item2, onlyItem.Id);
            Assert.NotEqual(item1, onlyItem.Id);
        }
    }

    [Fact]
    [Trait("Req", "PN-10")]
    [Trait("Req", "FE-09")]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-06")]
    public async Task AllCatalogMutations_EnforceAuthCsrfAndNotifyAgentAndPanel()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(
            time,
            extraSettings: new Dictionary<string, string?> { ["Agents:HubClientTimeoutSeconds"] = "3600" });

        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var staff = await PanelAuthTestHost.SeedOperatorAsync(factory, "Staff", "654321", OperatorRole.Operator);
        var pc1 = await FakeAgent.EnrollAsync(factory, 1);

        var (adminHttp, adminCsrf, cookieHeader) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _adminHttp = adminHttp;
        var (staffHttp, staffCsrf, _) = await FakePanelClient.LoginAsync(factory, staff.Id, "654321");
        using var _staffHttp = staffHttp;
        using var anonHttp = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);

        await using var panelHub = await FakePanelClient.ConnectAsync(factory, cookieHeader);
        await using var agent = await FakeAgent.ConnectAsync(factory, pc1.Token);
        await agent.HelloAsync();
        var ct = TestContext.Current.CancellationToken;

        // 1. Create -> v1
        var item1 = await CreateCatalogItemAsync(adminHttp, adminCsrf, "CS2", Cs2Matchers, [pc1.StationId], null, null, ct);
        Assert.Equal(1L, await WaitForValueAsync(() => agent.CatalogVersions.TryDequeue(out var v) ? v : (long?)null, ct));
        Assert.Equal(1L, await WaitForValueAsync(() => panelHub.CatalogUpdates.TryDequeue(out var v) ? v : (long?)null, ct));

        // 2. Verifica 401 anonimo, 403 Operator, 403 senza CSRF su PUT, PUT /order, PUT /stations, DELETE
        var mutationChecks = new (HttpMethod Method, string Url, object? Body)[]
        {
            (HttpMethod.Put, $"/api/catalog/{item1}", new { name = "X", kind = "Game", launcher = "Steam", launchCommand = "steam://rungameid/730", executableMatchers = Cs2Matchers }),
            (HttpMethod.Put, "/api/catalog/order", new { orderedIds = new[] { item1 } }),
            (HttpMethod.Put, $"/api/catalog/{item1}/stations", new { stationIds = new[] { pc1.StationId } }),
            (HttpMethod.Delete, $"/api/catalog/{item1}", null),
        };

        foreach (var (method, url, body) in mutationChecks)
        {
            using (var reqAnon = CreateJsonRequest(method, url, body))
            using (var resAnon = await anonHttp.SendAsync(reqAnon, ct))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, resAnon.StatusCode);
            }

            using (var reqStaff = SendWithCsrf(method, url, staffCsrf, body))
            using (var resStaff = await staffHttp.SendAsync(reqStaff, ct))
            {
                Assert.Equal(HttpStatusCode.Forbidden, resStaff.StatusCode);
            }

            using (var reqNoCsrf = CreateJsonRequest(method, url, body))
            using (var resNoCsrf = await adminHttp.SendAsync(reqNoCsrf, ct))
            {
                Assert.Equal(HttpStatusCode.Forbidden, resNoCsrf.StatusCode);
            }
        }

        // 3. Update -> v2 + notifiche
        using (var req = SendWithCsrf(HttpMethod.Put, $"/api/catalog/{item1}", adminCsrf, new
        {
            name = "Counter-Strike 2",
            kind = "Game",
            launcher = "Steam",
            launchCommand = "steam://rungameid/730",
            executableMatchers = Cs2Matchers,
        }))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        Assert.Equal(2L, await WaitForValueAsync(() => agent.CatalogVersions.TryDequeue(out var v) ? v : (long?)null, ct));
        Assert.Equal(2L, await WaitForValueAsync(() => panelHub.CatalogUpdates.TryDequeue(out var v) ? v : (long?)null, ct));

        // 4. Reorder -> v3 + notifiche
        using (var req = SendWithCsrf(HttpMethod.Put, "/api/catalog/order", adminCsrf, new { orderedIds = new[] { item1 } }))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        Assert.Equal(3L, await WaitForValueAsync(() => agent.CatalogVersions.TryDequeue(out var v) ? v : (long?)null, ct));
        Assert.Equal(3L, await WaitForValueAsync(() => panelHub.CatalogUpdates.TryDequeue(out var v) ? v : (long?)null, ct));

        // 5. SetAssignments -> v4 + notifiche
        using (var req = SendWithCsrf(HttpMethod.Put, $"/api/catalog/{item1}/stations", adminCsrf, new { stationIds = Array.Empty<Guid>() }))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        Assert.Equal(4L, await WaitForValueAsync(() => agent.CatalogVersions.TryDequeue(out var v) ? v : (long?)null, ct));
        Assert.Equal(4L, await WaitForValueAsync(() => panelHub.CatalogUpdates.TryDequeue(out var v) ? v : (long?)null, ct));

        // 6. Soft-delete -> v5 + notifiche
        using (var req = SendWithCsrf(HttpMethod.Delete, $"/api/catalog/{item1}", adminCsrf))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        }

        Assert.Equal(5L, await WaitForValueAsync(() => agent.CatalogVersions.TryDequeue(out var v) ? v : (long?)null, ct));
        Assert.Equal(5L, await WaitForValueAsync(() => panelHub.CatalogUpdates.TryDequeue(out var v) ? v : (long?)null, ct));

        // 7. Operazioni su voce gia' soft-deleted -> 404
        using (var req = SendWithCsrf(HttpMethod.Delete, $"/api/catalog/{item1}", adminCsrf))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }

        using (var req = SendWithCsrf(HttpMethod.Put, $"/api/catalog/{item1}/stations", adminCsrf, new { stationIds = new[] { pc1.StationId } }))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "AG-07")]
    [Trait("Req", "AG-09")]
    [Trait("Req", "TR-03")]
    [Trait("Req", "SC-03")]
    [Trait("Req", "PN-10")]
    public async Task CatalogValidation_RejectsControlCharsDangerousCommandsAndInvalidReferences()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (adminHttp, adminCsrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _adminHttp = adminHttp;
        var ct = TestContext.Current.CancellationToken;

        foreach (var badCmd in new[]
        {
            "C:\\Games\\game.exe\r\ncalc.exe",
            "C:\\Games\\game.exe\0.txt",
            "data:text/html,<script>alert(1)</script>",
            "pwsh.exe",
            "C:\\Windows\\System32\\rundll32.exe",
            "steam://",
            "steam://rungameid/730 --extra",
            "C:\\Games\\game.exe;whoami",
            "C:\\Games\\game.exe&whoami",
        })
        {
            Assert.False(CatalogService.IsValidLaunchCommand(badCmd, out _), $"Atteso rifiuto per '{badCmd}'");
        }

        // Crea App valida, poi tenta PUT per convertirla in Game senza matcher -> 400
        Guid appId;
        using (var req = SendWithCsrf(HttpMethod.Post, "/api/catalog", adminCsrf, new
        {
            name = "Discord",
            kind = "App",
            launcher = "None",
            launchCommand = "C:\\Apps\\Discord.exe",
        }))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            appId = doc.RootElement.GetProperty("id").GetGuid();
        }

        using (var req = SendWithCsrf(HttpMethod.Put, $"/api/catalog/{appId}", adminCsrf, new
        {
            name = "Discord Game",
            kind = "Game",
            launcher = "None",
            launchCommand = "C:\\Apps\\Discord.exe",
            executableMatchers = Array.Empty<string>(),
        }))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Media inesistente -> 400
        using (var req = SendWithCsrf(HttpMethod.Post, "/api/catalog", adminCsrf, new
        {
            name = "Bad Media",
            kind = "App",
            launcher = "None",
            launchCommand = "C:\\Apps\\App.exe",
            coverMediaId = Guid.NewGuid(),
        }))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Postazione inesistente -> 400
        using (var req = SendWithCsrf(HttpMethod.Post, "/api/catalog", adminCsrf, new
        {
            name = "Bad Station",
            kind = "App",
            launcher = "None",
            launchCommand = "C:\\Apps\\App.exe",
            stationIds = new[] { Guid.NewGuid() },
        }))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Piu' di 10 matcher -> 400
        var elevenMatchers = Enumerable.Range(1, 11).Select(i => $"game{i}.exe").ToArray();
        using (var req = SendWithCsrf(HttpMethod.Post, "/api/catalog", adminCsrf, new
        {
            name = "Too Many Matchers",
            kind = "Game",
            launcher = "Steam",
            launchCommand = "steam://rungameid/730",
            executableMatchers = elevenMatchers,
        }))
        using (var res = await adminHttp.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "FE-10")]
    [Trait("Req", "SC-13")]
    public async Task ReportInstalled_IsIdempotentAndUpdatesInstalledCountAcrossStations()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(
            time,
            extraSettings: new Dictionary<string, string?> { ["Agents:HubClientTimeoutSeconds"] = "3600" });

        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (adminHttp, adminCsrf, cookieHeader) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _adminHttp = adminHttp;
        await using var panelHub = await FakePanelClient.ConnectAsync(factory, cookieHeader);

        var pc1 = await FakeAgent.EnrollAsync(factory, 1);
        var pc2 = await FakeAgent.EnrollAsync(factory, 2);
        await using var agent1 = await FakeAgent.ConnectAsync(factory, pc1.Token);
        await using var agent2 = await FakeAgent.ConnectAsync(factory, pc2.Token);
        await agent1.HelloAsync();
        await agent2.HelloAsync();
        var ct = TestContext.Current.CancellationToken;

        var item1 = await CreateCatalogItemAsync(adminHttp, adminCsrf, "CS2", Cs2Matchers, [pc1.StationId, pc2.StationId], null, null, ct);
        var item2 = await CreateCatalogItemAsync(adminHttp, adminCsrf, "Dota 2", DotaMatchers, [pc1.StationId, pc2.StationId], null, null, ct);

        // Drena le 2 notifiche di creazione
        _ = await WaitForValueAsync(() => panelHub.CatalogUpdates.TryDequeue(out var v) ? v : (long?)null, ct);
        _ = await WaitForValueAsync(() => panelHub.CatalogUpdates.TryDequeue(out var v) ? v : (long?)null, ct);

        // 1. PC 1 riporta item1=true, item2=false
        await agent1.Connection.InvokeAsync(
            AgentProtocol.ServerMethods.ReportInstalled,
            new InstalledItems([new InstalledItem(item1, true), new InstalledItem(item2, false)]),
            ct);
        _ = await WaitForValueAsync(() => panelHub.CatalogUpdates.TryDequeue(out var v) ? v : (long?)null, ct);

        var firstCheckedAt = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.StationInstalledItems.AsNoTracking()
                .SingleAsync(r => r.StationId == pc1.StationId && r.CatalogItemId == item1, ct));

        // 2. Re-invio identico da PC 1 dopo 5 secondi -> idempotente, aggiorna CheckedAt
        time.Advance(TimeSpan.FromSeconds(5));
        await agent1.Connection.InvokeAsync(
            AgentProtocol.ServerMethods.ReportInstalled,
            new InstalledItems([new InstalledItem(item1, true), new InstalledItem(item2, false)]),
            ct);

        var secondCheckedAt = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.StationInstalledItems.AsNoTracking()
                .SingleAsync(r => r.StationId == pc1.StationId && r.CatalogItemId == item1, ct));
        Assert.True(secondCheckedAt.CheckedAt > firstCheckedAt.CheckedAt);

        // 3. PC 2 riporta item1=true, item2=true -> InstalledCount = (2, 1)
        await agent2.Connection.InvokeAsync(
            AgentProtocol.ServerMethods.ReportInstalled,
            new InstalledItems([new InstalledItem(item1, true), new InstalledItem(item2, true)]),
            ct);
        _ = await WaitForValueAsync(() => panelHub.CatalogUpdates.TryDequeue(out var v) ? v : (long?)null, ct);

        Assert.Equal((2, 1), await GetInstalledCountsAsync(adminHttp, item1, item2, ct));

        // 4. PC 1 disinstalla item1 -> InstalledCount = (1, 1) senza toccare PC 2
        await agent1.Connection.InvokeAsync(
            AgentProtocol.ServerMethods.ReportInstalled,
            new InstalledItems([new InstalledItem(item1, false)]),
            ct);
        _ = await WaitForValueAsync(() => panelHub.CatalogUpdates.TryDequeue(out var v) ? v : (long?)null, ct);

        Assert.Equal((1, 1), await GetInstalledCountsAsync(adminHttp, item1, item2, ct));
    }

    private static HttpClient CreateAgentClient(UnderdomeServerFactory factory, string token)
    {
        var client = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<HttpResponseMessage> UploadRawAsync(
        HttpClient http,
        string? csrf,
        byte[] content,
        string fileName,
        string mediaType,
        CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(content);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        form.Add(fileContent, "file", fileName);

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/media") { Content = form };
        if (csrf is not null)
        {
            req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
        }

        return await http.SendAsync(req, ct);
    }

    private static async Task<(Guid Id, string Sha256)> UploadAndReadAsync(
        HttpClient http,
        string csrf,
        byte[] content,
        string fileName,
        string mediaType,
        CancellationToken ct)
    {
        using var res = await UploadRawAsync(http, csrf, content, fileName, mediaType, ct);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return (
            doc.RootElement.GetProperty("id").GetGuid(),
            doc.RootElement.GetProperty("sha256").GetString()!);
    }

    private static async Task<Guid> CreateCatalogItemAsync(
        HttpClient http,
        string csrf,
        string name,
        string[] matchers,
        Guid[] stationIds,
        Guid? coverMediaId,
        Guid? logoMediaId,
        CancellationToken ct)
    {
        using var req = SendWithCsrf(HttpMethod.Post, "/api/catalog", csrf, new
        {
            name,
            kind = "Game",
            launcher = "Steam",
            launchCommand = "steam://rungameid/730",
            executableMatchers = matchers,
            coverMediaId,
            logoMediaId,
            stationIds,
        });
        using var res = await http.SendAsync(req, ct);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return doc.RootElement.GetProperty("id").GetGuid();
    }

    private static HttpRequestMessage CreateJsonRequest(HttpMethod method, string url, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            req.Content = JsonContent.Create(body, options: WebJson);
        }

        return req;
    }

    private static HttpRequestMessage SendWithCsrf(HttpMethod method, string url, string csrf, object? body = null)
    {
        var req = CreateJsonRequest(method, url, body);
        req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
        return req;
    }

    private static void AssertMediaSecurityHeaders(HttpResponseMessage res, string sha256)
    {
        Assert.Equal("nosniff", Assert.Single(res.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("default-src 'none'", Assert.Single(res.Headers.GetValues("Content-Security-Policy")));
        Assert.Contains("immutable", res.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal($"\"{sha256}\"", res.Headers.ETag?.Tag);
    }

    private static async Task<(int Count1, int Count2)> GetInstalledCountsAsync(
        HttpClient http,
        Guid item1,
        Guid item2,
        CancellationToken ct)
    {
        using var res = await http.GetAsync("/api/catalog", ct);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var items = doc.RootElement.GetProperty("items").EnumerateArray().ToList();
        var c1 = items.Single(e => e.GetProperty("id").GetGuid() == item1).GetProperty("installedCount").GetInt32();
        var c2 = items.Single(e => e.GetProperty("id").GetGuid() == item2).GetProperty("installedCount").GetInt32();
        return (c1, c2);
    }

    private static async Task<T> WaitForValueAsync<T>(Func<T?> poll, CancellationToken ct)
        where T : struct
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (poll() is { } value)
            {
                return value;
            }

            await Task.Delay(25, ct);
        }

        throw new TimeoutException("Notifica SignalR attesa non ricevuta entro 5 secondi.");
    }
}
