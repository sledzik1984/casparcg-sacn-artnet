using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace CasparBridge.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    /// <summary>Dark title bar (Windows 10 20H1+ / 11); ignored where not supported.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        var on = 1;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>Runs before the Apply command: commits a cell that is still being edited.</summary>
    private void OnApplyClick(object sender, RoutedEventArgs e)
    {
        LayersGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        LayersGrid.CommitEdit(DataGridEditingUnit.Row, true);
    }
}
