using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Commands;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: SC-06, SC-10, AG-03, D-22, NF-06, PN-05 - piano 076, par. 5.2: POST /api/stations/{id}/commands con
// type = "RetryCleanup" e payload facoltativo { "skipRedirectionCheck": bool }.
public sealed class PanelRetryCleanupSkipApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Host : IAsyncDisposable
    {
        public required UnderdomeServerFactory Factory { get; init; }

        public required HttpClient Http { get; init; }

        public required string Csrf { get; init; }

        public required Guid OperatorId { get; init; }

        public required Guid StationId { get; init; }

        public static async Task<Host> CreateAsync(StationState state)
        {
            var clock = new TimerTimeProvider(TestData.T0);
            var factory = PanelAuthTestHost.Create(clock);
            var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "RetryOp", "123456", OperatorRole.Operator);
            var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");

            Guid stationId;
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
                stationId = (await db.Stations.SingleAsync(s => s.Number == 1, Ct)).Id;
                var stateService = scope.ServiceProvider.GetRequiredService<IStationStateService>();
                await CommandValidationTests.TransitionToAsync(stateService, stationId, state, Ct);
            }

            return new Host { Factory = factory, Http = http, Csrf = csrf, OperatorId = op.Id, StationId = stationId };
        }

        public Task<Guid> AddAlertAsync(string errorCode, DateTimeOffset createdAt) =>
            PanelAuthTestHost.WithDbAsync(Factory, async db =>
            {
                var alert = new Alert
                {
                    Id = Guid.CreateVersion7(createdAt),
                    StationId = StationId,
                    Type = AlertType.CleanupFailed,
                    CreatedAt = createdAt,
                    DetailsJson = JsonDefaults.Serialize(new { stationId = StationId, stationNumber = 1, errorCode }),
                };
                db.Alerts.Add(alert);
                await db.SaveChangesAsync(Ct);
                return alert.Id;
            });

        public async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(object body)
        {
            using var res = await Http.SendAsync(
                FakePanelClient.PostWithCsrf($"/api/stations/{StationId:D}/commands", Csrf, body),
                Ct);
            var text = await res.Content.ReadAsStringAsync(Ct);
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(text) ? "{}" : text);
            return (res.StatusCode, doc.RootElement.Clone());
        }

        public Task<List<Command>> CommandsAsync() =>
            PanelAuthTestHost.WithDbAsync(Factory, db => db.Commands.AsNoTracking().Where(c => c.StationId == StationId).ToListAsync(Ct));

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await Factory.DisposeAsync();
        }
    }

    // Criterio 2: senza payload e con skipRedirectionCheck = false -> 202 e payload salvato null.
    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "NF-02")]
    public async Task NoPayloadOrFalse_Accepted_StoredPayloadNull()
    {
        await using var h = await Host.CreateAsync(StationState.Blocked);

        var (noPayload, _) = await h.PostAsync(new { type = "RetryCleanup" });
        var (withFalse, _) = await h.PostAsync(new { type = "RetryCleanup", payload = new { skipRedirectionCheck = false } });

        Assert.Equal(HttpStatusCode.Accepted, noPayload);
        Assert.Equal(HttpStatusCode.Accepted, withFalse);
        var commands = await h.CommandsAsync();
        Assert.Equal(2, commands.Count);
        Assert.All(commands, c =>
        {
            Assert.Equal(CommandType.RetryCleanup, c.Type);
            Assert.Null(c.PayloadJson);
        });
        var audits = await PanelAuthTestHost.GetAllAuditAsync(h.Factory);
        Assert.DoesNotContain(audits, a => a.Action == AuditActions.RetryCleanupRedirectionCheckSkipped);
    }

    // Criteri 3 e 5: Blocked + ultimo avviso profile-redirected -> 202, RetryCleanupPayload(true), audit col gestore.
    [Fact]
    [Trait("Req", "SC-06")]
    [Trait("Req", "SC-10")]
    [Trait("Req", "NF-06")]
    public async Task SkipTrue_LastAlertProfileRedirected_Accepted_WithPayloadAndAudit()
    {
        await using var h = await Host.CreateAsync(StationState.Blocked);
        var alertId = await h.AddAlertAsync("profile-redirected", TestData.T0);

        var (status, body) = await h.PostAsync(new { type = "RetryCleanup", payload = new { skipRedirectionCheck = true, other = "ignored" } });

        Assert.Equal(HttpStatusCode.Accepted, status);
        var commandId = body.GetProperty("commandId").GetGuid();
        var command = Assert.Single(await h.CommandsAsync());
        Assert.Equal(commandId, command.Id);
        Assert.Equal(new RetryCleanupPayload(true), JsonSerializer.Deserialize<CommandPayload>(command.PayloadJson!, JsonDefaults.Options));

        var audits = await PanelAuthTestHost.GetAllAuditAsync(h.Factory);
        var issued = Assert.Single(audits, a => a.Action == AuditActions.CommandIssued && a.TargetId == commandId.ToString());
        Assert.Contains("\"skipRedirectionCheck\":true", issued.DetailsJson, StringComparison.Ordinal);
        Assert.Equal((ActorType.Operator, (Guid?)h.OperatorId), (issued.ActorType, issued.ActorId));

        var skipped = Assert.Single(audits, a => a.Action == AuditActions.RetryCleanupRedirectionCheckSkipped);
        Assert.Equal((ActorType.Operator, (Guid?)h.OperatorId), (skipped.ActorType, skipped.ActorId));
        Assert.Contains(alertId.ToString(), skipped.DetailsJson, StringComparison.Ordinal);
        Assert.Contains(commandId.ToString(), skipped.DetailsJson, StringComparison.Ordinal);
    }

    // Criterio 3: ultimo avviso diverso o nessun avviso -> 409 skip_not_applicable.
    [Fact]
    [Trait("Req", "SC-06")]
    [Trait("Req", "SC-10")]
    public async Task SkipTrue_NotApplicable_Conflict()
    {
        await using (var none = await Host.CreateAsync(StationState.Blocked))
        {
            var (status, body) = await none.PostAsync(new { type = "RetryCleanup", payload = new { skipRedirectionCheck = true } });
            Assert.Equal(HttpStatusCode.Conflict, status);
            Assert.Equal("skip_not_applicable", body.GetProperty("code").GetString());
            Assert.Empty(await none.CommandsAsync());
        }

        await using var h = await Host.CreateAsync(StationState.Blocked);
        await h.AddAlertAsync("profile-redirected", TestData.T0.AddMinutes(-5));
        await h.AddAlertAsync("profile-remnants", TestData.T0);

        var (status2, body2) = await h.PostAsync(new { type = "RetryCleanup", payload = new { skipRedirectionCheck = true } });

        Assert.Equal(HttpStatusCode.Conflict, status2);
        Assert.Equal("skip_not_applicable", body2.GetProperty("code").GetString());
        Assert.Empty(await h.CommandsAsync());
        var audits = await PanelAuthTestHost.GetAllAuditAsync(h.Factory);
        Assert.DoesNotContain(audits, a => a.Action is AuditActions.CommandIssued or AuditActions.RetryCleanupRedirectionCheckSkipped);
    }

    // Criterio 3: postazione non Bloccata -> 409 state_not_allowed.
    [Fact]
    [Trait("Req", "SC-06")]
    [Trait("Req", "D-22")]
    public async Task SkipTrue_StationReady_StateNotAllowed()
    {
        await using var h = await Host.CreateAsync(StationState.Ready);
        await h.AddAlertAsync("profile-redirected", TestData.T0);

        var (status, body) = await h.PostAsync(new { type = "RetryCleanup", payload = new { skipRedirectionCheck = true } });

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("state_not_allowed", body.GetProperty("code").GetString());
        Assert.Empty(await h.CommandsAsync());
    }

    // Criterio 4: campo non booleano, mancante o payload non oggetto -> 400.
    [Theory]
    [Trait("Req", "AG-03")]
    [InlineData("{\"type\":\"RetryCleanup\",\"payload\":{\"skipRedirectionCheck\":\"yes\"}}")]
    [InlineData("{\"type\":\"RetryCleanup\",\"payload\":{\"skipRedirectionCheck\":1}}")]
    [InlineData("{\"type\":\"RetryCleanup\",\"payload\":{\"skipRedirectionCheck\":null}}")]
    [InlineData("{\"type\":\"RetryCleanup\",\"payload\":{}}")]
    [InlineData("{\"type\":\"RetryCleanup\",\"payload\":[true]}")]
    [InlineData("{\"type\":\"RetryCleanup\",\"payload\":true}")]
    public async Task InvalidPayload_BadRequest(string json)
    {
        await using var h = await Host.CreateAsync(StationState.Blocked);
        await h.AddAlertAsync("profile-redirected", TestData.T0);

        var (status, _) = await h.PostAsync(JsonDocument.Parse(json).RootElement.Clone());

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Empty(await h.CommandsAsync());
    }
}
