using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Agents;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: SC-13, NF-06 - Admin crea codice di registrazione e revoca token chiudendo immediatamente la connessione /hubs/agent (criterio 8).
public sealed class AgentAdminApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-06")]
    public async Task RevokeToken_ClearsTokenHashAndImmediatelyClosesActiveAgentConnection()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock);

        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "AdminSec", "987654", OperatorRole.Admin);
        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "987654");
        using var _ = http;

        var stationId = await PanelAuthTestHost.WithDbAsync(factory, db => db.Stations.Where(s => s.Number == 4).Select(s => s.Id).SingleAsync(Ct));

        // 1. Admin crea codice di registrazione via REST.
        string enrollmentCode;
        using (var enrollRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{stationId:D}/enrollment-code", csrf),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, enrollRes.StatusCode);
            Assert.Contains("no-store", enrollRes.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            using var doc = await JsonDocument.ParseAsync(await enrollRes.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
            Assert.Equal(4, doc.RootElement.GetProperty("stationNumber").GetInt32());
            enrollmentCode = doc.RootElement.GetProperty("code").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(enrollmentCode));
        }

        // 2. L'agente usa il codice per registrarsi e si connette a /hubs/agent.
        var (enrollStatus, enrollBody, _) = await FakeAgent.PostEnrollAsync(
            factory,
            new EnrollRequest(enrollmentCode, FakeAgent.DefaultMac, "test-1.0"));
        Assert.Equal(StatusCodes.Status200OK, enrollStatus);
        var enrolled = JsonSerializer.Deserialize<EnrollResponse>(enrollBody, JsonDefaults.Options)!;
        Assert.Equal(stationId, enrolled.StationId);

        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();

        // 3. Admin chiama POST /api/stations/{id}/revoke-token -> 204, hash rimosso in DB, connessione agente chiusa subito.
        using (var revokeRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{stationId:D}/revoke-token", csrf),
            Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, revokeRes.StatusCode);
        }

        var tokenHashAfter = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Stations.AsNoTracking().Where(s => s.Id == stationId).Select(s => s.AgentTokenHash).SingleAsync(Ct));
        Assert.Null(tokenHashAfter);

        // Connessione chiusa immediatamente (ben prima del ciclo di 30 s di AgentConnectionRevalidator).
        var completed = await Task.WhenAny(agent.Closed, Task.Delay(TimeSpan.FromSeconds(5), Ct));
        Assert.Same(agent.Closed, completed);
    }
}
