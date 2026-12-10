using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Underdome.Server.Persistence;

/// <summary>
/// <c>PRAGMA synchronous=FULL</c> su ogni connessione aperta: con WAL, una transazione confermata
/// resiste anche a una mancanza di corrente (piano 009, par. 5.5).
/// </summary>
// Req: NF-04
public sealed class DurabilityConnectionInterceptor : DbConnectionInterceptor
{
    private const string Pragma = "PRAGMA synchronous=FULL;";

    /// <summary>Senza stato: un'unica istanza basta per tutti i contesti.</summary>
    public static DurabilityConnectionInterceptor Instance { get; } = new();

    private DurabilityConnectionInterceptor()
    {
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var command = connection.CreateCommand();
        command.CommandText = Pragma;
        command.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = Pragma;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
