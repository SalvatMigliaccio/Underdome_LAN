namespace Underdome.Shell.Tests;

/// <summary>
/// Elenco chiuso delle API native che la shell puo' importare (piano 042, par. 5.8; AG-11, AG-12). Ogni voce: DLL
/// (minuscolo, con estensione) e punto d'ingresso esatto. Mai SetWindowsHookEx, RegisterHotKey, SetWinEventHook,
/// SendInput, keybd_event, ReadProcessMemory, WriteProcessMemory, CreateRemoteThread o API di driver.
/// </summary>
internal static class NativeApiAllowlist
{
    public static IReadOnlySet<(string Dll, string EntryPoint)> Entries { get; } = new HashSet<(string, string)>
    {
        // Primo piano ed elenco delle finestre (Q61), WM_CLOSE per la chiusura ordinata (Q73).
        ("user32.dll", "GetForegroundWindow"),
        ("user32.dll", "GetWindowThreadProcessId"),
        ("user32.dll", "EnumWindows"),
        ("user32.dll", "IsWindowVisible"),
        ("user32.dll", "PostMessageW"),

        // Verifica del server della pipe e sessione dei processi.
        ("kernel32.dll", "GetNamedPipeServerProcessId"),
        ("kernel32.dll", "ProcessIdToSessionId"),
        ("kernel32.dll", "OpenProcess"),
        ("kernel32.dll", "QueryFullProcessImageNameW"),
        ("kernel32.dll", "CloseHandle"),
    };
}
