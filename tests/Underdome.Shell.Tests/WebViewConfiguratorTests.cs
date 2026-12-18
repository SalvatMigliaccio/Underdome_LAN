using Underdome.Shell.Hosting;
using Underdome.Shell.Tests.Support;

namespace Underdome.Shell.Tests;

// Req: SC-12 - piano 051, par. 5.4, criterio 9: variabili WEBVIEW2_* tolte prima di creare l'ambiente WebView2.
[Collection(ProcessEnvironmentGroup.Name)]
public sealed class WebViewConfiguratorTests
{
    [Fact]
    [Trait("Req", "SC-12")]
    public void ClearWebView2Variables_RemovesOnlyWebView2Prefix()
    {
        using var variables = new ProcessVariables(
            ("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", "--remote-debugging-port=9222"),
            ("WEBVIEW2_USER_DATA_FOLDER", @"C:\Users\Cliente\wv"),
            ("WebView2_Browser_Executable_Folder", @"C:\Users\Cliente\edge"),
            ("UNDERDOME_TEST_051", "resta"),
            ("WEBVIEW2X", "resta"));

        var removed = WebViewConfigurator.ClearWebView2Variables();

        Assert.True(removed >= 3);
        Assert.Null(Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"));
        Assert.Null(Environment.GetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER"));
        Assert.Null(Environment.GetEnvironmentVariable("WebView2_Browser_Executable_Folder"));
        Assert.Equal("resta", Environment.GetEnvironmentVariable("UNDERDOME_TEST_051"));
        Assert.Equal("resta", Environment.GetEnvironmentVariable("WEBVIEW2X"));
        Assert.Equal(0, WebViewConfigurator.ClearWebView2Variables());
    }
}
