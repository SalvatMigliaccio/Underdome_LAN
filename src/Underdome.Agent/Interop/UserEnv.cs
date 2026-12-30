using System.Runtime.InteropServices;

namespace Underdome.Agent.Interop;

/// <summary>
/// Import di <c>userenv.dll</c>: ambiente dell'utente cliente per il processo avviato (piano 040); eliminazione del profilo del
/// cliente a fine sessione (piano 071, solo da <see cref="NativeProfiles"/>).
/// </summary>
// Req: SC-01
internal static partial class UserEnv
{
    [LibraryImport("userenv.dll", EntryPoint = "CreateEnvironmentBlock", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CreateEnvironmentBlock(out IntPtr environment, SafeKernelHandle token, [MarshalAs(UnmanagedType.Bool)] bool inherit);

    [LibraryImport("userenv.dll", EntryPoint = "DestroyEnvironmentBlock", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DestroyEnvironmentBlock(IntPtr environment);

    /// <summary>Piano 071: elimina profilo, cartella e chiave <c>ProfileList</c> dell'utente (serve SYSTEM, utente disconnesso).</summary>
    [LibraryImport("userenv.dll", EntryPoint = "DeleteProfileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DeleteProfile(string sidString, string? profilePath, string? computerName);
}
