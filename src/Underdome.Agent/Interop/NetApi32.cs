using System.Runtime.InteropServices;

namespace Underdome.Agent.Interop;

/// <summary>
/// Import di <c>netapi32.dll</c> (piano 077, par. 5.2, I-2): gruppi locali dell'utente cliente, anche senza sessione (accensione
/// prima dell'accesso automatico, sessione gia' chiusa). Sola lettura degli account locali, nessuna interazione con processi
/// (AG-11 invariato). Unico chiamante <see cref="NativeLocalGroups"/>.
/// </summary>
// Req: SC-01, AG-12
internal static partial class NetApi32
{
    /// <summary><c>NERR_Success</c>.</summary>
    internal const uint Success = 0;

    /// <summary><c>LG_INCLUDE_INDIRECT</c>: anche i gruppi locali ricevuti tramite un gruppo globale.</summary>
    internal const uint IncludeIndirect = 0x0001;

    /// <summary><c>MAX_PREFERRED_LENGTH</c>.</summary>
    internal const uint MaxPreferredLength = 0xFFFF_FFFF;

    [LibraryImport("netapi32.dll", EntryPoint = "NetUserGetLocalGroups", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint NetUserGetLocalGroups(
        string? serverName,
        string userName,
        uint level,
        uint flags,
        out IntPtr buffer,
        uint preferredMaximumLength,
        out uint entriesRead,
        out uint totalEntries);

    [LibraryImport("netapi32.dll", EntryPoint = "NetApiBufferFree")]
    internal static partial uint NetApiBufferFree(IntPtr buffer);
}

/// <summary>Gruppi locali di un utente con <see cref="NetApi32.NetUserGetLocalGroups"/> (piano 077, par. 5.2).</summary>
// Req: SC-01, AG-12
internal static class NativeLocalGroups
{
    /// <summary>
    /// Nomi dei gruppi locali di <paramref name="userName"/> sul computer locale (livello 0, <c>LG_INCLUDE_INDIRECT</c>); nomi
    /// localizzati come li restituisce Windows. <see langword="null"/> se l'API fallisce o l'elenco e' incompleto.
    /// </summary>
    public static IReadOnlyList<string>? GetLocalGroupNames(string userName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        var status = NetApi32.NetUserGetLocalGroups(
            null, userName, 0, NetApi32.IncludeIndirect, out var buffer, NetApi32.MaxPreferredLength, out var read, out var total);
        try
        {
            if (status != NetApi32.Success || read != total)
            {
                return null;
            }

            // LOCALGROUP_USERS_INFO_0 { LPWSTR lgrui0_name; }
            var names = new List<string>((int)read);
            for (var i = 0; i < read; i++)
            {
                var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, i * IntPtr.Size));
                if (string.IsNullOrEmpty(name))
                {
                    return null;
                }

                names.Add(name);
            }

            return names;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                _ = NetApi32.NetApiBufferFree(buffer);
            }
        }
    }
}
