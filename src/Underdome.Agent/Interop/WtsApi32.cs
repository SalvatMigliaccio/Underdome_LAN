using System.Runtime.InteropServices;

namespace Underdome.Agent.Interop;

/// <summary>Import di <c>wtsapi32.dll</c>: sessioni e token dell'utente della sessione (piano 040; solo servizio SYSTEM).</summary>
// Req: AG-12, SC-01
internal static partial class WtsApi32
{
    /// <summary><c>WTS_CURRENT_SERVER_HANDLE</c>.</summary>
    internal static readonly IntPtr CurrentServer = IntPtr.Zero;

    internal const int WtsUserName = 5;
    internal const int WtsDomainName = 7;

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSQueryUserToken", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool WTSQueryUserToken(uint sessionId, out SafeKernelHandle token);

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool WTSQuerySessionInformation(IntPtr server, uint sessionId, int infoClass, out IntPtr buffer, out uint bytesReturned);

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSFreeMemory")]
    internal static partial void WTSFreeMemory(IntPtr memory);
}
