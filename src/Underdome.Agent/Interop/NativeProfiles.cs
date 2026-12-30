using System.Runtime.InteropServices;

namespace Underdome.Agent.Interop;

/// <summary>
/// Eliminazione del profilo del cliente (piano 071, passo <c>DeleteClientProfile</c>): unico chiamante di
/// <see cref="UserEnv.DeleteProfile"/>, usato solo da <c>WindowsProfileApi</c>, registrata solo con <c>SessionMode = Wts</c>.
/// </summary>
// Req: SC-07, AG-12
internal static class NativeProfiles
{
    /// <summary><c>DeleteProfileW(sid, profilePath, NULL)</c>: codice Win32, 0 = riuscito.</summary>
    public static int DeleteProfile(string sid, string profilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sid);
        ArgumentException.ThrowIfNullOrWhiteSpace(profilePath);
        return UserEnv.DeleteProfile(sid, profilePath, null) ? 0 : Marshal.GetLastPInvokeError();
    }
}
