using System.ComponentModel;
using CasparBridge.App.ViewModels;
using Forms = System.Windows.Forms;

namespace CasparBridge.App.Services;

/// <summary>Notification-area icon: colour follows <see cref="MainViewModel.Overall"/>; menu to open, restart and exit.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly MainViewModel _vm;
    private bool _hintShown;

    public TrayIcon(MainViewModel vm, Action open, Action restart, Action exit)
    {
        _vm = vm;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open", null, (_, _) => open());
        menu.Items.Add("Restart bridge", null, (_, _) => restart());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => exit());

        _icon = new Forms.NotifyIcon
        {
            Icon = AppIcons.Get(vm.Overall, 16),
            Text = "CasparCG DMX Bridge",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => open();
        vm.PropertyChanged += OnChanged;
        Update();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.Overall) or nameof(MainViewModel.Summary))
            Update();
    }

    private void Update()
    {
        _icon.Icon = AppIcons.Get(_vm.Overall, 16);
        var text = "CasparCG DMX Bridge\n" + _vm.Summary;
        _icon.Text = text.Length > 127 ? text[..127] : text; // NotifyIcon.Text is limited to 127 characters
    }

    /// <summary>Tells the user once that closing the window keeps the bridge running.</summary>
    public void ShowStillRunningHint()
    {
        if (_hintShown)
            return;
        _hintShown = true;
        _icon.ShowBalloonTip(3000, "CasparCG DMX Bridge", "Still running in the notification area. Right-click the icon to exit.",
            Forms.ToolTipIcon.Info);
    }

    public void Dispose()
    {
        _vm.PropertyChanged -= OnChanged;
        _icon.Visible = false;
        _icon.Dispose();
    }
}
