using Microsoft.Win32;
using Underdome.Contracts.Agents;
using Underdome.Domain.Catalog;

namespace Underdome.Agent.Catalog;

/// <summary>Esistenza di file e cartelle (finta nei test).</summary>
internal interface IFileProbe
{
    bool FileExists(string path);

    bool DirectoryExists(string path);
}

/// <summary>Gestori dei protocolli dei launcher registrati (finto nei test).</summary>
internal interface IProtocolHandlerRegistry
{
    /// <summary>Vero se <c>HKLM\SOFTWARE\Classes\&lt;schema&gt;\shell\open\command</c> ha un comando.</summary>
    bool IsRegistered(string scheme);
}

/// <summary><see cref="File.Exists(string)"/> e <see cref="Directory.Exists(string)"/>.</summary>
internal sealed class FileProbe : IFileProbe
{
    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);
}

/// <summary>Lettura di <c>HKLM</c> (vista a 64 bit) con <see cref="Registry"/>: nessun accesso al registro dell'utente.</summary>
internal sealed class RegistryProtocolHandlerRegistry : IProtocolHandlerRegistry
{
    public bool IsRegistered(string scheme)
    {
        if (LaunchCommandShape.AllowedSchemes.All(s => !string.Equals(s.Scheme, scheme, StringComparison.Ordinal)))
        {
            return false;
        }

        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = root.OpenSubKey($@"SOFTWARE\Classes\{scheme}\shell\open\command", writable: false);
            return key?.GetValue(null) is string command && !string.IsNullOrWhiteSpace(command);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}

/// <summary>Su che cosa si basa l'esito del rilevamento (per il log).</summary>
internal enum InstalledBasis
{
    /// <summary>Regola 1: esiste (o no) l'eseguibile del comando.</summary>
    Executable,

    /// <summary>Regola 2: esiste (o no) un matcher a percorso o cartella.</summary>
    PathMatcher,

    /// <summary>Regola 3: solo nomi di file, si controlla il launcher (verifica parziale, "non verificabile").</summary>
    LauncherOnly,

    /// <summary>Comando non interpretabile (non dovrebbe accadere: le voci sono già validate).</summary>
    Invalid,
}

/// <summary>Esito del rilevamento di una voce.</summary>
internal readonly record struct InstalledCheck(bool IsInstalled, InstalledBasis Basis);

/// <summary>
/// Regole di "voce installata" del piano 039, par. 5.3 (Q66), in ordine: (1) comando <c>X:\…\*.exe</c> → il file esiste;
/// (2) URI di un launcher → esiste almeno un matcher <c>FullPath</c> (file) o <c>Folder</c> (cartella); (3) solo matcher
/// <c>FileName</c> → il gestore dello schema del launcher è registrato in <c>HKLM</c>. Nessun accesso ai processi né alle
/// cartelle dell'utente; nessuna scansione per scoprire giochi nuovi (D-33).
/// </summary>
// Req: FE-10, AG-04, D-33, AG-11
internal sealed class InstalledDetector
{
    private readonly IFileProbe _files;
    private readonly IProtocolHandlerRegistry _protocols;

    public InstalledDetector(IFileProbe files, IProtocolHandlerRegistry protocols)
    {
        _files = files;
        _protocols = protocols;
    }

    public InstalledCheck Evaluate(AgentCatalogItem item, IReadOnlyList<ExecutableMatcher> matchers)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(matchers);
        if (!LaunchCommandShape.IsValid(item.LaunchCommand, item.LaunchArguments, out var kind, out _))
        {
            return new InstalledCheck(false, InstalledBasis.Invalid);
        }

        if (kind == LaunchCommandKind.Executable)
        {
            return new InstalledCheck(_files.FileExists(item.LaunchCommand), InstalledBasis.Executable);
        }

        var pathMatchers = matchers.Where(m => m.RequiresPath).ToList();
        if (pathMatchers.Count > 0)
        {
            var exists = pathMatchers.Any(m => m.Kind == ExecutableMatcherKind.Folder ? _files.DirectoryExists(m.Value) : _files.FileExists(m.Value));
            return new InstalledCheck(exists, InstalledBasis.PathMatcher);
        }

        var scheme = LaunchCommandShape.TryGetScheme(item.LaunchCommand);
        return new InstalledCheck(scheme is not null && _protocols.IsRegistered(scheme), InstalledBasis.LauncherOnly);
    }
}
