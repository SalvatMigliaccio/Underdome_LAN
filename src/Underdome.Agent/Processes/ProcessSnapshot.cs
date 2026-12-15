using System.Diagnostics;
using Underdome.Agent.Interop;

namespace Underdome.Agent.Processes;

/// <summary>Processo nell'elenco: nome e sessione letti senza aprire il processo.</summary>
internal sealed record ProcessEntry(int ProcessId, string ImageName, int SessionId);

/// <summary>
/// Elenco dei processi (piano 040, par. 5.3; riusato dal 044). Vietate le proprieta' di <c>Process</c> che leggono i moduli caricati e
/// qualunque diritto diverso da <c>PROCESS_QUERY_LIMITED_INFORMATION</c> e <c>SYNCHRONIZE</c> (AG-11).
/// </summary>
// Req: AG-11, AG-12, NF-03
internal interface IProcessSnapshot
{
    IReadOnlyList<ProcessEntry> Capture();

    /// <summary>Percorso dell'immagine, o <see langword="null"/> se l'accesso e' negato (mai eccezioni).</summary>
    string? TryGetImagePath(int processId);
}

/// <inheritdoc cref="IProcessSnapshot"/>
internal sealed class ProcessSnapshot : IProcessSnapshot
{
    public IReadOnlyList<ProcessEntry> Capture()
    {
        var processes = Process.GetProcesses();
        var entries = new List<ProcessEntry>(processes.Length);
        foreach (var process in processes)
        {
            using (process)
            {
                try
                {
                    entries.Add(new ProcessEntry(process.Id, process.ProcessName + ".exe", process.SessionId));
                }
                catch (InvalidOperationException)
                {
                    // Processo uscito durante la lettura.
                }
            }
        }

        return entries;
    }

    public string? TryGetImagePath(int processId)
    {
        try
        {
            return NativeSessions.TryGetImagePath(processId);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>Attesa dell'uscita di un processo (solo <c>SYNCHRONIZE</c>).</summary>
internal interface IProcessExitWaiter
{
    /// <summary>Termina quando il processo esce (subito se non esiste piu').</summary>
    Task WaitForExitAsync(int processId, CancellationToken cancellationToken);
}

/// <summary><c>Process.GetProcessById(pid).WaitForExitAsync</c> (piano 040, par. 5.4).</summary>
internal sealed class ProcessExitWaiter : IProcessExitWaiter
{
    public async Task WaitForExitAsync(int processId, CancellationToken cancellationToken)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            return;
        }

        using (process)
        {
            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Uscito o non piu' accessibile.
            }
        }
    }
}
