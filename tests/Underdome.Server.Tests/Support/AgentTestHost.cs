using Microsoft.Extensions.DependencyInjection;
using Underdome.Server.Persistence;

namespace Underdome.Server.Tests.Support;

/// <summary>Fabbrica preparata per i test degli agenti (piano 010): orologio finto con timer e intervalli
/// SignalR lunghi, cosi' solo i controlli del piano (presenza, rivalidazione) dipendono dall'avanzamento dell'ora.</summary>
public static class AgentTestHost
{
    public static UnderdomeServerFactory Create(TimerTimeProvider time, IDictionary<string, string?>? settings = null)
    {
        var all = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            // Se SignalR usasse l'orologio finto, Advance(31 s) non deve far scattare il suo timeout del client.
            ["Agents:HubClientTimeoutSeconds"] = "3600",
        };
        if (settings is not null)
        {
            foreach (var (key, value) in settings)
            {
                all[key] = value;
            }
        }

        return new UnderdomeServerFactory()
            .WithSettings(all)
            .WithServices(services => services.AddSingleton<TimeProvider>(time));
    }

    /// <summary>Esegue <paramref name="action"/> su un contesto del database dell'host.</summary>
    public static async Task<T> WithDbAsync<T>(this UnderdomeServerFactory factory, Func<UnderdomeDbContext, Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(action);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
        return await action(db);
    }
}
