using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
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

    /// <summary>
    /// Sorveglianza su un handle gia' aperto (piano 069, par. 5.3): l'handle di creazione della shell o quello dell'adozione.
    /// Nessuna riapertura per PID. L'handle resta del chiamante e deve restare aperto fino al rilascio della sorveglianza.
    /// </summary>
    IProcessExitWatch Watch(SafeProcessHandle handle, int processId);
}

/// <summary>
/// Processo aperto una sola volta per l'adozione della shell (piano 069, par. 5.3; Q93): percorso, sessione e utente si leggono
/// sullo stesso handle, che poi serve alla sorveglianza. Finche' e' aperto il PID non puo' essere riusato.
/// </summary>
// Req: SC-01, AG-11
internal interface IInspectedProcess : IDisposable
{
    int ProcessId { get; }

    /// <summary>Handle con <c>PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE</c>, di proprieta' di questo oggetto.</summary>
    SafeProcessHandle Handle { get; }

    /// <summary>Percorso dell'immagine letto sull'handle, o <see langword="null"/>.</summary>
    string? ReadImagePath();

    /// <summary>Sessione Windows del processo, o <see langword="null"/>.</summary>
    int? ReadSessionId();

    /// <summary>SID dell'utente del token (<c>TOKEN_QUERY</c>), o <see langword="null"/>.</summary>
    string? ReadUserSid();
}

/// <summary>Apertura di un processo per l'adozione della shell (un solo <c>OpenProcess</c>, piano 069, par. 5.3).</summary>
// Req: SC-01, AG-11
internal interface IProcessInspector
{
    /// <summary>Processo aperto, o <see langword="null"/> se non esiste piu' o non si puo' aprire.</summary>
    IInspectedProcess? TryOpen(int processId);
}

/// <inheritdoc cref="IProcessInspector"/>
internal sealed class NativeProcessInspector : IProcessInspector
{
    public IInspectedProcess? TryOpen(int processId)
    {
        if (processId <= 0)
        {
            return null;
        }

        var handle = NativeSessions.OpenForInspection(processId);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }

        return new Inspected(processId, handle);
    }

    private sealed class Inspected(int processId, SafeProcessHandle handle) : IInspectedProcess
    {
        public int ProcessId { get; } = processId;

        public SafeProcessHandle Handle { get; } = handle;

        public string? ReadImagePath() => NativeSessions.TryGetImagePath(Handle);

        // ProcessIdToSessionId lavora per PID: affidabile perche' l'handle aperto impedisce il riuso del PID.
        public int? ReadSessionId() => NativeSessions.TryGetProcessSessionId(ProcessId);

        public string? ReadUserSid() => NativeSessions.TryGetProcessUserSid(Handle);

        public void Dispose() => Handle.Dispose();
    }
}

/// <summary>
/// <c>Process.GetProcessById(pid)</c> + <c>WaitForExitAsync</c> avviato subito (piano 040, par. 5.4; piano 054): l'attesa apre un
/// handle con <c>SYNCHRONIZE</c> che resta aperto fino al rilascio. Nessun altro diritto, nessun accesso alla memoria.
/// </summary>
internal sealed class ProcessExitWaiter : IProcessExitWaiter
{
    /// <summary>
    /// Piano 069, par. 5.3: attesa con <see cref="ThreadPool.RegisterWaitForSingleObject(WaitHandle, WaitOrTimerCallback, object?, int, bool)"/>
    /// sull'handle ricevuto, tenuto vivo con un riferimento in piu' (<c>DangerousAddRef</c>) e avvolto in un
    /// <see cref="SafeWaitHandle"/> che non lo possiede: solo API gestite, nessun import e nessuna riapertura per PID.
    /// </summary>
    public IProcessExitWatch Watch(SafeProcessHandle handle, int processId)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsInvalid || handle.IsClosed)
        {
            throw new ArgumentException("Handle del processo non valido.", nameof(handle));
        }

        return new HandleWatch(handle);
    }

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
            return new PidWatch(process, cancellation, exited);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Uscito o non accessibile.
            cancellation.Dispose();
            process.Dispose();
            return null;
        }
    }

    private sealed class HandleWatch : IProcessExitWatch
    {
        private readonly SafeProcessHandle _handle;
        private readonly ProcessWaitHandle _waitHandle;
        private readonly RegisteredWaitHandle _registration;
        private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _disposed;

        public HandleWatch(SafeProcessHandle handle)
        {
            var added = false;
            handle.DangerousAddRef(ref added);
            _handle = handle;
            try
            {
                _waitHandle = new ProcessWaitHandle(handle.DangerousGetHandle());
                _registration = ThreadPool.RegisterWaitForSingleObject(
                    _waitHandle,
                    static (state, _) => ((TaskCompletionSource)state!).TrySetResult(),
                    _exited,
                    Timeout.Infinite,
                    executeOnlyOnce: true);
            }
            catch
            {
                _waitHandle?.Dispose();
                handle.DangerousRelease();
                throw;
            }
        }

        public Task Exited => _exited.Task;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            // Prima si annulla l'attesa, poi si rilascia il riferimento all'handle: mai un'attesa su un handle chiuso.
            using (var unregistered = new ManualResetEvent(false))
            {
                if (_registration.Unregister(unregistered))
                {
                    unregistered.WaitOne();
                }
            }

            _waitHandle.Dispose();
            _handle.DangerousRelease();

            // Sorveglianza rilasciata: per chi aspetta vale come uscita (come la sorveglianza per PID).
            _exited.TrySetResult();
        }
    }

    /// <summary><see cref="WaitHandle"/> sull'handle del processo, che non lo possiede (lo chiude il proprietario).</summary>
    private sealed class ProcessWaitHandle : WaitHandle
    {
        public ProcessWaitHandle(IntPtr processHandle)
        {
            SafeWaitHandle = new SafeWaitHandle(processHandle, ownsHandle: false);
        }
    }

    private sealed class PidWatch(Process process, CancellationTokenSource cancellation, Task waiting) : IProcessExitWatch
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
