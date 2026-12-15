using Microsoft.Extensions.Logging;
using Underdome.Agent.Commands;
using Underdome.Agent.Hosting;
using Underdome.Agent.Session;

namespace Underdome.Agent.Pipes;

/// <summary>Avvio di una voce del catalogo per id (piano 044; qui il contratto usato dalla pipe, piano 041 par. 5.4).</summary>
// Req: AG-07
internal interface ILaunchService
{
    /// <summary>L'id è l'unico dato della shell: comando e matcher si leggono dal catalogo dell'agente (AG-07).</summary>
    Task<ClientActionResult> LaunchAsync(Guid catalogItemId, CancellationToken cancellationToken);
}

/// <summary>Chiusura delle voci in esecuzione (piano 045; contratto usato dalla pipe, piano 041 par. 5.4).</summary>
// Req: AG-10
internal interface IAppCloseService
{
    Task<ClientActionResult> CloseItemAsync(Guid catalogItemId, CancellationToken cancellationToken);

    /// <summary>Esito di <c>closeWindows</c> riportato dalla shell.</summary>
    void OnCloseWindowsDone(Guid operationId, int windowsSignalled);
}

/// <summary>Finestra in primo piano riportata dalla shell (piano 044; contratto usato dalla pipe, piano 041 par. 5.4).</summary>
// Req: AG-04, FE-04
internal interface IForegroundTracker
{
    void OnForegroundReport(int? processId);
}

/// <summary>Provvisorio fino al piano 044: ogni avvio è rifiutato con <c>not-supported</c>.</summary>
internal sealed class ProvisionalLaunchService : ILaunchService
{
    public Task<ClientActionResult> LaunchAsync(Guid catalogItemId, CancellationToken cancellationToken) =>
        Task.FromResult(ClientActionResult.Rejected(CommandErrorCodes.NotSupported));
}

/// <summary>Provvisorio fino al piano 045: chiusura rifiutata con <c>not-supported</c>, esiti registrati nel log.</summary>
internal sealed class ProvisionalAppCloseService : IAppCloseService
{
    private readonly ILogger<ProvisionalAppCloseService> _logger;

    public ProvisionalAppCloseService(ILogger<ProvisionalAppCloseService> logger)
    {
        _logger = logger;
    }

    public Task<ClientActionResult> CloseItemAsync(Guid catalogItemId, CancellationToken cancellationToken) =>
        Task.FromResult(ClientActionResult.Rejected(CommandErrorCodes.NotSupported));

    public void OnCloseWindowsDone(Guid operationId, int windowsSignalled) => AgentLog.ShellCloseWindowsDone(_logger, operationId, windowsSignalled);
}

/// <summary>Provvisorio fino al piano 044: memorizza solo l'ultimo processo in primo piano.</summary>
internal sealed class ProvisionalForegroundTracker : IForegroundTracker
{
    private int _processId = -1;

    /// <summary>Ultimo processo riportato, o <see langword="null"/>.</summary>
    public int? LastProcessId
    {
        get
        {
            var value = Volatile.Read(ref _processId);
            return value < 0 ? null : value;
        }
    }

    public void OnForegroundReport(int? processId) => Volatile.Write(ref _processId, processId is > 0 ? processId.Value : -1);
}
