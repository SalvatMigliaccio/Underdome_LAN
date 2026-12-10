using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using Underdome.Server.Hosting;

namespace Underdome.Server.Persistence;

/// <summary>Percorsi risolti del database, della cartella delle copie e del seed, e stringa di
/// connessione costruita da essi (mai scritta nel codice o in <c>ConnectionStrings</c>).</summary>
// Req: NF-09, SV-02
public sealed class DatabaseLocation
{
    public DatabaseLocation(DataPaths paths, IOptions<DatabaseOptions> database, IOptions<BackupOptions> backup)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(backup);

        DatabaseFile = paths.Resolve(database.Value.DatabaseFile);
        BackupDirectory = paths.Resolve(backup.Value.LocalDirectory);
        SeedFile = ResolveFromExecutable(database.Value.SeedFile);
        ConnectionString = BuildConnectionString(DatabaseFile);
    }

    public string DatabaseFile { get; }

    public string BackupDirectory { get; }

    public string SeedFile { get; }

    public string ConnectionString { get; }

    /// <summary>Unico punto in cui nasce una stringa di connessione: file, chiavi esterne attive, pool.</summary>
    public static string BuildConnectionString(string databaseFile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseFile);
        return new SqliteConnectionStringBuilder
        {
            DataSource = databaseFile,
            ForeignKeys = true,
            Pooling = true,
        }.ToString();
    }

    private static string ResolveFromExecutable(string relativeOrAbsolute)
    {
        var expanded = Environment.ExpandEnvironmentVariables(relativeOrAbsolute);
        return Path.IsPathFullyQualified(expanded)
            ? Path.GetFullPath(expanded)
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, expanded));
    }
}
