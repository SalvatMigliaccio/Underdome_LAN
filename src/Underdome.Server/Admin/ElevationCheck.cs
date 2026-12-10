using System.Security.Principal;

namespace Underdome.Server.Admin;

/// <summary>Il processo ha i privilegi di amministratore? Interfaccia per poterlo simulare nei test.</summary>
public interface IElevationCheck
{
    bool IsElevated();
}

/// <summary>Controllo reale: con UAC un amministratore non elevato non ha il ruolo Administrators nel token.</summary>
// Req: SC-13 (D-29: la riga di comando admin solo da amministratore di Windows)
public sealed class WindowsElevationCheck : IElevationCheck
{
    public bool IsElevated()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
