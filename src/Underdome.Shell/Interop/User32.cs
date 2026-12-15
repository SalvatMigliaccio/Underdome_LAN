using System.Runtime.InteropServices;

namespace Underdome.Shell.Interop;

/// <summary>
/// Import di <c>user32.dll</c> (elenco chiuso in <c>tests/Underdome.Shell.Tests/NativeApiAllowlist.cs</c>; piano 042,
/// par. 5.8): solo lettura della finestra in primo piano e dell'elenco delle finestre, più <c>WM_CLOSE</c> tramite
/// <see cref="RequestClose"/>. Mai hook, tasti rapidi globali, input simulato o finestre sopra i giochi (AG-11..13).
/// </summary>
// Req: AG-11, AG-12, AG-13
internal static unsafe partial class User32
{
    /// <summary><c>WM_CLOSE</c>: l'unico messaggio che la shell manda a finestre altrui (Q73).</summary>
    internal const uint WmClose = 0x0010;

    [LibraryImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    internal static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")]
    internal static partial uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [LibraryImport("user32.dll", EntryPoint = "EnumWindows", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool EnumWindows(delegate* unmanaged<IntPtr, IntPtr, int> callback, IntPtr parameter);

    [LibraryImport("user32.dll", EntryPoint = "IsWindowVisible")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsWindowVisible(IntPtr window);

    /// <summary>
    /// Chiede la chiusura di una finestra come farebbe la sua X (<c>WM_CLOSE</c>, nessun parametro). Unico chiamante di
    /// <c>PostMessageW</c>, verificato dai test (piano 042, par. 5.7).
    /// </summary>
    internal static bool RequestClose(IntPtr window) => PostMessage(window, WmClose, IntPtr.Zero, IntPtr.Zero);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
