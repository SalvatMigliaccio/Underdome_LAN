using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Underdome.Server.Tests.Support;

/// <summary>Apre l'ACL di file o cartelle di prova a <c>BUILTIN\Users</c> (D-31). Solo percorsi in <c>%TEMP%</c>.</summary>
[SupportedOSPlatform("windows")]
public static class AclHelpers
{
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    public static void GrantUsersRead(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.GetFullPath(path).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Le ACL si cambiano solo in %TEMP%.");
        }

        if (File.Exists(path))
        {
            var file = new FileInfo(path);
            var security = file.GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.Read, AccessControlType.Allow));
            file.SetAccessControl(security);
        }
        else
        {
            var directory = new DirectoryInfo(path);
            var security = directory.GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(
                Users, FileSystemRights.Read, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            directory.SetAccessControl(security);
        }
    }
}
