using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Underdome.Agent.Interop;

/// <summary>
/// Import di <c>advapi32.dll</c>: token primario dell'utente e avvio di un processo con quel token (piano 040); privilegio di
/// spegnimento del token del servizio e spegnimento di Windows (piano 045); DACL predefinita del token della shell (piano 077).
/// </summary>
// Req: SC-01, AG-12
internal static partial class AdvApi32
{
    internal const uint TokenAssignPrimary = 0x0001;
    internal const uint TokenDuplicate = 0x0002;
    internal const uint TokenQuery = 0x0008;
    internal const uint TokenAdjustDefault = 0x0080;
    internal const uint TokenAdjustSessionId = 0x0100;
    internal const int SecurityImpersonation = 2;
    internal const int TokenPrimary = 1;
    internal const int TokenUserClass = 1;

    /// <summary><c>TokenGroups</c> (piano 077, par. 5.2): gruppi del token della sessione del cliente.</summary>
    internal const int TokenGroupsClass = 2;

    /// <summary><c>TokenDefaultDacl</c> (piano 077, par. 5.1): DACL predefinita del token duplicato per la shell.</summary>
    internal const int TokenDefaultDaclClass = 6;
    internal const uint CreateUnicodeEnvironment = 0x0000_0400;
    internal const uint TokenAdjustPrivileges = 0x0020;
    internal const uint SePrivilegeEnabled = 0x0000_0002;
    internal const int ErrorNotAllAssigned = 1300;

    /// <summary>Pseudo-handle del processo corrente (<c>GetCurrentProcess()</c> restituisce sempre questo valore).</summary>
    internal static readonly IntPtr CurrentProcessPseudoHandle = new(-1);

    [LibraryImport("advapi32.dll", EntryPoint = "DuplicateTokenEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DuplicateTokenEx(
        SafeKernelHandle existingToken,
        uint desiredAccess,
        IntPtr tokenAttributes,
        int impersonationLevel,
        int tokenType,
        out SafeKernelHandle newToken);

    /// <summary>Token di un processo aperto con <c>PROCESS_QUERY_LIMITED_INFORMATION</c>, solo <c>TOKEN_QUERY</c> (piano 041, par. 5.2).</summary>
    [LibraryImport("advapi32.dll", EntryPoint = "OpenProcessToken", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool OpenProcessToken(SafeProcessHandle process, uint desiredAccess, out SafeKernelHandle token);

    /// <summary>Token del processo corrente (pseudo-handle), per il privilegio di spegnimento (piano 045, par. 5.3).</summary>
    [LibraryImport("advapi32.dll", EntryPoint = "OpenProcessToken", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool OpenCurrentProcessToken(IntPtr process, uint desiredAccess, out SafeKernelHandle token);

    /// <summary>LUID di un privilegio per nome (piano 045: solo <c>SeShutdownPrivilege</c>).</summary>
    [LibraryImport("advapi32.dll", EntryPoint = "LookupPrivilegeValueW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool LookupPrivilegeValue(string? systemName, string name, out Luid luid);

    /// <summary>Abilita un privilegio gia' presente nel token del servizio (piano 045).</summary>
    [LibraryImport("advapi32.dll", EntryPoint = "AdjustTokenPrivileges", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool AdjustTokenPrivileges(
        SafeKernelHandle token,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        ref TokenPrivileges newState,
        uint bufferLength,
        IntPtr previousState,
        IntPtr returnLength);

    /// <summary>Spegnimento o riavvio di Windows (piano 045, WL-05); restituisce il codice Win32 (0 = riuscito).</summary>
    [LibraryImport("advapi32.dll", EntryPoint = "InitiateShutdownW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint InitiateShutdown(string? machineName, string? message, uint gracePeriod, uint shutdownFlags, uint reason);

    [LibraryImport("advapi32.dll", EntryPoint = "GetTokenInformation", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetTokenInformation(SafeKernelHandle token, int informationClass, IntPtr information, uint length, out uint returnLength);

    /// <summary>
    /// Piano 077, par. 5.1 (I-1): solo <c>TokenDefaultDacl</c> sul token primario duplicato per la shell, prima di
    /// <c>CreateProcessAsUserW</c>. Unico chiamante <c>NativeSessions.StartProcessAsSessionUser</c>; mai token di altri processi.
    /// </summary>
    [LibraryImport("advapi32.dll", EntryPoint = "SetTokenInformation", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetTokenInformation(SafeKernelHandle token, int informationClass, IntPtr information, uint length);

    [LibraryImport("advapi32.dll", EntryPoint = "CreateProcessAsUserW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool CreateProcessAsUser(
        SafeKernelHandle token,
        char* applicationName,
        char* commandLine,
        IntPtr processAttributes,
        IntPtr threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags,
        IntPtr environment,
        char* currentDirectory,
        ref StartupInfo startupInfo,
        out ProcessInformation processInformation);

    /// <summary><c>STARTUPINFOW</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct StartupInfo
    {
        public int Cb;
        public IntPtr Reserved;
        public IntPtr Desktop;
        public IntPtr Title;
        public int X;
        public int Y;
        public int XSize;
        public int YSize;
        public int XCountChars;
        public int YCountChars;
        public int FillAttribute;
        public int Flags;
        public short ShowWindow;
        public short Reserved2Size;
        public IntPtr Reserved2;
        public IntPtr StdInput;
        public IntPtr StdOutput;
        public IntPtr StdError;
    }

    /// <summary><c>PROCESS_INFORMATION</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessInformation
    {
        public IntPtr Process;
        public IntPtr Thread;
        public int ProcessId;
        public int ThreadId;
    }

    /// <summary>
    /// <c>SECURITY_ATTRIBUTES</c> (piano 069, par. 5.2): descrittore ristretto del processo e del thread della shell, handle
    /// mai ereditabili.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        public int InheritHandle;
    }

    /// <summary><c>TOKEN_DEFAULT_DACL</c> (piano 077): puntatore all'ACL, fissata in memoria dal chiamante.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct TokenDefaultDacl
    {
        public IntPtr DefaultDacl;
    }

    /// <summary><c>LUID</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    /// <summary><c>TOKEN_PRIVILEGES</c> con un solo privilegio.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct TokenPrivileges
    {
        public uint PrivilegeCount;
        public Luid Luid;
        public uint Attributes;
    }
}
