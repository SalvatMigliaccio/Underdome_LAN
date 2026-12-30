namespace Underdome.Contracts.Shell;

/// <summary>
/// Elenchi chiusi dei tipi di messaggio che la shell può inoltrare tra frontend e agente (AG-07; piano 034, par. 5.1).
/// Solo dati: il filtro lo applicano shell e agente.
/// </summary>
// Req: AG-07
public static class ShellMessageRouting
{
    /// <summary>Messaggi che il frontend può mandare all'agente tramite la shell.</summary>
    public static readonly IReadOnlyList<string> FrontendToAgentTypes =
    [
        ShellMessageTypes.GetSnapshot,
        ShellMessageTypes.RequestAccess,
        ShellMessageTypes.CancelAccessRequest,
        ShellMessageTypes.LaunchItem,
        ShellMessageTypes.CloseItem,
        ShellMessageTypes.EndSession,
        ShellMessageTypes.CallStaff,
    ];

    /// <summary>Messaggi dell'agente che la shell inoltra al frontend.</summary>
    public static readonly IReadOnlyList<string> AgentToFrontendTypes =
    [
        ShellMessageTypes.Result,
        ShellMessageTypes.Snapshot,
        ShellMessageTypes.StateChanged,
        ShellMessageTypes.SessionTick,
        ShellMessageTypes.CatalogChanged,
        ShellMessageTypes.LaunchProgress,
        ShellMessageTypes.ForegroundChanged,
        ShellMessageTypes.ShowMessage,
        ShellMessageTypes.AccessRequestChanged,
        ShellMessageTypes.ConnectivityChanged,
    ];

    /// <summary>Messaggi che restano tra shell e agente (o vanno solo dalla shell al frontend): mai inoltrati.</summary>
    public static readonly IReadOnlyList<string> ShellOnlyTypes =
    [
        ShellMessageTypes.ShellHello,
        ShellMessageTypes.ForegroundReport,
        ShellMessageTypes.CloseWindows,
        ShellMessageTypes.CloseWindowsDone,
        ShellMessageTypes.ShellInfo,
        ShellMessageTypes.AgentLinkChanged,
    ];
}
