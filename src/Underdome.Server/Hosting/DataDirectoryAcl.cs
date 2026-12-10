using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Underdome.Server.Hosting;

/// <summary>
/// ACL della cartella dei dati (piano 007, par. 5.4): controllo completo solo a SYSTEM,
/// Administrators e all'identita' del processo (l'account del servizio), senza ereditarieta'.
/// </summary>
// Req: SC-13, regola 5 di CLAUDE.md - i dati (database, certificati, segreti cifrati) non sono leggibili dai clienti.
[SupportedOSPlatform("windows")]
public static class DataDirectoryAcl
{
    private const InheritanceFlags ToChildren = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    // Diritti di lettura: ReadData/ListDirectory (0x1), GENERIC_ALL (0x10000000), GENERIC_READ (0x80000000).
    private const int ReadMask = 0x1 | 0x10000000 | unchecked((int)0x80000000);

    /// <summary>Le identita' che ricevono il controllo completo.</summary>
    public static IReadOnlyList<SecurityIdentifier> AllowedIdentities()
    {
        using var current = WindowsIdentity.GetCurrent();
        var list = new List<SecurityIdentifier>
        {
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null),
        };
        if (current.User is { } user && !list.Contains(user))
        {
            list.Add(user);
        }

        return list;
    }

    /// <summary>Crea la cartella con l'ACL ristretta gia' applicata (nessun istante con l'ACL ereditata).</summary>
    public static void CreateRestricted(string path)
    {
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in AllowedIdentities())
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid, FileSystemRights.FullControl, ToChildren, PropagationFlags.None, AccessControlType.Allow));
        }

        new DirectoryInfo(path).Create(security);
    }

    /// <summary>Vero se l'ACL concede lettura a Users, Authenticated Users o Everyone.</summary>
    public static bool GrantsReadToBroadGroups(string path)
    {
        var broad = new[]
        {
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            new SecurityIdentifier(WellKnownSidType.WorldSid, null),
        };

        var rules = new DirectoryInfo(path).GetAccessControl()
            .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));

        foreach (FileSystemAccessRule rule in rules)
        {
            if (rule.AccessControlType == AccessControlType.Allow
                && rule.IdentityReference is SecurityIdentifier sid
                && broad.Contains(sid)
                && ((int)rule.FileSystemRights & ReadMask) != 0)
            {
                return true;
            }
        }

        return false;
    }
}
