using System.Collections.Frozen;

namespace Underdome.Agent.Cleanup;

/// <summary>Percorso di pulizia (piano 038, par. 5.4). Restituisce vero se la postazione e' tornata Pronta.</summary>
// Req: CV-02, SC-10
internal interface ICleanupRunner
{
    Task<bool> RunAsync(CancellationToken cancellationToken);
}

/// <summary>Esito di un passo della pulizia.</summary>
internal readonly record struct CleanupStepResult(bool Succeeded, string? ErrorCode)
{
    public static CleanupStepResult Success { get; } = new(true, null);

    public static CleanupStepResult Failure(string errorCode) => new(false, errorCode);
}

/// <summary>Passo della pulizia (piano 038, par. 5.4): il 045 aggiunge <c>CloseClientApplications</c>, M6 profilo e launcher.</summary>
// Req: AG-05, SC-10
internal interface ICleanupStep
{
    /// <summary>Nome usato in <c>Agent:Cleanup:Steps</c> (uno di <see cref="CleanupStepNames.Known"/>).</summary>
    string Name { get; }

    Task<CleanupStepResult> RunAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Elenco chiuso dei passi di pulizia disponibili in questa versione dell'agente: dal piano 045
/// <c>CloseClientApplications</c> (M6 aggiungera' profilo usa-e-getta e launcher). Un nome non in elenco in
/// <c>Agent:Cleanup:Steps</c> e' configurazione non valida (codice 3).
/// </summary>
// Req: NF-09, SC-10, AG-05
internal static class CleanupStepNames
{
    /// <summary>Chiusura di tutte le applicazioni del cliente (piano 045, par. 5.2): processi rimasti = <c>apps-still-running</c>.</summary>
    public const string CloseClientApplications = "CloseClientApplications";

    public static FrozenSet<string> Known { get; } = new[] { CloseClientApplications }.ToFrozenSet(StringComparer.Ordinal);
}
