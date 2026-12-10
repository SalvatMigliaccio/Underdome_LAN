using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Underdome.Server.Persistence;

/// <summary>Lettura tipizzata delle impostazioni. Nessun valore predefinito nel codice (NF-09):
/// chiave mancante o non convertibile = eccezione che nomina la chiave.</summary>
public interface ISettingsStore
{
    Task<string> GetStringAsync(string key, CancellationToken cancellationToken = default);

    Task<int> GetIntAsync(string key, CancellationToken cancellationToken = default);

    Task<bool> GetBoolAsync(string key, CancellationToken cancellationToken = default);
}

// Req: NF-09
internal sealed class SettingsStore : ISettingsStore
{
    private readonly UnderdomeDbContext _db;

    public SettingsStore(UnderdomeDbContext db)
    {
        _db = db;
    }

    public async Task<string> GetStringAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var value = await _db.Settings.AsNoTracking()
            .Where(s => s.Key == key)
            .Select(s => s.Value)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return value ?? throw new InvalidOperationException($"Impostazione mancante: '{key}' (NF-09).");
    }

    public async Task<int> GetIntAsync(string key, CancellationToken cancellationToken = default)
    {
        var value = await GetStringAsync(key, cancellationToken).ConfigureAwait(false);
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result)
            ? result
            : throw new InvalidOperationException($"Impostazione '{key}' non e' un numero intero.");
    }

    public async Task<bool> GetBoolAsync(string key, CancellationToken cancellationToken = default)
    {
        var value = await GetStringAsync(key, cancellationToken).ConfigureAwait(false);
        return bool.TryParse(value, out var result)
            ? result
            : throw new InvalidOperationException($"Impostazione '{key}' non e' un valore true/false.");
    }
}
