using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Underdome.Agent.Interop;

/// <summary>
/// Diritti con cui l'agente puo' aprire un processo: elenco chiuso (piano 040, par. 5.3 e 5.5; AG-11). Mai
/// diritti di lettura o scrittura della memoria o di accesso completo; <c>Terminate</c> lo aggiunge solo il 045.
/// </summary>
// Req: AG-11, AG-12
internal enum ProcessAccessRight
{
    /// <summary><c>PROCESS_QUERY_LIMITED_INFORMATION</c>: percorso dell'immagine.</summary>
    QueryLimitedInformation,

    /// <summary><c>SYNCHRONIZE</c>: attesa dell'uscita.</summary>
    Synchronize,
}

/// <summary>Import di <c>kernel32.dll</c> (elenco chiuso <c>NativeApiAllowlist</c>, piano 040).</summary>
// Req: AG-11, AG-12
internal static partial class Kernel32
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint Synchronize = 0x0010_0000;

    /// <summary>Nessuna sessione collegata alla console.</summary>
    internal const uint NoConsoleSession = 0xFFFF_FFFF;

    [LibraryImport("kernel32.dll", EntryPoint = "WTSGetActiveConsoleSessionId")]
    internal static partial uint WTSGetActiveConsoleSessionId();

    /// <summary>Unico modo di aprire un processo: solo con un diritto dell'elenco chiuso <see cref="ProcessAccessRight"/>.</summary>
    internal static SafeKernelHandle OpenProcess(int processId, ProcessAccessRight right)
    {
        var access = right switch
        {
            ProcessAccessRight.QueryLimitedInformation => ProcessQueryLimitedInformation,
            ProcessAccessRight.Synchronize => Synchronize,
            _ => throw new ArgumentOutOfRangeException(nameof(right)),
        };
        return OpenProcessNative(access, inheritHandle: false, (uint)processId);
    }

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool QueryFullProcessImageName(SafeKernelHandle process, uint flags, char* buffer, ref uint size);

    /// <summary>Processo client di una named pipe del server (piano 041, par. 5.2).</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "GetNamedPipeClientProcessId", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

    /// <summary>Sessione Windows di un processo (piano 041, par. 5.2; ammessa dal piano 040).</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "ProcessIdToSessionId", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ProcessIdToSessionId(uint processId, out uint sessionId);

    [LibraryImport("kernel32.dll", EntryPoint = "CloseHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CloseHandle(IntPtr handle);

    // Privato: si passa solo da OpenProcess(int, ProcessAccessRight).
    [LibraryImport("kernel32.dll", EntryPoint = "OpenProcess", SetLastError = true)]
    private static partial SafeKernelHandle OpenProcessNative(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);
}
