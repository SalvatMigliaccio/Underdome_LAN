namespace Underdome.Shell.Tests;

/// <summary>
/// Elenco chiuso definitivo delle API native che la shell puo' importare (piano 042, par. 5.8, chiuso dal piano 047;
/// AG-11, AG-12): coincide esattamente con gli import dell'assembly, un import fuori elenco o una voce non piu' usata fanno
/// fallire <see cref="ShellArchitectureTests"/>. Ogni voce: DLL (minuscolo, con estensione) e punto d'ingresso esatto. Mai SetWindowsHookEx, RegisterHotKey, SetWinEventHook,
/// SendInput, keybd_event, ReadProcessMemory, WriteProcessMemory, CreateRemoteThread o API di driver.
/// </summary>
internal static class NativeApiAllowlist
{
    public static IReadOnlySet<(string Dll, string EntryPoint)> Entries { get; } = new HashSet<(string, string)>
    {
        // Primo piano ed elenco delle finestre (Q61), WM_CLOSE per la chiusura ordinata (Q73).
        ("user32.dll", "GetForegroundWindow"), // Req: AG-12 - piano 042, app in primo piano (Q61)
        ("user32.dll", "GetWindowThreadProcessId"), // Req: AG-12 - piano 042
        ("user32.dll", "EnumWindows"), // Req: AG-12 - piano 042, finestre da chiudere (Q73)
        ("user32.dll", "IsWindowVisible"), // Req: AG-12 - piano 042
        ("user32.dll", "PostMessageW"), // Req: AG-12 - piano 042, solo WM_CLOSE da RequestClose

        // Verifica del server della pipe e sessione dei processi.
        ("kernel32.dll", "GetNamedPipeServerProcessId"), // Req: AG-12 - piano 042, verifica del server della pipe
        ("kernel32.dll", "ProcessIdToSessionId"), // Req: AG-12 - piano 042
        ("kernel32.dll", "OpenProcess"), // Req: AG-12 - piano 042, solo PROCESS_QUERY_LIMITED_INFORMATION
        ("kernel32.dll", "QueryFullProcessImageNameW"), // Req: AG-12 - piano 042
        ("kernel32.dll", "CloseHandle"), // Req: AG-12 - piano 042
    };
}
