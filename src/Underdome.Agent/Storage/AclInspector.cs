using System.Security.AccessControl;
using System.Security.Principal;

namespace Underdome.Agent.Storage;

/// <summary>Creazione e verifica dell'ACL della cartella dei dati (piano 036, par. 5.2). Interfaccia per i test.</summary>
// Req: SC-01, SC-13
internal interface IAclInspector
{
    /// <summary>Crea la cartella con l'ACL esplicita senza ereditarieta': controllo completo solo a SYSTEM e Administrators.</summary>
    void CreateRestricted(string path);

    /// <summary>Vero se Users, Authenticated Users, Everyone o INTERACTIVE hanno un qualunque accesso (esplicito o ereditato).</summary>
    bool GrantsAccessToBroadGroups(string path);
}

/// <summary>Implementazione con le API .NET standard (<see cref="DirectorySecurity"/>), nessun P/Invoke.</summary>
internal sealed class WindowsAclInspector : IAclInspector
{
    private const InheritanceFlags ToChildren = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    private static readonly SecurityIdentifier[] BroadGroups =
    [
        new(WellKnownSidType.BuiltinUsersSid, null),
        new(WellKnownSidType.AuthenticatedUserSid, null),
        new(WellKnownSidType.WorldSid, null),
        new(WellKnownSidType.InteractiveSid, null),
    ];

    public void CreateRestricted(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[]
        {
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
        })
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid, FileSystemRights.FullControl, ToChildren, PropagationFlags.None, AccessControlType.Allow));
        }

        // Nessun istante con l'ACL ereditata: la cartella nasce gia' ristretta.
        new DirectoryInfo(path).Create(security);
    }

    public bool GrantsAccessToBroadGroups(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        FileSystemSecurity security = File.Exists(path)
            ? new FileInfo(path).GetAccessControl()
            : new DirectoryInfo(path).GetAccessControl();
        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
        foreach (FileSystemAccessRule rule in rules)
        {
            if (rule.AccessControlType == AccessControlType.Allow
                && rule.IdentityReference is SecurityIdentifier sid
                && BroadGroups.Contains(sid)
                && rule.FileSystemRights != 0)
            {
                return true;
            }
        }

        return false;
    }
}
