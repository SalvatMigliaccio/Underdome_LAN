using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Underdome.Domain.Catalog;
using Underdome.Server.Persistence;

namespace Underdome.Server.Catalog;

/// <summary>
/// All'avvio conta le voci abilitate con almeno un matcher fuori dalle tre forme ammesse e lo segnala una volta
/// (piano 035, par. 5.4; Q65). Le voci non vengono migrate né cancellate: restano servite all'agente, che ignora
/// i matcher non validi. Gira in <c>StartAsync</c>, dopo le migrazioni di <c>DatabaseInitializer</c> (<c>StartingAsync</c>).
/// </summary>
// Req: AG-09, PN-10, NF-06
internal sealed class CatalogMatcherStartupCheck : IHostedService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<CatalogMatcherStartupCheck> _logger;

    public CatalogMatcherStartupCheck(IServiceScopeFactory scopes, ILogger<CatalogMatcherStartupCheck> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var matchersJson = await db.CatalogItems.AsNoTracking()
                .Where(i => i.IsEnabled)
                .Select(i => i.ExecutableMatchersJson)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var invalidItems = matchersJson.Count(HasInvalidMatcher);
            if (invalidItems > 0)
            {
                CatalogLog.InvalidMatchersAtStartup(_logger, invalidItems);
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>JSON non leggibile o un matcher fuori dalle tre forme: la voce va segnalata.</summary>
    internal static bool HasInvalidMatcher(string json)
    {
        List<string>? matchers;
        try
        {
            matchers = JsonSerializer.Deserialize<List<string>>(json, JsonDefaults.Options);
        }
        catch (JsonException)
        {
            return true;
        }

        return matchers is null || matchers.Exists(m => !ExecutableMatcher.TryParse(m, out _, out _));
    }
}
