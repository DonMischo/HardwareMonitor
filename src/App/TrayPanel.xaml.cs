using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace HardwareMonitor.App;

/// <summary>The small panel above the tray icon. It is created once and then only shown and hidden, which keeps a click fast.</summary>
internal partial class TrayPanel : Window
{
    const double Gap = 12;
    readonly Action _openDashboard;

    public TrayPanel(Action openDashboard)
    {
        _openDashboard = openDashboard;
        InitializeComponent();
        SizeChanged += (_, _) => Place();
        int round = 2;
        DwmSetWindowAttribute(new WindowInteropHelper(this).EnsureHandle(), 33, in round, sizeof(int)); // DWMWA_WINDOW_CORNER_PREFERENCE
    }

    /// <summary>When the panel was last hidden, in the system's milliseconds.</summary>
    public long HiddenAt { get; private set; }

    public void Open()
    {
        Place();
        Show();
        Activate();
        OpenButton.Focus();
    }

    /// <summary>In the corner by the tray, growing upwards.</summary>
    void Place()
    {
        Rect area = SystemParameters.WorkArea;
        Left = area.Right - Width - Gap;
        Top = area.Bottom - ActualHeight - Gap;
    }

    public void Dismiss()
    {
        if (!IsVisible) return;
        HiddenAt = Environment.TickCount64;
        Hide();
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        Dismiss();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key != Key.Escape) return;
        Dismiss();
        e.Handled = true;
    }

    void OnOpenClick(object sender, RoutedEventArgs e)
    {
        Dismiss();
        _openDashboard();
    }

    /// <summary>Alt+F4 must not destroy it.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (Exiting) return;
        e.Cancel = true;
        Dismiss();
    }

    public bool Exiting { get; set; }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);
}
