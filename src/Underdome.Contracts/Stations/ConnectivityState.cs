namespace Underdome.Contracts.Stations;

/// <summary>Connettivita' della postazione vista dal server, separata dal ciclo di vita (par. 3).</summary>
// Req: AG-02, PN-05, WL-03
public enum ConnectivityState
{
    Offline = 0,
    Online = 1,
    WakingUp = 2,
}
