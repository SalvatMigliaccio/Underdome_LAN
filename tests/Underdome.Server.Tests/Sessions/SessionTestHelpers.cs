using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Domain.Stations;
using Underdome.Server.Sessions;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Sessions;

internal static class SessionTestHelpers
{
    /// <summary>Istante base dei test del piano 012 (par. 7).</summary>
    public static readonly DateTimeOffset T0 = new(2026, 12, 12, 15, 0, 0, TimeSpan.Zero);

    /// <summary>Crea la fabbrica con intervalli di presenza lunghi cosi' <c>time.Advance</c> su sessioni lunghe
    /// non segna <c>Offline</c> l'agente finto che non invia heartbeat periodici.</summary>
    public static UnderdomeServerFactory CreateHost(
        TimerTimeProvider time,
        IDictionary<string, string?>? extraSettings = null)
    {
        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Agents:OfflineAfterSeconds"] = "3600",
            ["Agents:PresenceCheckSeconds"] = "3600",
        };
        if (extraSettings is not null)
        {
            foreach (var (key, value) in extraSettings)
            {
                settings[key] = value;
            }
        }

        return AgentTestHost.Create(time, settings);
    }

    /// <summary>Registra, collega, esegue <c>Hello</c> e porta la postazione in <c>Ready</c> tramite <see cref="IStationStateService"/>.</summary>
    public static async Task<(Guid StationId, FakeAgent Agent)> PrepareOnlineReadyStationAsync(
        UnderdomeServerFactory factory,
        int stationNumber,
        CancellationToken ct)
    {
        var mac = $"AA-BB-CC-DD-EE-{stationNumber:D2}";
        var enrolled = await FakeAgent.EnrollAsync(factory, stationNumber, mac);
        await BringStationToReadyAsync(factory, enrolled.StationId, ct);
        var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync(mac: mac);
        return (enrolled.StationId, agent);
    }

    /// <summary>Porta una postazione da <c>Off</c> a <c>Ready</c> tramite <see cref="IStationStateService"/> (Off -> Booting -> Cleaning -> Ready).</summary>
    public static async Task BringStationToReadyAsync(
        UnderdomeServerFactory factory,
        Guid stationId,
        CancellationToken ct)
    {
        using var scope = factory.Services.CreateScope();
        var states = scope.ServiceProvider.GetRequiredService<IStationStateService>();
        var agent = Actor.Agent(stationId);

        Assert.True((await states.ApplyAsync(stationId, StationTrigger.AgentStarted, agent, "test", ct)).IsSuccess);
        Assert.True((await states.ApplyAsync(stationId, StationTrigger.BootCompletedNoSession, agent, "test", ct)).IsSuccess);
        Assert.True((await states.ApplyAsync(stationId, StationTrigger.CleanupSucceeded, agent, "test", ct)).IsSuccess);
    }

    public static async Task<T> WithSessionsAsync<T>(
        UnderdomeServerFactory factory,
        Func<ISessionService, Task<T>> action)
    {
        using var scope = factory.Services.CreateScope();
        var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
        return await action(sessions);
    }

    public static GamePayload Game(Guid sessionId, string processName = "valorant.exe", Guid? catalogItemId = null) =>
        new(sessionId, catalogItemId ?? Guid.CreateVersion7(T0), processName);
}
