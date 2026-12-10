using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Agents;

// Req: SC-13 - l'hub accetta solo il token della postazione nell'intestazione (piano 010, par. 5.4-5.5; criteri 4, 5).
public sealed class AgentHubAuthTests
{
    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Connect_WithoutToken_Is401()
    {
        await using var factory = new UnderdomeServerFactory();
        await AssertRejectedAsync(factory, token: null);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Connect_WithUnknownToken_Is401()
    {
        await using var factory = new UnderdomeServerFactory();
        await AssertRejectedAsync(factory, AgentCredentials.CreateToken());
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Connect_WithTokenOfDisabledStation_Is401()
    {
        await using var factory = new UnderdomeServerFactory();
        var enrolled = await FakeAgent.EnrollAsync(factory, 6);
        await factory.WithDbAsync(db => db.Stations.Where(s => s.Number == 6).ExecuteUpdateAsync(set => set.SetProperty(s => s.IsEnabled, false)));

        await AssertRejectedAsync(factory, enrolled.Token);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Connect_WithRevokedToken_Is401()
    {
        await using var factory = new UnderdomeServerFactory();
        var enrolled = await FakeAgent.EnrollAsync(factory, 7);
        using (var scope = factory.Services.CreateScope())
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<AgentAdminService>()
                .RevokeTokenAsync(7, Actor.System, "test", TestContext.Current.CancellationToken));
        }

        await AssertRejectedAsync(factory, enrolled.Token);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Connect_WithValidTokenOnlyInQueryString_Is401()
    {
        await using var factory = new UnderdomeServerFactory();
        var enrolled = await FakeAgent.EnrollAsync(factory, 8);

        await AssertRejectedAsync(factory, enrolled.Token, tokenInQueryOnly: true);

        // Controprova: lo stesso token nell'intestazione e' accettato.
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        Assert.Equal(8, (await agent.HelloAsync()).Config.StationNumber);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void AgentHub_PublicMethods_NeverTakeAStationIdentity()
    {
        var methods = typeof(AgentHub).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName && m.Name is not (nameof(AgentHub.OnConnectedAsync) or nameof(AgentHub.OnDisconnectedAsync)))
            .ToList();

        Assert.NotEmpty(methods);
        foreach (var parameter in methods.SelectMany(m => m.GetParameters()))
        {
            Assert.NotEqual(typeof(Guid), parameter.ParameterType);
            Assert.NotEqual(typeof(int), parameter.ParameterType);
            Assert.DoesNotContain("station", parameter.Name!, StringComparison.OrdinalIgnoreCase);
            Assert.True(parameter.ParameterType.Namespace == typeof(AgentHello).Namespace,
                $"{parameter.Name}: solo tipi dei contratti, nessun identificativo");
            foreach (var property in parameter.ParameterType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                Assert.DoesNotContain("station", property.Name, StringComparison.OrdinalIgnoreCase);
            }
        }

        // I nomi dei metodi coincidono con le costanti del protocollo usate dal client.
        var protocol = typeof(AgentProtocol.ServerMethods).GetFields().Select(f => (string)f.GetRawConstantValue()!).Order().ToList();
        Assert.Equal(protocol, methods.Select(m => m.Name).Order().ToList());
    }

    private static async Task AssertRejectedAsync(UnderdomeServerFactory factory, string? token, bool tokenInQueryOnly = false)
    {
        await using var agent = FakeAgent.Create(factory, token, tokenInQueryOnly);
        var error = await Assert.ThrowsAnyAsync<Exception>(() => agent.Connection.StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains("401", error.Message, StringComparison.Ordinal);
    }
}
