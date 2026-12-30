namespace Underdome.SessionHost;

/// <summary>
/// Shell di Winlogon dell'utente cliente (piano 069, par. 5.1; Q112 = A): attende per sempre senza finestre, file, rete,
/// registro, configurazione o log, e muore con il logout. Serve solo a non avviare Esplora risorse; l'agente non lo riconosce
/// ne' lo sorveglia.
/// </summary>
// Req: AG-06, AG-11, SC-01
internal static class Program
{
    private static void Main() => Thread.Sleep(Timeout.Infinite);
}
