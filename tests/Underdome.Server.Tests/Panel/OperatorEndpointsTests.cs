using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Domain.Stations;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: PN-14, SC-14, NF-06 - autorizzazione Admin vs Operator, CRUD operatori, protezione ultimo Admin,
// rotazione SecurityStamp su cambio PIN/ruolo/disabilitazione, audit e assenza segreti (criteri 7, 8).
public sealed class OperatorEndpointsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "PN-14")]
    [Trait("Req", "SC-14")]
    public async Task OperatorRole_CannotAccessOperatorsEndpoints_Returns403()
    {
        await using var factory = PanelAuthTestHost.Create();
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Staff", "123456", OperatorRole.Operator);

        using var client = PanelAuthTestHost.CreateHttpsClient(factory);
        var csrf = await PanelAuthTestHost.LoginAndGetCsrfAsync(client, op.Id, "123456");

        using (var listResp = await client.GetAsync("/api/operators", Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, listResp.StatusCode);
        }

        using (var createReq = new HttpRequestMessage(HttpMethod.Post, "/api/operators")
        {
            Content = JsonContent.Create(new { name = "Nuovo", pin = "654321", role = "Operator" }),
        })
        {
            createReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var createResp = await client.SendAsync(createReq, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, createResp.StatusCode);
        }

        using (var updateReq = new HttpRequestMessage(HttpMethod.Put, $"/api/operators/{op.Id:D}")
        {
            Content = JsonContent.Create(new { role = "Admin" }),
        })
        {
            updateReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var updateResp = await client.SendAsync(updateReq, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, updateResp.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "PN-14")]
    public async Task Admin_CannotDisableOrDemoteLastActiveAdmin_Returns409()
    {
        await using var factory = PanelAuthTestHost.Create();
        var onlyAdmin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);

        using var client = PanelAuthTestHost.CreateHttpsClient(factory);
        var csrf = await PanelAuthTestHost.LoginAndGetCsrfAsync(client, onlyAdmin.Id, "123456");

        // Disabilitare l'unico Admin -> 409.
        using (var disableReq = new HttpRequestMessage(HttpMethod.Put, $"/api/operators/{onlyAdmin.Id:D}")
        {
            Content = JsonContent.Create(new { isEnabled = false }),
        })
        {
            disableReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var disableResp = await client.SendAsync(disableReq, Ct);
            Assert.Equal(HttpStatusCode.Conflict, disableResp.StatusCode);
        }

        // Declassare l'unico Admin -> 409.
        using (var demoteReq = new HttpRequestMessage(HttpMethod.Put, $"/api/operators/{onlyAdmin.Id:D}")
        {
            Content = JsonContent.Create(new { role = "Operator" }),
        })
        {
            demoteReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var demoteResp = await client.SendAsync(demoteReq, Ct);
            Assert.Equal(HttpStatusCode.Conflict, demoteResp.StatusCode);
        }

        // Creando un secondo Admin attivo, il primo puo' essere declassato.
        var secondAdmin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Vice", "222222", OperatorRole.Admin);
        Assert.Equal("Admin", secondAdmin.Role);

        using (var okDemoteReq = new HttpRequestMessage(HttpMethod.Put, $"/api/operators/{onlyAdmin.Id:D}")
        {
            Content = JsonContent.Create(new { role = "Operator" }),
        })
        {
            okDemoteReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var okDemoteResp = await client.SendAsync(okDemoteReq, Ct);
            Assert.Equal(HttpStatusCode.OK, okDemoteResp.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "PN-14")]
    [Trait("Req", "NF-06")]
    public async Task ConcurrentDisableOfTwoLastAdmins_AllowsOnlyOneAndRejectsOtherWith409()
    {
        await using var factory = PanelAuthTestHost.Create();
        var adminA = await PanelAuthTestHost.SeedOperatorAsync(factory, "AdminA", "111111", OperatorRole.Admin);
        var adminB = await PanelAuthTestHost.SeedOperatorAsync(factory, "AdminB", "222222", OperatorRole.Admin);

        // 1. Concorrenza diretta su OperatorService.UpdateAsync con due DbContext/scope distinti:
        //    entrambi entrano nel metodo in parallelo; la serializzazione + transazione garantiscono
        //    esattamente 1 Ok e 1 Conflict (mai 0 Admin attivi).
        using var gate = new ManualResetEventSlim(false);
        async Task<OperatorMutationStatus> DisableDirectAsync(Guid actorId, Guid targetId)
        {
            var scope = factory.Services.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var service = scope.ServiceProvider.GetRequiredService<OperatorService>();
                gate.Wait(Ct);
                var result = await service.UpdateAsync(
                    targetId,
                    new UpdateOperatorCommand(IsEnabled: false),
                    Actor.Operator(actorId),
                    Ct).ConfigureAwait(false);
                return result.Status;
            }
        }

        var t1 = Task.Run(() => DisableDirectAsync(adminA.Id, adminB.Id), Ct);
        var t2 = Task.Run(() => DisableDirectAsync(adminB.Id, adminA.Id), Ct);
        gate.Set();
        var statuses = await Task.WhenAll(t1, t2);

        Assert.Contains(OperatorMutationStatus.Ok, statuses);
        Assert.Contains(OperatorMutationStatus.Conflict, statuses);

        var activeAdmins = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Operators.AsNoTracking().CountAsync(o => o.IsEnabled && o.Role == OperatorRole.Admin, Ct));
        Assert.Equal(1, activeAdmins);

        // 2. Verifica anche tramite endpoint HTTP che l'ultimo Admin superstite non possa essere disabilitato (409).
        var survivor = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Operators.AsNoTracking().SingleAsync(o => o.IsEnabled && o.Role == OperatorRole.Admin, Ct));
        var pin = survivor.Id == adminA.Id ? "111111" : "222222";
        using var client = PanelAuthTestHost.CreateHttpsClient(factory);
        var csrf = await PanelAuthTestHost.LoginAndGetCsrfAsync(client, survivor.Id, pin);
        using var req = new HttpRequestMessage(HttpMethod.Put, $"/api/operators/{survivor.Id:D}")
        {
            Content = JsonContent.Create(new { isEnabled = false }),
        };
        req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
        using var resp = await client.SendAsync(req, Ct);
        Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
    }

    [Fact]
    [Trait("Req", "PN-14")]
    [Trait("Req", "SC-14")]
    public async Task PinChangeAndDisable_ImmediatelyInvalidateExistingSessionCookieViaSecurityStamp()
    {
        await using var factory = PanelAuthTestHost.Create();
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "111111", OperatorRole.Admin);
        var staff = await PanelAuthTestHost.SeedOperatorAsync(factory, "Giulia", "222222", OperatorRole.Operator);

        using var adminClient = PanelAuthTestHost.CreateHttpsClient(factory);
        var adminCsrf = await PanelAuthTestHost.LoginAndGetCsrfAsync(adminClient, admin.Id, "111111");

        // 1. Staff accede e ha un cookie valido.
        using var staffClient = PanelAuthTestHost.CreateHttpsClient(factory);
        await PanelAuthTestHost.LoginAndGetCsrfAsync(staffClient, staff.Id, "222222");
        using (var meOk = await staffClient.GetAsync("/api/auth/me", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, meOk.StatusCode);
        }

        // 2. Admin cambia il PIN di Staff -> SecurityStamp ruota -> cookie esistente subito rifiutato (401).
        using (var changePinReq = new HttpRequestMessage(HttpMethod.Put, $"/api/operators/{staff.Id:D}")
        {
            Content = JsonContent.Create(new { newPin = "333333" }),
        })
        {
            changePinReq.Headers.Add(PanelAuthentication.CsrfHeaderName, adminCsrf);
            using var changePinResp = await adminClient.SendAsync(changePinReq, Ct);
            Assert.Equal(HttpStatusCode.OK, changePinResp.StatusCode);
        }

        using (var meAfterPinChange = await staffClient.GetAsync("/api/auth/me", Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, meAfterPinChange.StatusCode);
        }

        // 3. Staff riaccede col nuovo PIN; poi Admin disabilita Staff -> cookie subito rifiutato (401).
        await PanelAuthTestHost.LoginAndGetCsrfAsync(staffClient, staff.Id, "333333");
        using (var disableReq = new HttpRequestMessage(HttpMethod.Put, $"/api/operators/{staff.Id:D}")
        {
            Content = JsonContent.Create(new { isEnabled = false }),
        })
        {
            disableReq.Headers.Add(PanelAuthentication.CsrfHeaderName, adminCsrf);
            using var disableResp = await adminClient.SendAsync(disableReq, Ct);
            Assert.Equal(HttpStatusCode.OK, disableResp.StatusCode);
        }

        using (var meAfterDisable = await staffClient.GetAsync("/api/auth/me", Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, meAfterDisable.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "PN-14")]
    [Trait("Req", "NF-06")]
    [Trait("Req", "SC-14")]
    public async Task AdminCrud_WritesAuditWithAdminActorId_AndNeverLeaksSecrets()
    {
        const string initialPin = "445566";
        const string updatedPin = "778899";
        await using var factory = PanelAuthTestHost.Create();
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "112233", OperatorRole.Admin);

        using var client = PanelAuthTestHost.CreateHttpsClient(factory);
        var csrf = await PanelAuthTestHost.LoginAndGetCsrfAsync(client, admin.Id, "112233");

        // Crea nuovo operatore.
        Guid createdId;
        using (var createReq = new HttpRequestMessage(HttpMethod.Post, "/api/operators")
        {
            Content = JsonContent.Create(new { name = "Elena", pin = initialPin, role = "Operator" }),
        })
        {
            createReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var createResp = await client.SendAsync(createReq, Ct);
            Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await createResp.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
            createdId = doc.RootElement.GetProperty("id").GetGuid();
            Assert.False(doc.RootElement.TryGetProperty("pinHash", out _));
            Assert.False(doc.RootElement.TryGetProperty("securityStamp", out _));
        }

        // Nome duplicato case-insensitive -> 409.
        using (var dupReq = new HttpRequestMessage(HttpMethod.Post, "/api/operators")
        {
            Content = JsonContent.Create(new { name = "elena", pin = "654321", role = "Operator" }),
        })
        {
            dupReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var dupResp = await client.SendAsync(dupReq, Ct);
            Assert.Equal(HttpStatusCode.Conflict, dupResp.StatusCode);
        }

        // Aggiorna nome, PIN e unlock.
        using (var updateReq = new HttpRequestMessage(HttpMethod.Put, $"/api/operators/{createdId:D}")
        {
            Content = JsonContent.Create(new { name = "Elena R.", newPin = updatedPin, unlock = true }),
        })
        {
            updateReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var updateResp = await client.SendAsync(updateReq, Ct);
            Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        }

        // Lista operatori completa (solo Admin).
        using (var listResp = await client.GetAsync("/api/operators", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await listResp.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
            Assert.Equal(2, doc.RootElement.GetArrayLength());
        }

        var pinHash = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Operators.AsNoTracking().Where(o => o.Id == createdId).Select(o => o.PinHash).SingleAsync(Ct));

        var audit = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.Contains(audit, a => a.Action == AuditActions.OperatorCreated && a.ActorType == ActorType.Operator && a.ActorId == admin.Id);
        Assert.Contains(audit, a => a.Action == AuditActions.OperatorUpdated && a.ActorType == ActorType.Operator && a.ActorId == admin.Id);
        Assert.Contains(audit, a => a.Action == AuditActions.OperatorPinChanged && a.ActorType == ActorType.Operator && a.ActorId == admin.Id);
        Assert.Contains(audit, a => a.Action == AuditActions.OperatorUnlocked && a.ActorType == ActorType.Operator && a.ActorId == admin.Id);

        var logDump = string.Join('\n', factory.Logs.GetSnapshot().Select(r => $"{r.Message} {r.StructuredState}"));
        var auditDump = string.Join('\n', audit.Select(a => a.DetailsJson ?? string.Empty));
        foreach (var dump in new[] { logDump, auditDump })
        {
            Assert.DoesNotContain(initialPin, dump, StringComparison.Ordinal);
            Assert.DoesNotContain(updatedPin, dump, StringComparison.Ordinal);
            Assert.DoesNotContain(pinHash, dump, StringComparison.Ordinal);
        }
    }
}
