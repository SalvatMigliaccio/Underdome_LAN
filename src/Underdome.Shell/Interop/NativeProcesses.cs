using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Underdome.Shell.Interop;

/// <summary>
/// Letture sui processi e sulle finestre tramite gli import ammessi (piano 042, par. 5.4, 5.6, 5.7). Nessun accesso alla
/// memoria o ai moduli di altri processi (niente modulo principale né elenco dei moduli, AG-11).
/// </summary>
// Req: AG-11, AG-12, SC-01
internal static unsafe class NativeProcesses
{
    private const int MaxPath = 32768;

    /// <summary>Processo del server della pipe, o <see langword="null"/>.</summary>
    public static int? TryGetPipeServerProcessId(SafePipeHandle pipe) =>
        Kernel32.GetNamedPipeServerProcessId(pipe, out var pid) ? (int)pid : null;

    /// <summary>
    /// Sessione Windows di un processo. <c>ProcessIdToSessionId</c> richiede di poter aprire il processo e un utente standard
    /// non può aprire un servizio SYSTEM (accesso negato, verificato sul PC di sviluppo): in quel caso la sessione si legge
    /// dall'elenco dei processi del sistema (<see cref="Process.SessionId"/>, nessun handle sul processo).
    /// </summary>
    public static int? TryGetSessionId(int processId)
    {
        if (processId <= 0)
        {
            return null;
        }

        if (Kernel32.ProcessIdToSessionId((uint)processId, out var session))
        {
            return (int)session;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            return process.SessionId;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    /// <summary>Percorso completo dell'immagine del processo, o <see langword="null"/> se non leggibile.</summary>
    public static string? TryGetImagePath(int processId)
    {
        if (processId <= 0)
        {
            return null;
        }

        using var handle = Kernel32.OpenProcessForQuery(processId);
        if (handle.IsInvalid)
        {
            return null;
        }

        var buffer = new char[MaxPath];
        var size = (uint)buffer.Length;
        fixed (char* p = buffer)
        {
            if (!Kernel32.QueryFullProcessImageName(handle, 0, p, ref size))
            {
                return null;
            }
        }

        return new string(buffer, 0, (int)size);
    }

    /// <summary>Processo della finestra in primo piano, o <see langword="null"/> se nessuna.</summary>
    public static int? TryGetForegroundProcessId()
    {
        var window = User32.GetForegroundWindow();
        return window == IntPtr.Zero ? null : TryGetWindowProcessId(window);
    }

    /// <summary>Processo proprietario di una finestra, o <see langword="null"/>.</summary>
    public static int? TryGetWindowProcessId(IntPtr window)
    {
        if (window == IntPtr.Zero)
        {
            return null;
        }

        return User32.GetWindowThreadProcessId(window, out var pid) != 0 && pid != 0 ? (int)pid : null;
    }

    /// <summary>Finestre di primo livello del desktop corrente.</summary>
    public static IReadOnlyList<IntPtr> EnumerateTopLevelWindows()
    {
        var windows = new List<IntPtr>();
        var handle = GCHandle.Alloc(windows);
        try
        {
            User32.EnumWindows(&Collect, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return windows;
    }

    public static bool IsWindowVisible(IntPtr window) => User32.IsWindowVisible(window);

    public static bool RequestClose(IntPtr window) => User32.RequestClose(window);

    [UnmanagedCallersOnly]
    private static int Collect(IntPtr window, IntPtr parameter)
    {
        if (GCHandle.FromIntPtr(parameter).Target is List<IntPtr> windows)
        {
            windows.Add(window);
        }

        return 1;
    }
}
