using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace HardwareMonitor.App;

/// <summary>Explains the missing driver, leads to it, and notices when it has been installed.</summary>
internal partial class DriverView : UserControl
{
    Func<DriverState> _detect = () => DriverState.Missing;
    DriverState? _shown;

    public DriverView() => InitializeComponent();

    /// <summary>The user wants to go on without the driver.</summary>
    public event EventHandler? Declined;

    public void Connect(Func<DriverState> detect)
    {
        _detect = detect;
        Refresh();
    }

    public void Refresh()
    {
        DriverState state = _detect();
        if (state == _shown) return;
        _shown = state;
        (Headline.Text, Explanation.Text) = Words(state);
        bool ready = state == DriverState.Ready;
        Comparison.Visibility = Warning.Visibility = GetButton.Visibility = DeclineButton.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        RestartButton.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
    }

    internal static (string Headline, string Explanation) Words(DriverState state) => state switch
    {
        DriverState.Missing => ("The CPU temperature needs a driver",
            "Windows does not let apps read the CPU temperature or the board's fans on their own. PawnIO is a small, free driver that makes it possible. " +
            "Download it from its website and install it. This page notices when it is there."),
        DriverState.Outdated => ("The PawnIO driver is too old",
            "PawnIO is installed, but the sensors need version 2.0 or newer. Download the current version from its website and install it. This page notices when it is there."),
        _ => ("The driver is installed", "Restart Hardware monitor to use it. It then runs with admin rights, because Windows only lets administrators use the driver.")
    };

    /// <summary>Goes through Explorer, so that the browser does not inherit admin rights from this app.</summary>
    void OnGet(object sender, RoutedEventArgs e) =>
        Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), Driver.Website)?.Dispose();

    void OnRestart(object sender, RoutedEventArgs e) => ((App)Application.Current).RestartAsAdmin();

    void OnDecline(object sender, RoutedEventArgs e) => Declined?.Invoke(this, EventArgs.Empty);
}
