using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Agents;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Panel;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Agents;

// Req: FE-09, FE-10, PN-10, SC-13 - sync CatalogChanged/CatalogUpdated e AgentHub.ReportInstalled (piano 019, criteri 2 e 7).
public sealed class CatalogSyncAndInstalledTests
{
    private static readonly string[] FortniteMatchers = ["FortniteClient-Win64-Shipping.exe"];
    [Fact]
    [Trait("Req", "FE-09")]
    [Trait("Req", "PN-10")]
    public async Task CreateCatalogItem_NotifiesConnectedAgentAndPanel()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(
            time,
            extraSettings: new Dictionary<string, string?> { ["Agents:HubClientTimeoutSeconds"] = "3600" });

        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (panelHttp, csrf, cookieHeader) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _panelHttp = panelHttp;
        await using var panelHub = await FakePanelClient.ConnectAsync(factory, cookieHeader);

        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();
        var ct = TestContext.Current.CancellationToken;

        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/catalog")
        {
            Content = JsonContent.Create(new
            {
                name = "Fortnite",
                kind = "Game",
                launcher = "Epic",
                launchCommand = "com.epicgames.launcher://apps/Fortnite?action=launch",
                executableMatchers = FortniteMatchers,
                stationIds = new[] { enrolled.StationId },
            }),
        })
        {
            req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var res = await panelHttp.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        }

        // Agente riceve CatalogChanged(1) e pannello riceve CatalogUpdated(1)
        var agentVersion = await WaitForValueAsync(() => agent.CatalogVersions.TryDequeue(out var v) ? v : (long?)null, ct);
        var panelVersion = await WaitForValueAsync(() => panelHub.CatalogUpdates.TryDequeue(out var v) ? v : (long?)null, ct);

        Assert.Equal(1L, agentVersion);
        Assert.Equal(1L, panelVersion);
    }

    [Fact]
    [Trait("Req", "FE-10")]
    [Trait("Req", "SC-13")]
    public async Task ReportInstalled_RequiresHello_PersistsAndUpdatesInstalledCount()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(
            time,
            extraSettings: new Dictionary<string, string?> { ["Agents:HubClientTimeoutSeconds"] = "3600" });

        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (panelHttp, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _panelHttp = panelHttp;
        var ct = TestContext.Current.CancellationToken;

        var enrolled = await FakeAgent.EnrollAsync(factory, 1);

        // Crea 2 voci assegnate a PC 1 + 1 voce NON assegnata a PC 1
        var item1 = await CreateItemAsync(panelHttp, csrf, "Game 1", "steam://rungameid/1", ["g1.exe"], [enrolled.StationId], ct);
        var item2 = await CreateItemAsync(panelHttp, csrf, "Game 2", "steam://rungameid/2", ["g2.exe"], [enrolled.StationId], ct);
        var unassignedItem = await CreateItemAsync(panelHttp, csrf, "Game 3 Unassigned", "steam://rungameid/3", ["g3.exe"], [], ct);

        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);

        // 1. Prima di Hello -> hello-required
        var beforeHello = await Assert.ThrowsAsync<HubException>(() => agent.Connection.InvokeAsync(
            AgentProtocol.ServerMethods.ReportInstalled,
            new InstalledItems([new InstalledItem(item1, true)]),
            ct));
        Assert.Contains(AgentProtocol.Errors.HelloRequired, beforeHello.Message, StringComparison.Ordinal);

        // 2. Dopo Hello -> > 500 voci -> batch-too-large
        await agent.HelloAsync();
        var tooMany = Enumerable.Range(0, 501).Select(_ => new InstalledItem(Guid.NewGuid(), true)).ToList();
        var batchErr = await Assert.ThrowsAsync<HubException>(() => agent.Connection.InvokeAsync(
            AgentProtocol.ServerMethods.ReportInstalled,
            new InstalledItems(tooMany),
            ct));
        Assert.Contains(AgentProtocol.Errors.BatchTooLarge, batchErr.Message, StringComparison.Ordinal);

        // 3. Report con 2 voci assegnate (true/false) + 1 voce non assegnata + 1 voce inesistente (entrambe ignorate)
        var nonExistent = Guid.NewGuid();
        await agent.Connection.InvokeAsync(
            AgentProtocol.ServerMethods.ReportInstalled,
            new InstalledItems([
                new InstalledItem(item1, true),
                new InstalledItem(item2, false),
                new InstalledItem(unassignedItem, true),
                new InstalledItem(nonExistent, true),
            ]),
            ct);

        var rows = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.StationInstalledItems.AsNoTracking()
                .Where(r => r.StationId == enrolled.StationId)
                .ToListAsync(ct));
        Assert.Equal(2, rows.Count);
        Assert.True(rows.Single(r => r.CatalogItemId == item1).IsInstalled);
        Assert.False(rows.Single(r => r.CatalogItemId == item2).IsInstalled);
        Assert.DoesNotContain(rows, r => r.CatalogItemId == unassignedItem);
        Assert.DoesNotContain(rows, r => r.CatalogItemId == nonExistent);

        // 4. Visibile come InstalledCount in GET /api/catalog (la voce non assegnata resta a 0)
        using var getRes = await panelHttp.GetAsync("/api/catalog", ct);
        Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);
        using var doc = await JsonDocument.ParseAsync(await getRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var itemsJson = doc.RootElement.GetProperty("items");
        var count1 = itemsJson.EnumerateArray().Single(e => e.GetProperty("id").GetGuid() == item1).GetProperty("installedCount").GetInt32();
        var count2 = itemsJson.EnumerateArray().Single(e => e.GetProperty("id").GetGuid() == item2).GetProperty("installedCount").GetInt32();
        var countUnassigned = itemsJson.EnumerateArray().Single(e => e.GetProperty("id").GetGuid() == unassignedItem).GetProperty("installedCount").GetInt32();
        Assert.Equal(1, count1);
        Assert.Equal(0, count2);
        Assert.Equal(0, countUnassigned);
    }

    private static async Task<Guid> CreateItemAsync(
        HttpClient panelHttp,
        string csrf,
        string name,
        string launchCommand,
        string[] matchers,
        Guid[] stationIds,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/catalog")
        {
            Content = JsonContent.Create(new
            {
                name,
                kind = "Game",
                launcher = "Steam",
                launchCommand,
                executableMatchers = matchers,
                stationIds,
            }),
        };
        req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
        using var res = await panelHttp.SendAsync(req, ct);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return doc.RootElement.GetProperty("id").GetGuid();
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
