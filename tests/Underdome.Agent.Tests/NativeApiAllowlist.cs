namespace Underdome.Agent.Tests;

/// <summary>
/// Elenco chiuso delle API native che l'agente puo' importare (AG-11, AG-12; piano 036, par. 5.7). Vuoto nel piano 036:
/// i piani 040-045 aggiungono solo le voci elencate esplicitamente nel proprio paragrafo, il 047 lo chiude.
/// Ogni voce: DLL (minuscolo, con estensione) e punto d'ingresso esatto. Mai SetWindowsHookEx, ReadProcessMemory,
/// WriteProcessMemory, CreateRemoteThread, VirtualAllocEx, LoadLibrary in altri processi o API di driver.
/// </summary>
internal static class NativeApiAllowlist
{
    public static IReadOnlySet<(string Dll, string EntryPoint)> Entries { get; } = new HashSet<(string, string)>
    {
        // Piano 040, par. 5.5: sessione del cliente, avvio come utente, percorso dell'immagine (solo le voci usate;
        // ProcessIdToSessionId e OpenProcessToken, ammessi dal piano, non servono e restano fuori).
        ("kernel32.dll", "WTSGetActiveConsoleSessionId"),
        ("kernel32.dll", "OpenProcess"),
        ("kernel32.dll", "QueryFullProcessImageNameW"),
        ("kernel32.dll", "CloseHandle"),
        ("wtsapi32.dll", "WTSQueryUserToken"),
        ("wtsapi32.dll", "WTSQuerySessionInformationW"),
        ("wtsapi32.dll", "WTSFreeMemory"),
        ("advapi32.dll", "DuplicateTokenEx"),
        ("advapi32.dll", "CreateProcessAsUserW"),
        ("advapi32.dll", "GetTokenInformation"),
        ("userenv.dll", "CreateEnvironmentBlock"),
        ("userenv.dll", "DestroyEnvironmentBlock"),

        // Piano 041, par. 5.2 e 5.8: verifica del chiamante della pipe della shell (processo, sessione, utente del token).
        ("kernel32.dll", "GetNamedPipeClientProcessId"),
        ("kernel32.dll", "ProcessIdToSessionId"),
        ("advapi32.dll", "OpenProcessToken"),

        // Piano 045, par. 5.4: terminazione dei processi del cliente rimasti dopo WM_CLOSE (solo AppCloser) e spegnimento
        // ordinato (solo WindowsPowerApi, registrata solo con SessionMode = Wts).
        ("kernel32.dll", "TerminateProcess"),
        ("advapi32.dll", "InitiateShutdownW"),
        ("advapi32.dll", "AdjustTokenPrivileges"),
        ("advapi32.dll", "LookupPrivilegeValueW"),
    };
}
