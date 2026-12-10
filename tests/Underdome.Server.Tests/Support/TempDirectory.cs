namespace Underdome.Server.Tests.Support;

/// <summary>Cartella temporanea in <c>%TEMP%\underdome-tests</c>, cancellata nel Dispose. Mai <c>%ProgramData%</c>.
/// Nasce con l'ACL ristretta della cartella dei dati (D-31): con TEMP su un disco con ACL aperte (ci.ps1 usa
/// <c>&lt;radice&gt;\.tmp</c>) i controlli delle ACL fallirebbero come sul tablet.</summary>
public sealed class TempDirectory : IDisposable
{
    public TempDirectory(string prefix)
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "underdome-tests", prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        Underdome.Server.Hosting.DataDirectoryAcl.CreateRestricted(Path);
    }

    public string Path { get; }

    public string Combine(string relative) => System.IO.Path.Combine(Path, relative);

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
