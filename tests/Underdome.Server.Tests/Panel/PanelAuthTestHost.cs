using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Underdome.Domain.Stations;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

/// <summary>Helper per i test di integrazione HTTP di <c>/api/auth/*</c> e <c>/api/operators</c> (piano 016).</summary>
internal static class PanelAuthTestHost
{
    /// <summary>Iterazioni minime valide (100 000) per test HTTP veloci; il default 600 000 e' testato a parte.</summary>
    public const int FastTestIterations = PanelAuthOptions.MinimumPbkdf2Iterations;

    public static UnderdomeServerFactory Create(
        TimeProvider? time = null,
        string? environment = null,
        IDictionary<string, string?>? extraSettings = null)
    {
        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Panel:Auth:Pbkdf2Iterations"] = FastTestIterations.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (extraSettings is not null)
        {
            foreach (var (k, v) in extraSettings)
            {
                settings[k] = v;
            }
        }

        var factory = new UnderdomeServerFactory(environment ?? Environments.Development)
            .WithSettings(settings);

        if (time is not null)
        {
            factory.WithServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(time);
            });
        }

        return factory;
    }

    public static HttpClient CreateHttpsClient(UnderdomeServerFactory factory, bool handleCookies = true)
        => factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = handleCookies,
            AllowAutoRedirect = false,
        });

    public static async Task<OperatorView> SeedOperatorAsync(
        UnderdomeServerFactory factory,
        string name,
        string pin,
        OperatorRole role)
    {
        var scope = factory.Services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var service = scope.ServiceProvider.GetRequiredService<OperatorService>();
            var result = await service.CreateAsync(name, pin, role, Actor.System, "test").ConfigureAwait(false);
            if (result.Status != OperatorMutationStatus.Ok || result.Operator is null)
            {
                throw new InvalidOperationException($"Creazione operatore di test fallita: {result.Status} ({result.Error})");
            }

            return result.Operator;
        }
    }

    public static async Task<string> LoginAndGetCsrfAsync(HttpClient client, Guid operatorId, string pin)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { operatorId, pin }).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync().ConfigureAwait(false)).ConfigureAwait(false);
        var token = doc.RootElement.GetProperty("csrfToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(token));
        return token!;
    }

    public static async Task<T> WithDbAsync<T>(UnderdomeServerFactory factory, Func<UnderdomeDbContext, Task<T>> action)
    {
        var scope = factory.Services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            return await action(db).ConfigureAwait(false);
        }
    }

    public static async Task WithDbAsync(UnderdomeServerFactory factory, Func<UnderdomeDbContext, Task> action)
    {
        var scope = factory.Services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            await action(db).ConfigureAwait(false);
        }
    }

    public static async Task<List<AuditEntry>> GetAllAuditAsync(UnderdomeServerFactory factory)
        => await WithDbAsync(factory, db => db.AuditEntries.AsNoTracking().OrderBy(a => a.OccurredAt).ToListAsync()).ConfigureAwait(false);

    /// <summary>Attende (polling ogni 25 ms, timeout predefinito 5 s) che lo snapshot di
    /// <see cref="IPanelConnectionRegistry"/> soddisfi la condizione (piano 029, par. 5.6): l'handshake SignalR
    /// termina lato client prima che il server esegua <c>OnConnectedAsync</c> (registrazione) o
    /// <c>OnDisconnectedAsync</c> (rimozione).</summary>
    public static async Task<IReadOnlyList<PanelConnection>> WaitForPanelConnectionsAsync(
        UnderdomeServerFactory factory,
        Func<IReadOnlyList<PanelConnection>, bool> predicate,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(predicate);
        var registry = factory.Services.GetRequiredService<IPanelConnectionRegistry>();
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (true)
        {
            var snapshot = registry.Snapshot();
            if (predicate(snapshot))
            {
                return snapshot;
            }

            if (DateTime.UtcNow >= deadline)
            {
                var observed = string.Join(", ", snapshot.Select(c => $"{c.ConnectionId}:{c.OperatorId:D}:{c.SessionId:D}"));
                throw new TimeoutException($"Stato atteso delle connessioni /hubs/panel non raggiunto (osservate {snapshot.Count}: [{observed}]).");
            }

            await Task.Delay(25, TestContext.Current.CancellationToken).ConfigureAwait(false);
        }
    }
}
