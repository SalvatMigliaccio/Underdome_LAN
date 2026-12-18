using System.Runtime.InteropServices;

namespace Underdome.Agent.Tests.Architecture;

/// <summary>
/// Sonda per la prova di regressione dei test di architettura (piano 047, par. 7, criterio 1): un import vietato
/// dichiarato solo qui, nell'assembly dei test, per verificare che <see cref="Underdome.Tests.Architecture.NativeImportInspector"/>
/// lo veda e lo segnali. Non viene mai chiamato e non esiste nell'agente o nella shell.
/// </summary>
// Req: AG-11 - sonda di test, mai invocata; il divieto vale per src/Underdome.Agent e src/Underdome.Shell.
internal static partial class ForbiddenImportProbe
{
    [LibraryImport("user32", EntryPoint = "SetWindowsHookExW")]
    internal static partial IntPtr NeverCalledHookImport(int hookId, IntPtr callback, IntPtr module, uint threadId);
}
