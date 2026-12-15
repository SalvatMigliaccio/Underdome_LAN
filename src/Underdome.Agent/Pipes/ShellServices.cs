using Underdome.Agent.Session;

namespace Underdome.Agent.Pipes;

/// <summary>Avvio di una voce del catalogo per id (contratto della pipe, piano 041 par. 5.4; implementato da <c>Launching.LaunchService</c>, piano 044).</summary>
// Req: AG-07
internal interface ILaunchService
{
    /// <summary>L'id è l'unico dato della shell: comando e matcher si leggono dal catalogo dell'agente (AG-07).</summary>
    Task<ClientActionResult> LaunchAsync(Guid catalogItemId, CancellationToken cancellationToken);
}

/// <summary>Chiusura delle voci in esecuzione (contratto usato dalla pipe, piano 041 par. 5.4; implementato da <c>Closing.AppCloser</c>, piano 045).</summary>
// Req: AG-10
internal interface IAppCloseService
{
    Task<ClientActionResult> CloseItemAsync(Guid catalogItemId, CancellationToken cancellationToken);

    /// <summary>Esito di <c>closeWindows</c> riportato dalla shell.</summary>
    void OnCloseWindowsDone(Guid operationId, int windowsSignalled);
}

/// <summary>Finestra in primo piano riportata dalla shell (contratto della pipe, piano 041 par. 5.4; implementato da <c>Processes.ForegroundTracker</c>, piano 044).</summary>
// Req: AG-04, FE-04
internal interface IForegroundTracker
{
    void OnForegroundReport(int? processId);
}
