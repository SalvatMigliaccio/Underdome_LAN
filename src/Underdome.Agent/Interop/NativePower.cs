using System.Runtime.InteropServices;

namespace Underdome.Agent.Interop;

/// <summary>
/// Spegnimento e riavvio di Windows con le API standard (piano 045, par. 5.3; WL-05): abilitazione di <c>SeShutdownPrivilege</c>
/// nel token del servizio e <c>InitiateShutdownW</c>. Usato <b>solo</b> da <c>Power.WindowsPowerApi</c>, registrato solo con
/// <c>SessionMode = Wts</c> (verifica nei test di architettura): sul PC di sviluppo non e' mai raggiungibile.
/// </summary>
// Req: WL-05, AG-12
internal static class NativePower
{
    private const string ShutdownPrivilege = "SeShutdownPrivilege";

    /// <summary>Abilita <c>SeShutdownPrivilege</c> nel token del processo; restituisce il codice Win32 (0 = riuscito).</summary>
    public static int EnableShutdownPrivilege()
    {
        if (!AdvApi32.OpenCurrentProcessToken(AdvApi32.CurrentProcessPseudoHandle, AdvApi32.TokenAdjustPrivileges | AdvApi32.TokenQuery, out var token))
        {
            var error = Marshal.GetLastPInvokeError();
            token.Dispose();
            return error;
        }

        using (token)
        {
            if (!AdvApi32.LookupPrivilegeValue(null, ShutdownPrivilege, out var luid))
            {
                return Marshal.GetLastPInvokeError();
            }

            var privileges = new AdvApi32.TokenPrivileges { PrivilegeCount = 1, Luid = luid, Attributes = AdvApi32.SePrivilegeEnabled };
            if (!AdvApi32.AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero))
            {
                return Marshal.GetLastPInvokeError();
            }

            // Riuscita parziale: il token non ha il privilegio (es. non e' il servizio SYSTEM).
            var last = Marshal.GetLastPInvokeError();
            return last == AdvApi32.ErrorNotAllAssigned ? last : 0;
        }
    }

    /// <summary><c>InitiateShutdownW</c> sul computer locale, senza messaggio; restituisce il codice Win32 (0 = riuscito).</summary>
    public static int InitiateShutdown(uint gracePeriodSeconds, uint flags, uint reason) =>
        (int)AdvApi32.InitiateShutdown(null, null, gracePeriodSeconds, flags, reason);
}
