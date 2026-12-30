namespace Underdome.Agent.Tests;

/// <summary>
/// Elenco chiuso definitivo delle API native che l'agente puo' importare (AG-11, AG-12). Aperto vuoto dal piano 036,
/// riempito solo con le voci dichiarate dai piani 040, 041 e 045, chiuso dal piano 047 ed esteso dai piani 071 e 077: coincide esattamente con gli
/// import dell'assembly (un import fuori elenco o una voce non piu' usata fanno fallire <see cref="ArchitectureTests"/>).
/// Ogni voce: DLL (minuscolo, con estensione), punto d'ingresso esatto e piano che la giustifica. Mai SetWindowsHookEx,
/// ReadProcessMemory, WriteProcessMemory, CreateRemoteThread, VirtualAllocEx, LoadLibrary in altri processi o API di driver.
/// </summary>
internal static class NativeApiAllowlist
{
    public static IReadOnlySet<(string Dll, string EntryPoint)> Entries { get; } = new HashSet<(string, string)>
    {
        // Piano 040, par. 5.5: sessione del cliente, avvio come utente, percorso dell'immagine.
        ("kernel32.dll", "WTSGetActiveConsoleSessionId"), // Req: AG-12 - piano 040, sessione attiva della console
        ("kernel32.dll", "OpenProcess"), // Req: AG-12 - piano 040 (diritti chiusi: QueryLimitedInformation, Synchronize, Terminate dal 045; Query|Synchronize combinati dal 069)
        ("kernel32.dll", "QueryFullProcessImageNameW"), // Req: AG-12 - piano 040/044, percorso dell'immagine (Q64)
        ("kernel32.dll", "CloseHandle"), // Req: AG-12 - piano 040
        ("wtsapi32.dll", "WTSQueryUserToken"), // Req: AG-12 - piano 040, token dell'utente della sessione
        ("wtsapi32.dll", "WTSQuerySessionInformationW"), // Req: AG-12 - piano 040, nome utente della sessione
        ("wtsapi32.dll", "WTSFreeMemory"), // Req: AG-12 - piano 040
        ("advapi32.dll", "DuplicateTokenEx"), // Req: AG-12 - piano 040, token primario per CreateProcessAsUser
        ("advapi32.dll", "CreateProcessAsUserW"), // Req: AG-12 - piano 040, shell e voci del catalogo nella sessione del cliente
        ("advapi32.dll", "GetTokenInformation"), // Req: AG-12 - piano 040/041, utente e livello del token
        ("userenv.dll", "CreateEnvironmentBlock"), // Req: AG-12 - piano 040, ambiente dell'utente
        ("userenv.dll", "DestroyEnvironmentBlock"), // Req: AG-12 - piano 040

        // Piano 041, par. 5.2 e 5.8: verifica del chiamante della pipe della shell (processo, sessione, utente del token).
        ("kernel32.dll", "GetNamedPipeClientProcessId"), // Req: AG-12 - piano 041
        ("kernel32.dll", "ProcessIdToSessionId"), // Req: AG-12 - piano 041 (e 069, sessione della shell da adottare)
        ("advapi32.dll", "OpenProcessToken"), // Req: AG-12 - piano 041 (e 045, token del processo dell'agente; 069, utente della shell da adottare)

        // Piano 045, par. 5.4: terminazione dei processi del cliente rimasti dopo WM_CLOSE (solo AppCloser) e spegnimento
        // ordinato (solo WindowsPowerApi, registrata solo con SessionMode = Wts).
        ("kernel32.dll", "TerminateProcess"), // Req: AG-12 - piano 045, solo AppCloser
        ("advapi32.dll", "InitiateShutdownW"), // Req: AG-12 - piano 045, solo NativePower
        ("advapi32.dll", "AdjustTokenPrivileges"), // Req: AG-12 - piano 045, SeShutdownPrivilege dell'agente
        ("advapi32.dll", "LookupPrivilegeValueW"), // Req: AG-12 - piano 045

        // Piano 071, par. 5.7: profilo usa-e-getta (logout di tutte le sessioni del cliente, eliminazione del profilo). Solo
        // WindowsWtsSessions e WindowsProfileApi, registrate solo con SessionMode = Wts.
        ("wtsapi32.dll", "WTSEnumerateSessionsW"), // Req: AG-12 - piano 071, sessioni del cliente anche disconnesse
        ("wtsapi32.dll", "WTSLogoffSession"), // Req: AG-12 - piano 071, logout del cliente a fine sessione
        ("userenv.dll", "DeleteProfileW"), // Req: AG-12 - piano 071, eliminazione del profilo del cliente

        // Piano 077, par. 5.1-5.2 (I-1, I-2): DACL predefinita del token duplicato per la shell (solo NativeSessions) e gruppi
        // locali dell'utente cliente (sola lettura, solo NativeLocalGroups tramite NativeLocalGroupReader, registrato solo in Wts).
        ("advapi32.dll", "SetTokenInformation"), // Req: AG-12 - piano 077, solo TokenDefaultDacl sul token della shell
        ("netapi32.dll", "NetUserGetLocalGroups"), // Req: AG-12 - piano 077, gruppi locali del cliente
        ("netapi32.dll", "NetApiBufferFree"), // Req: AG-12 - piano 077
    };
}
