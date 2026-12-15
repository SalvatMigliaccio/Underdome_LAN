# Interop

Unica cartella (namespace `Underdome.Agent.Interop`) ammessa per i P/Invoke dell'agente (piano 036, par. 5.7; AG-11, AG-12).

- Un file per DLL, solo `LibraryImport`.
- Ogni import deve comparire nell'elenco chiuso `tests/Underdome.Agent.Tests/NativeApiAllowlist.cs`, aggiunto solo dal piano che lo prevede esplicitamente.
- Vietati per sempre: `SetWindowsHookEx`, `ReadProcessMemory`, `WriteProcessMemory`, `CreateRemoteThread`, `VirtualAllocEx`, driver e overlay sopra i giochi.
