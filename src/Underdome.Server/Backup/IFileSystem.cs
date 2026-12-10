namespace Underdome.Server.Backup;

/// <summary>
/// Accesso minimo al file system usato dal backup (piano 015, par. 5.2): permette ai test di simulare
/// chiavetta assente, etichetta diversa, disco pieno ed errori a meta' copia senza toccare unita' reali.
/// </summary>
// Req: SV-03
public interface IFileSystem
{
    bool DirectoryExists(string path);

    void CreateDirectory(string path);

    bool FileExists(string path);

    long GetFileLength(string path);

    /// <summary>Percorsi completi dei file della cartella (anche nelle sottocartelle se <paramref name="recursive"/>).</summary>
    IReadOnlyList<string> GetFiles(string directory, bool recursive);

    /// <summary>Etichetta del volume che contiene <paramref name="path"/>; <c>null</c> se il volume
    /// non e' pronto o non si puo' leggere.</summary>
    string? GetVolumeLabel(string path);

    /// <summary>Byte liberi per l'utente corrente sul volume di <paramref name="path"/>; <c>null</c> se
    /// non si possono leggere (per esempio una cartella di rete).</summary>
    long? GetAvailableFreeSpace(string path);

    Stream OpenRead(string path);

    /// <summary>Copia senza sovrascrivere e scarica i dati sul disco prima di tornare.</summary>
    Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken);

    Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken);

    Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken);

    /// <summary>Rinomina senza sovrascrivere (atomica sullo stesso volume).</summary>
    void MoveFile(string source, string destination);

    /// <summary>Cancella il file se esiste.</summary>
    void DeleteFile(string path);
}

/// <summary>Implementazione sul file system vero.</summary>
public sealed class PhysicalFileSystem : IFileSystem
{
    private const int BufferSize = 1 << 16;

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public bool FileExists(string path) => File.Exists(path);

    public long GetFileLength(string path) => new FileInfo(path).Length;

    public IReadOnlyList<string> GetFiles(string directory, bool recursive)
        => Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
            : [];

    public string? GetVolumeLabel(string path)
    {
        try
        {
            var drive = Drive(path);
            return drive is { IsReady: true } ? drive.VolumeLabel : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public long? GetAvailableFreeSpace(string path)
    {
        try
        {
            var drive = Drive(path);
            return drive is { IsReady: true } ? drive.AvailableFreeSpace : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public Stream OpenRead(string path)
        => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);

    public async Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken)
    {
        var input = OpenRead(source);
        await using (input.ConfigureAwait(false))
        {
            var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous);
            await using (output.ConfigureAwait(false))
            {
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);

                // Una chiavetta tolta subito dopo non deve trovare dati ancora nella cache.
                output.Flush(flushToDisk: true);
            }
        }
    }

    public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken)
        => File.WriteAllTextAsync(path, contents, cancellationToken);

    public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken)
        => File.ReadAllTextAsync(path, cancellationToken);

    public void MoveFile(string source, string destination) => File.Move(source, destination, overwrite: false);

    public void DeleteFile(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static DriveInfo? Drive(string path)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(path));
        return string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal) ? null : new DriveInfo(root);
    }
}
