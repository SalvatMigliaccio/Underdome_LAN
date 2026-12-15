using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Underdome.Shell.Interop;

/// <summary>
/// Import di <c>kernel32.dll</c> (elenco chiuso <c>NativeApiAllowlist</c>; piano 042, par. 5.4 e 5.8): processo del
/// server della pipe, sessione di un processo, percorso dell'immagine. <c>OpenProcess</c> è privato e si usa solo con
/// <c>PROCESS_QUERY_LIMITED_INFORMATION</c>: mai diritti sulla memoria o sui thread di altri processi (AG-11).
/// </summary>
// Req: AG-11, AG-12, SC-01
internal static unsafe partial class Kernel32
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    /// <summary>Processo che ha creato la named pipe a cui la shell è collegata.</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "GetNamedPipeServerProcessId", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

    /// <summary>Sessione Windows di un processo.</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "ProcessIdToSessionId", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ProcessIdToSessionId(uint processId, out uint sessionId);

    /// <summary>Unico modo di aprire un processo: solo <c>PROCESS_QUERY_LIMITED_INFORMATION</c> (percorso dell'immagine).</summary>
    internal static SafeProcessQueryHandle OpenProcessForQuery(int processId) =>
        OpenProcess(ProcessQueryLimitedInformation, inheritHandle: false, (uint)processId);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool QueryFullProcessImageName(SafeProcessQueryHandle process, uint flags, char* buffer, ref uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "CloseHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CloseHandle(IntPtr handle);

    [LibraryImport("kernel32.dll", EntryPoint = "OpenProcess", SetLastError = true)]
    private static partial SafeProcessQueryHandle OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);
}

/// <summary>Handle di processo aperto solo in interrogazione, chiuso con <c>CloseHandle</c>.</summary>
internal sealed class SafeProcessQueryHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafeProcessQueryHandle()
        : base(ownsHandle: true)
    {
    }

    protected override bool ReleaseHandle() => Kernel32.CloseHandle(handle);
}
