using System.Runtime.InteropServices;

namespace Underdome.Agent.Interop;

/// <summary>Import di <c>userenv.dll</c>: ambiente dell'utente cliente per il processo avviato (piano 040).</summary>
// Req: SC-01
internal static partial class UserEnv
{
    [LibraryImport("userenv.dll", EntryPoint = "CreateEnvironmentBlock", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CreateEnvironmentBlock(out IntPtr environment, SafeKernelHandle token, [MarshalAs(UnmanagedType.Bool)] bool inherit);

    [LibraryImport("userenv.dll", EntryPoint = "DestroyEnvironmentBlock", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DestroyEnvironmentBlock(IntPtr environment);
}
