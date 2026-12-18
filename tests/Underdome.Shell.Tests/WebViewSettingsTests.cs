using Underdome.Shell.Hosting;

namespace Underdome.Shell.Tests;

// Req: SC-12, AG-06 - piano 042, par. 5.3, criterio 3.
public sealed class WebViewSettingsTests
{
    [Theory]
    [Trait("Req", "SC-12")]
    [InlineData(false)]
    [InlineData(true)]
    public void For_BrowserFeaturesOff_DevToolsOnlyInDevelopment(bool isDevelopment)
    {
        var s = ShellWebViewSettings.For(isDevelopment);

        Assert.Equal(isDevelopment, s.AreDevToolsEnabled);
        Assert.False(s.AreDefaultContextMenusEnabled);
        Assert.False(s.AreDefaultScriptDialogsEnabled);
        Assert.False(s.IsStatusBarEnabled);
        Assert.False(s.IsZoomControlEnabled);
        Assert.False(s.IsPinchZoomEnabled);
        Assert.False(s.AreBrowserAcceleratorKeysEnabled);
        Assert.False(s.IsPasswordAutosaveEnabled);
        Assert.False(s.IsGeneralAutofillEnabled);
        Assert.False(s.IsSwipeNavigationEnabled);
        Assert.True(s.IsWebMessageEnabled);
        Assert.False(s.AreBrowserExtensionsEnabled);
        // Piano 051, criterio 10: nessun file trascinato dall'esterno, in entrambe le build.
        Assert.False(s.AllowExternalDrop);
    }
}
