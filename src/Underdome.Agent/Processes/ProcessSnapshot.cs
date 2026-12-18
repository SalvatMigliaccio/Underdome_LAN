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

/// <summary>
/// Sorveglianza di un processo con un handle aperto (piano 054, par. 5.2): finche' l'oggetto non e' rilasciato il PID non puo'
/// essere riusato da un altro processo.
/// </summary>
// Req: SC-01, AG-08
internal interface IProcessExitWatch : IDisposable
{
    /// <summary>Termina quando il processo esce.</summary>
    Task Exited { get; }
}

/// <summary>Attesa dell'uscita di un processo (solo <c>SYNCHRONIZE</c>).</summary>
internal interface IProcessExitWaiter
{
    /// <summary>
    /// Apre il processo e lo tiene aperto fino al <see cref="IDisposable.Dispose"/>; <see langword="null"/> se non esiste piu' o
    /// non si puo' aprire (in quel caso il processo si considera uscito).
    /// </summary>
    IProcessExitWatch? TryWatch(int processId);
}

/// <summary>
/// <c>Process.GetProcessById(pid)</c> + <c>WaitForExitAsync</c> avviato subito (piano 040, par. 5.4; piano 054): l'attesa apre un
/// handle con <c>SYNCHRONIZE</c> che resta aperto fino al rilascio. Nessun altro diritto, nessun accesso alla memoria.
/// </summary>
internal sealed class ProcessExitWaiter : IProcessExitWaiter
{
    public IProcessExitWatch? TryWatch(int processId)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(processId);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }

        var cancellation = new CancellationTokenSource();
        try
        {
            var exited = process.WaitForExitAsync(cancellation.Token);
            return new Watch(process, cancellation, exited);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Uscito o non accessibile.
            cancellation.Dispose();
            process.Dispose();
            return null;
        }
    }

    private sealed class Watch(Process process, CancellationTokenSource cancellation, Task waiting) : IProcessExitWatch
    {
        public Task Exited { get; } = Observe(waiting);

        public void Dispose()
        {
            cancellation.Cancel();
            cancellation.Dispose();
            process.Dispose();
        }

        private static async Task Observe(Task waiting)
        {
            try
            {
                await waiting.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Sorveglianza rilasciata: per chi aspetta vale come uscita.
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Uscito o non piu' accessibile.
            }
        }
    }
}
