namespace Underdome.Agent.Tests;

/// <summary>
/// Elenco chiuso delle API native che l'agente puo' importare (AG-11, AG-12; piano 036, par. 5.7). Vuoto nel piano 036:
/// i piani 040-045 aggiungono solo le voci elencate esplicitamente nel proprio paragrafo, il 047 lo chiude.
/// Ogni voce: DLL (minuscolo, con estensione) e punto d'ingresso esatto. Mai SetWindowsHookEx, ReadProcessMemory,
/// WriteProcessMemory, CreateRemoteThread, VirtualAllocEx, LoadLibrary in altri processi o API di driver.
/// </summary>
internal static class NativeApiAllowlist
{
    public static IReadOnlySet<(string Dll, string EntryPoint)> Entries { get; } = new HashSet<(string, string)>();
}
