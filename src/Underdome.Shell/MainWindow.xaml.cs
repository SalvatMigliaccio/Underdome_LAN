using System.Windows;

namespace Underdome.Shell;

/// <summary>Finestra principale vuota. In M4 ospitera' WebView2 con web/client-ui (AG-06).</summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // Testo da Properties/Resources.resx (NF-10). Non si usa x:Static nello XAML perche' la classe
        // delle risorse e' generata in obj/ e non e' visibile alla prima passata del compilatore XAML.
        Title = Properties.Resources.AppTitle;
    }
}
