using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Domain.Stations;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: PN-05, NF-06 - GET /api/alerts e POST /api/alerts/{id}/ack con audit e notifica AlertAcknowledged su /hubs/panel (criterio 7).
public sealed class AlertsApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "PN-05")]
    [Trait("Req", "NF-06")]
    public async Task AcknowledgeAlert_RemovesFromOpenList_SavesOperatorAndAudit_AndNotifiesHub()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "AlertOp", "123456", OperatorRole.Operator);
        var (http, csrf, cookie) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;
        await using var panel = await FakePanelClient.ConnectAsync(factory, cookie);

        var stationId = await PanelAuthTestHost.WithDbAsync(factory, db => db.Stations.Where(s => s.Number == 3).Select(s => s.Id).SingleAsync(Ct));

        Guid alertId;
        using (var scope = factory.Services.CreateScope())
        {
            var writer = scope.ServiceProvider.GetRequiredService<IAlertWriter>();
            alertId = await writer.RaiseAsync(AlertType.StaffCall, stationId: stationId, details: new { stationNumber = 3 }, cancellationToken: Ct);
        }

        // 1. GET /api/alerts?open=true contiene l'avviso.
        var openBefore = await http.GetFromJsonAsync<List<AlertView>>("/api/alerts?open=true", Ct);
        Assert.NotNull(openBefore);
        var created = Assert.Single(openBefore, a => a.Id == alertId);
        Assert.Equal(3, created.StationNumber);
        Assert.Null(created.AcknowledgedAt);

        // 2. POST /api/alerts/{id}/ack chiude l'avviso.
        clock.Advance(TimeSpan.FromSeconds(10));
        using (var ackRes = await http.SendAsync(FakePanelClient.PostWithCsrf($"/api/alerts/{alertId:D}/ack", csrf), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, ackRes.StatusCode);
        }

        // 3. Idempotente alla seconda chiamata.
        using (var ackRes2 = await http.SendAsync(FakePanelClient.PostWithCsrf($"/api/alerts/{alertId:D}/ack", csrf), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, ackRes2.StatusCode);
        }

        // 4. Rimosso dagli aperti, presente con ?open=false.
        var openAfter = await http.GetFromJsonAsync<List<AlertView>>("/api/alerts?open=true", Ct);
        Assert.NotNull(openAfter);
        Assert.DoesNotContain(openAfter, a => a.Id == alertId);

        var allAfter = await http.GetFromJsonAsync<List<AlertView>>("/api/alerts?open=false", Ct);
        Assert.NotNull(allAfter);
        var acked = Assert.Single(allAfter, a => a.Id == alertId);
        Assert.Equal(op.Id, acked.AcknowledgedBy);
        Assert.NotNull(acked.AcknowledgedAt);

        // 5. Evento AlertAcknowledged su /hubs/panel.
        var hubEvent = await FakePanelClient.WaitForAsync(panel.AlertsAcknowledged, e => e.AlertId == alertId);
        Assert.Equal(op.Id, hubEvent.AcknowledgedBy);

        // 6. Audit AlertAcknowledged scritto una sola volta con Actor.Operator(op.Id).
        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        var ackAudit = Assert.Single(audits, a => a.Action == AuditActions.AlertAcknowledged && a.TargetId == alertId.ToString());
        Assert.Equal(ActorType.Operator, ackAudit.ActorType);
        Assert.Equal(op.Id, ackAudit.ActorId);
    }
}
