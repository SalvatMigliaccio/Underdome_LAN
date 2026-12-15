using Microsoft.Extensions.Logging;
using Underdome.Agent.Hosting;
using Underdome.Agent.Interop;

namespace Underdome.Agent.Power;

/// <summary>Valori di <c>InitiateShutdownW</c> usati dall'agente (piano 045, par. 5.3).</summary>
// Req: WL-05
internal static class PowerFlags
{
    /// <summary><c>SHUTDOWN_FORCE_OTHERS</c>: chiude le applicazioni delle altre sessioni.</summary>
    public const uint ForceOthers = 0x0000_0001;

    /// <summary><c>SHUTDOWN_RESTART</c>.</summary>
    public const uint Restart = 0x0000_0004;

    /// <summary><c>SHUTDOWN_POWEROFF</c>.</summary>
    public const uint PowerOff = 0x0000_0008;

    /// <summary><c>SHTDN_REASON_MAJOR_OTHER | SHTDN_REASON_FLAG_PLANNED</c>.</summary>
    public const uint PlannedOtherReason = 0x8000_0000;
}

/// <summary>Spegnimento di Windows (finto nei test). Ogni metodo restituisce il codice Win32 (0 = riuscito).</summary>
// Req: WL-05
internal interface IPowerApi
{
    int EnableShutdownPrivilege();

    int InitiateShutdown(uint delaySeconds, uint flags, uint reason);
}

/// <summary>
/// API reali (<see cref="NativePower"/>): registrata <b>solo</b> con <c>SessionMode = Wts</c> (servizio SYSTEM sulla postazione).
/// Unico chiamante di <see cref="NativePower"/> (verifica nei test di architettura).
/// </summary>
// Req: WL-05, AG-12
internal sealed class WindowsPowerApi : IPowerApi
{
    public int EnableShutdownPrivilege() => NativePower.EnableShutdownPrivilege();

    public int InitiateShutdown(uint delaySeconds, uint flags, uint reason) => NativePower.InitiateShutdown(delaySeconds, flags, reason);
}

/// <summary>
/// Spegnimento simulato (<c>SessionMode = CurrentUser</c>, PC di sviluppo; CLAUDE.md regola 6): nessuna chiamata a Windows, solo
/// un avviso nel log. Difesa in profondita': <see cref="PowerCommandHandler"/> in <c>CurrentUser</c> non chiama comunque l'API.
/// </summary>
// Req: WL-05
internal sealed class SimulatedPowerApi : IPowerApi
{
    private readonly ILogger<SimulatedPowerApi> _logger;

    public SimulatedPowerApi(ILogger<SimulatedPowerApi> logger)
    {
        _logger = logger;
    }

    public int EnableShutdownPrivilege() => 0;

    public int InitiateShutdown(uint delaySeconds, uint flags, uint reason)
    {
        AgentLog.PowerSimulated(_logger, (flags & PowerFlags.Restart) != 0 ? "Restart" : "Shutdown");
        return 0;
    }
}
