using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Catalog;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;
using Underdome.Agent.Identity;

namespace Underdome.Agent.Storage;

/// <summary>
/// Operazioni sul file system usate dall'agente (SYSTEM) sulle proprie cartelle (piano 052, par. 5.2). Interfaccia per i test.
/// Nessuna di queste operazioni segue un collegamento per decidere: tipo e proprietario si leggono sul collegamento stesso.
/// </summary>
// Req: SC-01, SC-07
internal interface IFileSystemSecurity
{
    /// <summary>Vero se al percorso c'e' qualcosa (file, cartella o collegamento, anche con destinazione assente).</summary>
    bool Exists(string path);

    /// <summary>Vero se l'elemento e' una cartella (attributi letti senza seguire i collegamenti).</summary>
    bool IsDirectory(string path);

    /// <summary>Vero se l'elemento e' un reparse point (junction, symlink, mount point), letto senza seguirlo.</summary>
    bool IsReparsePoint(string path);

    /// <summary>Proprietario della cartella, o <see langword="null"/> se non leggibile.</summary>
    SecurityIdentifier? GetOwner(string path);

    /// <summary>Vero se l'ACL della cartella e' protetta, senza voci ereditate e con le stesse voci esplicite di <paramref name="expected"/>.</summary>
    bool MatchesExpected(string path, DirectorySecurity expected);

    /// <summary>
    /// Crea la cartella gia' con la DACL di <paramref name="security"/> e con proprietario <paramref name="owner"/> nello stesso
    /// <c>CreateDirectory</c> (piano 054, par. 5.3): nessun istante con l'ACL ereditata o con il proprietario predefinito.
    /// Se la cartella esiste gia' non la modifica (il chiamante la riverifica subito dopo).
    /// </summary>
    void CreateProtected(string path, DirectorySecurity security, SecurityIdentifier owner);

    /// <summary>Riapplica <paramref name="security"/> a una cartella esistente gia' verificata.</summary>
    void ApplyProtected(string path, DirectorySecurity security);
}

/// <summary>Implementazione con le API .NET standard (<see cref="FileAttributes"/>, <see cref="DirectorySecurity"/>), nessun P/Invoke.</summary>
internal sealed class WindowsFileSystemSecurity : IFileSystemSecurity
{
    public bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    // FileSystemInfo.Attributes non segue i collegamenti; per un elemento sparito vale -1 (tutti i flag): trattato come non regolare.
    public bool IsDirectory(string path) => (new FileInfo(path).Attributes & FileAttributes.Directory) != 0;

    public bool IsReparsePoint(string path) => (new FileInfo(path).Attributes & FileAttributes.ReparsePoint) != 0;

    public SecurityIdentifier? GetOwner(string path) =>
        new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;

    public bool MatchesExpected(string path, DirectorySecurity expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        var actual = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access);
        if (!actual.AreAccessRulesProtected)
        {
            return false;
        }

        var actualRules = actual.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
        if (actualRules.Any(r => r.IsInherited))
        {
            return false;
        }

        var expectedRules = expected.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>();
        return Normalize(actualRules).SetEquals(Normalize(expectedRules));
    }

    public void CreateProtected(string path, DirectorySecurity security, SecurityIdentifier owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(security);
        ArgumentNullException.ThrowIfNull(owner);

        // Copia della sola DACL (protetta, senza voci ereditate) con il proprietario esplicito.
        var descriptor = new DirectorySecurity();
        descriptor.SetSecurityDescriptorSddlForm(security.GetSecurityDescriptorSddlForm(AccessControlSections.Access), AccessControlSections.Access);
        descriptor.SetOwner(owner);
        new DirectoryInfo(path).Create(descriptor);
    }

    public void ApplyProtected(string path, DirectorySecurity security)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(security);
        new DirectoryInfo(path).SetAccessControl(security);
    }

    /// <summary>Voci raggruppate per identita', tipo ed ereditarieta' con i diritti uniti (Windows puo' dividere o unire le ACE).</summary>
    private static HashSet<string> Normalize(IEnumerable<FileSystemAccessRule> rules) =>
        [.. rules
            .GroupBy(r => (Sid: r.IdentityReference.Value, r.AccessControlType, r.InheritanceFlags, r.PropagationFlags))
            .Select(g => $"{g.Key.Sid}|{g.Key.AccessControlType}|{g.Key.InheritanceFlags}|{g.Key.PropagationFlags}|{g.Aggregate(0, (acc, r) => acc | (int)r.FileSystemRights)}")];
}

/// <summary>Motivo per cui una cartella esistente non e' sicura (valore stabile, finisce nel log).</summary>
internal static class UnsafeDirectoryReason
{
    public const string ReparsePoint = "reparse-point";
    public const string UntrustedOwner = "untrusted-owner";
    public const string NotADirectory = "not-a-directory";

    /// <summary>Piano 054, par. 5.3: dopo la creazione la cartella non e' quella creata dall'agente (TOCTOU).</summary>
    public const string ChangedDuringCreate = "changed-during-create";
}

/// <summary>
/// Preparazione sicura delle cartelle dell'agente in modalita' <c>Wts</c> (piano 052, par. 5.1-5.2): radice (padre di
/// <c>DataDirectory</c>), <c>Agent</c>, <c>Cache</c> e <c>media</c>, dall'alto verso il basso. Una cartella assente nasce gia'
/// protetta (mai <see cref="Directory.CreateDirectory(string)"/> sui padri); una cartella esistente che e' un reparse point o
/// ha un proprietario diverso da SYSTEM/Administrators non si tocca; l'ACL si riapplica solo se diversa da quella attesa.
/// </summary>
// Req: SC-01, SC-07, FE-11, D-31
internal sealed class ProtectedDirectories
{
    private const InheritanceFlags ToChildren = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    private readonly AgentOptions _options;
    private readonly IFileSystemSecurity _fileSystem;
    private readonly IAclInspector _acl;
    private readonly IClientAccountResolver _accounts;
    private readonly ILogger<ProtectedDirectories> _logger;

    public ProtectedDirectories(
        IOptions<AgentOptions> options,
        IFileSystemSecurity fileSystem,
        IAclInspector acl,
        IClientAccountResolver accounts,
        ILogger<ProtectedDirectories> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _fileSystem = fileSystem;
        _acl = acl;
        _accounts = accounts;
        _logger = logger;
    }

    /// <summary>Radice: cartella padre di <c>DataDirectory</c>.</summary>
    public string RootDirectory => RootOf(_options.ExpandedDataDirectory);

    public string DataDirectory => TrimEnd(_options.ExpandedDataDirectory);

    public string CacheDirectory => TrimEnd(_options.ExpandedCacheDirectory);

    public string MediaDirectory => Path.Combine(CacheDirectory, "media");

    /// <summary>Radice di una cartella dei dati (padre, senza separatore finale).</summary>
    public static string RootOf(string dataDirectory) => Path.GetDirectoryName(TrimEnd(dataDirectory)) ?? string.Empty;

    /// <summary>
    /// ACL di radice e <c>Cache</c>: SYSTEM e Administrators controllo completo ereditato; il cliente solo
    /// <c>ReadAndExecute</c> su questa cartella (attraversamento verso <c>media</c>), non ereditato.
    /// </summary>
    public static DirectorySecurity TraversableAcl(SecurityIdentifier? clientSid)
    {
        var security = AgentAcl();
        if (clientSid is not null)
        {
            security.AddAccessRule(new FileSystemAccessRule(clientSid, FileSystemRights.ReadAndExecute, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
        }

        return security;
    }

    /// <summary>ACL di <c>Agent</c> (piano 036): solo SYSTEM e Administrators, controllo completo ereditato.</summary>
    public static DirectorySecurity AgentAcl()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { LocalSystem, Administrators })
        {
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, ToChildren, PropagationFlags.None, AccessControlType.Allow));
        }

        return security;
    }

    /// <summary>
    /// Radice e <c>Agent</c>. Cartella non sicura → <see cref="AgentStartupException"/> (codice 3, <c>DataDirectoryUnsafe</c>);
    /// <c>Agent</c> esistente con ACL accessibile a gruppi ampi → codice 3 (<c>DataDirectoryAclTooBroad</c>, piano 036) senza
    /// riapplicare l'ACL.
    /// </summary>
    public void PrepareDataDirectories()
    {
        var clientSid = _accounts.TryResolveClientSid();
        var folders = new[]
        {
            (Path: RootDirectory, Expected: TraversableAcl(clientSid), IsAgent: false),
            (Path: DataDirectory, Expected: AgentAcl(), IsAgent: true),
        };

        // Prima si verificano tutte le cartelle esistenti, poi si crea o si corregge: nessuna modifica se una non e' sicura.
        foreach (var folder in folders)
        {
            if (Inspect(folder.Path) is { } reason)
            {
                AgentLog.DataDirectoryUnsafe(_logger, folder.Path, reason);
                throw new AgentStartupException(AgentExitCodes.InvalidConfiguration, "Cartella dei dati non sicura.");
            }
        }

        foreach (var folder in folders)
        {
            if (Secure(folder.Path, folder.Expected, folder.IsAgent) is { } reason)
            {
                AgentLog.DataDirectoryUnsafe(_logger, folder.Path, reason);
                throw new AgentStartupException(AgentExitCodes.InvalidConfiguration, "Cartella dei dati non sicura.");
            }
        }
    }

    /// <summary>
    /// <c>Cache</c> e <c>media</c> (da chiamare dopo <see cref="PrepareDataDirectories"/>). <see langword="false"/> se una delle
    /// due non e' sicura: nessuna modifica, motivo nel log (<c>CacheDirectoryUnsafe</c>), le immagini non sono disponibili (Q89).
    /// </summary>
    public bool PrepareCacheDirectories(SecurityIdentifier? clientSid)
    {
        var folders = new[]
        {
            (Path: CacheDirectory, Expected: TraversableAcl(clientSid)),
            (Path: MediaDirectory, Expected: MediaFolderAcl.Build(clientSid)),
        };

        foreach (var folder in folders)
        {
            if (Inspect(folder.Path) is { } reason)
            {
                AgentLog.CacheDirectoryUnsafe(_logger, folder.Path, reason);
                return false;
            }
        }

        foreach (var folder in folders)
        {
            if (Secure(folder.Path, folder.Expected, isAgent: false) is { } reason)
            {
                AgentLog.CacheDirectoryUnsafe(_logger, folder.Path, reason);
                return false;
            }
        }

        return true;
    }

    /// <summary>Crea o verifica una cartella; restituisce il motivo se non e' sicura (e in quel caso non la modifica).</summary>
    private string? Secure(string path, DirectorySecurity expected, bool isAgent)
    {
        if (!_fileSystem.Exists(path))
        {
            try
            {
                // Piano 054, par. 5.3: proprietario SYSTEM esplicito (assegnabile dal token dell'agente senza privilegi).
                _fileSystem.CreateProtected(path, expected, LocalSystem);
            }
            catch (IOException)
            {
                // Un file comparso al suo posto: non e' la cartella dell'agente.
                return UnsafeDirectoryReason.ChangedDuringCreate;
            }

            // Se qualcuno l'ha creata tra il controllo e la creazione, CreateDirectory non applica nulla: si riverifica tutto.
            try
            {
                return Inspect(path) is null && _fileSystem.Exists(path) && _fileSystem.MatchesExpected(path, expected)
                    ? null
                    : UnsafeDirectoryReason.ChangedDuringCreate;
            }
            catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
            {
                // Piano 070 (N-7): cartella sparita tra la creazione e la verifica.
                return UnsafeDirectoryReason.ChangedDuringCreate;
            }
        }

        if (Inspect(path) is { } reason)
        {
            return reason;
        }

        if (_fileSystem.MatchesExpected(path, expected))
        {
            return null;
        }

        if (isAgent && _acl.GrantsAccessToBroadGroups(path))
        {
            // Piano 036: la cartella con token e journal aperta a gruppi ampi non si ripara in silenzio.
            AgentLog.DataDirectoryAclTooBroad(_logger, path);
            throw new AgentStartupException(AgentExitCodes.InvalidConfiguration, "ACL della cartella dei dati troppo larga.");
        }

        _fileSystem.ApplyProtected(path, expected);
        return null;
    }

    /// <summary>Motivo per cui una cartella esistente non e' sicura, o <see langword="null"/> (assente o sicura). Nessuna modifica.</summary>
    private string? Inspect(string path)
    {
        if (!_fileSystem.Exists(path))
        {
            return null;
        }

        if (_fileSystem.IsReparsePoint(path))
        {
            return UnsafeDirectoryReason.ReparsePoint;
        }

        if (!_fileSystem.IsDirectory(path))
        {
            return UnsafeDirectoryReason.NotADirectory;
        }

        var owner = _fileSystem.GetOwner(path);
        return owner is not null && (owner.Equals(LocalSystem) || owner.Equals(Administrators)) ? null : UnsafeDirectoryReason.UntrustedOwner;
    }

    private static string TrimEnd(string path) =>
        path.Length > 3 ? path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : path;
}
