using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Underdome.Agent.Interop;

/// <summary>
/// Diritti con cui l'agente puo' aprire un processo: elenco chiuso (piano 040, par. 5.3 e 5.5; AG-11). Mai
/// diritti di lettura o scrittura della memoria o di accesso completo. <c>QueryLimitedInformation</c> e <c>Synchronize</c>
/// si possono combinare (piano 069, par. 5.3: adozione della shell con un solo handle); <c>Terminate</c> (piano 045) resta
/// separato e non combinabile, e lo usa solo <c>Closing.AppCloser</c> (verifica nei test di architettura).
/// </summary>
// Req: AG-11, AG-12
[Flags]
internal enum ProcessAccessRight
{
    /// <summary>Nessun diritto: rifiutato da <see cref="Kernel32.OpenProcess"/>.</summary>
    None = 0,

    /// <summary><c>PROCESS_QUERY_LIMITED_INFORMATION</c>: percorso dell'immagine, sessione, token in sola lettura.</summary>
    QueryLimitedInformation = 1,

    /// <summary><c>SYNCHRONIZE</c>: attesa dell'uscita.</summary>
    Synchronize = 2,

    /// <summary><c>PROCESS_TERMINATE</c>: solo la chiusura forzata delle applicazioni del cliente (piano 045, Q64). Mai combinato.</summary>
    Terminate = 4,
}

/// <summary>Import di <c>kernel32.dll</c> (elenco chiuso <c>NativeApiAllowlist</c>, piano 040).</summary>
// Req: AG-11, AG-12
internal static partial class Kernel32
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint Synchronize = 0x0010_0000;
    private const uint ProcessTerminate = 0x0001;

    /// <summary>Nessuna sessione collegata alla console.</summary>
    internal const uint NoConsoleSession = 0xFFFF_FFFF;

    [LibraryImport("kernel32.dll", EntryPoint = "WTSGetActiveConsoleSessionId")]
    internal static partial uint WTSGetActiveConsoleSessionId();

    /// <summary>
    /// Unico modo di aprire un processo: solo con i diritti dell'elenco chiuso <see cref="ProcessAccessRight"/>
    /// (<c>QueryLimitedInformation</c> e <c>Synchronize</c> combinabili, <c>Terminate</c> da solo; piano 069, par. 5.3).
    /// </summary>
    internal static SafeProcessHandle OpenProcess(int processId, ProcessAccessRight rights)
    {
        uint access;
        if (rights == ProcessAccessRight.Terminate)
        {
            access = ProcessTerminate;
        }
        else
        {
            const ProcessAccessRight combinable = ProcessAccessRight.QueryLimitedInformation | ProcessAccessRight.Synchronize;
            if (rights == ProcessAccessRight.None || (rights & ~combinable) != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(rights));
            }

            access = (rights.HasFlag(ProcessAccessRight.QueryLimitedInformation) ? ProcessQueryLimitedInformation : 0)
                | (rights.HasFlag(ProcessAccessRight.Synchronize) ? Synchronize : 0);
        }

        return OpenProcessNative(access, inheritHandle: false, (uint)processId);
    }

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, char* buffer, ref uint size);

    /// <summary>Processo client di una named pipe del server (piano 041, par. 5.2).</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "GetNamedPipeClientProcessId", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

    /// <summary>Sessione Windows di un processo (piano 041, par. 5.2; ammessa dal piano 040).</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "ProcessIdToSessionId", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ProcessIdToSessionId(uint processId, out uint sessionId);

    /// <summary>Terminazione di un processo aperto con <see cref="ProcessAccessRight.Terminate"/> (piano 045, Q64).</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "TerminateProcess", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool TerminateProcess(SafeProcessHandle process, uint exitCode);

    [LibraryImport("kernel32.dll", EntryPoint = "CloseHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CloseHandle(IntPtr handle);

    // Privato: si passa solo da OpenProcess(int, ProcessAccessRight).
    [LibraryImport("kernel32.dll", EntryPoint = "OpenProcess", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcessNative(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);
}
