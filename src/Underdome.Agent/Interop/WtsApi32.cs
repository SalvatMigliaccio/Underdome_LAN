using System.Runtime.InteropServices;

namespace Underdome.Agent.Interop;

/// <summary>
/// Import di <c>wtsapi32.dll</c>: sessioni e token dell'utente della sessione (piano 040; solo servizio SYSTEM); elenco delle
/// sessioni e logout del cliente per la pulizia (piano 071).
/// </summary>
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

    /// <summary>Piano 071: elenco delle sessioni della macchina (<c>WTS_SESSION_INFOW</c>, liberato con <c>WTSFreeMemory</c>).</summary>
    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSEnumerateSessionsW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool WTSEnumerateSessions(IntPtr server, uint reserved, uint version, out IntPtr sessionInfo, out uint count);

    /// <summary>Piano 071: logout di una sessione del cliente; con <paramref name="wait"/> attende la fine del logout.</summary>
    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSLogoffSession", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool WTSLogoffSession(IntPtr server, uint sessionId, [MarshalAs(UnmanagedType.Bool)] bool wait);

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSFreeMemory")]
    internal static partial void WTSFreeMemory(IntPtr memory);

    /// <summary><c>WTS_SESSION_INFOW</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SessionInfo
    {
        public uint SessionId;
        public IntPtr WinStationName;
        public int State;
    }
}
