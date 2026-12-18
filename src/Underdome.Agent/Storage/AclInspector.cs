using System.Security.AccessControl;
using System.Security.Principal;

namespace Underdome.Agent.Storage;

/// <summary>
/// Verifica dell'ACL della cartella dei dati (piano 036, par. 5.2). Interfaccia per i test. La creazione delle cartelle sta in
/// <see cref="ProtectedDirectories"/> (piano 052): mai la creazione dei padri con l'ACL ereditata.
/// </summary>
// Req: SC-01, SC-13
internal interface IAclInspector
{
    /// <summary>Vero se Users, Authenticated Users, Everyone o INTERACTIVE hanno un qualunque accesso (esplicito o ereditato).</summary>
    bool GrantsAccessToBroadGroups(string path);
}

/// <summary>Implementazione con le API .NET standard (<see cref="DirectorySecurity"/>), nessun P/Invoke.</summary>
internal sealed class WindowsAclInspector : IAclInspector
{
    private static readonly SecurityIdentifier[] BroadGroups =
    [
        new(WellKnownSidType.BuiltinUsersSid, null),
        new(WellKnownSidType.AuthenticatedUserSid, null),
        new(WellKnownSidType.WorldSid, null),
        new(WellKnownSidType.InteractiveSid, null),
    ];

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
