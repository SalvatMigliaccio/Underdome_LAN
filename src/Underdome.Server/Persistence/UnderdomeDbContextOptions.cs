using Microsoft.EntityFrameworkCore;

namespace Underdome.Server.Persistence;

/// <summary>Configurazione comune del contesto (servizio e test): provider SQLite e intercettori.</summary>
public static class UnderdomeDbContextOptions
{
    /// <summary>Applica provider e intercettori. La stringa di connessione viene sempre da
    /// <see cref="DatabaseLocation.BuildConnectionString"/>.</summary>
    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder builder, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return builder
            .UseSqlite(connectionString)
            .AddInterceptors(AppendOnlyInterceptor.Instance, DurabilityConnectionInterceptor.Instance);
    }
}
