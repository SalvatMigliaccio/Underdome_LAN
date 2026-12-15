using Microsoft.Web.WebView2.Core;
using Underdome.Shell.Configuration;

namespace Underdome.Shell.Hosting;

/// <summary>
/// Creazione e configurazione di WebView2 (piano 042, par. 5.3; Q75): runtime Evergreen, estensioni spente, impostazioni da
/// <see cref="ShellWebViewSettings"/>, nomi virtuali verso le cartelle locali, navigazioni, finestre, download e permessi
/// bloccati secondo <see cref="NavigationPolicy"/>.
/// </summary>
// Req: SC-11, SC-12, AG-06, FE-11
internal static class WebViewConfigurator
{
    /// <summary>Ambiente WebView2 con il runtime Evergreen installato (<c>browserExecutableFolder</c> nullo).</summary>
    public static Task<CoreWebView2Environment> CreateEnvironmentAsync(ShellOptions options, ShellWebViewSettings settings)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(settings);
        var environmentOptions = new CoreWebView2EnvironmentOptions
        {
            AreBrowserExtensionsEnabled = settings.AreBrowserExtensionsEnabled,
        };
        return CoreWebView2Environment.CreateAsync(browserExecutableFolder: null, options.ExpandedUserDataFolder, environmentOptions);
    }

    /// <summary>Applica impostazioni, nomi virtuali e blocchi a un <see cref="CoreWebView2"/> appena creato.</summary>
    public static void Configure(CoreWebView2 core, ShellOptions options, ShellWebViewSettings settings, NavigationPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(policy);

        var s = core.Settings;
        s.AreDevToolsEnabled = settings.AreDevToolsEnabled;
        s.AreDefaultContextMenusEnabled = settings.AreDefaultContextMenusEnabled;
        s.AreDefaultScriptDialogsEnabled = settings.AreDefaultScriptDialogsEnabled;
        s.IsStatusBarEnabled = settings.IsStatusBarEnabled;
        s.IsZoomControlEnabled = settings.IsZoomControlEnabled;
        s.IsPinchZoomEnabled = settings.IsPinchZoomEnabled;
        s.AreBrowserAcceleratorKeysEnabled = settings.AreBrowserAcceleratorKeysEnabled;
        s.IsPasswordAutosaveEnabled = settings.IsPasswordAutosaveEnabled;
        s.IsGeneralAutofillEnabled = settings.IsGeneralAutofillEnabled;
        s.IsSwipeNavigationEnabled = settings.IsSwipeNavigationEnabled;
        s.IsWebMessageEnabled = settings.IsWebMessageEnabled;

        core.SetVirtualHostNameToFolderMapping(options.AppHost, options.ExpandedClientUiDirectory, CoreWebView2HostResourceAccessKind.Deny);
        core.SetVirtualHostNameToFolderMapping(options.MediaHost, options.ExpandedMediaDirectory, CoreWebView2HostResourceAccessKind.DenyCors);

        core.NavigationStarting += (_, e) =>
        {
            if (!policy.IsAllowed(e.Uri))
            {
                e.Cancel = true;
            }
        };
        core.FrameNavigationStarting += (_, e) =>
        {
            if (!policy.IsAllowed(e.Uri))
            {
                e.Cancel = true;
            }
        };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) =>
        {
            e.Cancel = true;
            e.Handled = true;
        };
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
    }
}
