namespace Underdome.Shell.Hosting;

/// <summary>
/// Impostazioni di WebView2 della shell (piano 042, par. 5.3), calcolate da una funzione pura e applicate da
/// <see cref="WebViewConfigurator"/>. Fuori da Development DevTools sempre spenti; menu, tasti del browser, zoom,
/// salvataggio di password e moduli e trascinamento di file spenti sempre (SC-12, AG-06).
/// </summary>
// Req: SC-12, AG-06
internal sealed record ShellWebViewSettings(
    bool AreDevToolsEnabled,
    bool AreDefaultContextMenusEnabled,
    bool AreDefaultScriptDialogsEnabled,
    bool IsStatusBarEnabled,
    bool IsZoomControlEnabled,
    bool IsPinchZoomEnabled,
    bool AreBrowserAcceleratorKeysEnabled,
    bool IsPasswordAutosaveEnabled,
    bool IsGeneralAutofillEnabled,
    bool IsSwipeNavigationEnabled,
    bool IsWebMessageEnabled,
    bool AreBrowserExtensionsEnabled,
    bool AllowExternalDrop)
{
    public static ShellWebViewSettings For(bool isDevelopment) => new(
        AreDevToolsEnabled: isDevelopment,
        AreDefaultContextMenusEnabled: false,
        AreDefaultScriptDialogsEnabled: false,
        IsStatusBarEnabled: false,
        IsZoomControlEnabled: false,
        IsPinchZoomEnabled: false,
        AreBrowserAcceleratorKeysEnabled: false,
        IsPasswordAutosaveEnabled: false,
        IsGeneralAutofillEnabled: false,
        IsSwipeNavigationEnabled: false,
        IsWebMessageEnabled: true,
        AreBrowserExtensionsEnabled: false,
        // Piano 051, par. 5.4: un file trascinato sulla finestra non si apre mai, in nessuna build.
        AllowExternalDrop: false);
}
