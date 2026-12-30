using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using HardwareMonitor.Core;

namespace HardwareMonitor.App;

/// <summary>Closing it only hides it. The app then lives on in the tray.</summary>
internal partial class MainWindow : Window
{
    readonly SnapshotFeed _feed;
    readonly DashboardBuilder _builder;
    readonly ThemeSwitcher _theme;
    readonly Preferences _preferences;
    TimeSpan _range = TimeSpan.FromMinutes(10);
    TimeSpan _average = TimeSpan.FromSeconds(10);
    TimeSpan? _cursorAge;

    public MainWindow(SnapshotFeed feed, DashboardBuilder builder, SensorHistory history, Access access, Preferences preferences, LogSwitch log, Func<DriverState> driver)
    {
        _feed = feed;
        _builder = builder;
        _preferences = preferences;
        _theme = new ThemeSwitcher(this, preferences.Current.Theme);
        InitializeComponent();
        Sensors.Connect(history, preferences);
        Sensors.Connect(log);
        Fans.Connect(history, access, preferences);
        Driver.Connect(driver);
        AddHandler(Chart.CursorChangedEvent, new EventHandler<CursorChangedEventArgs>(OnCursorChanged));
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        foreach (RadioButton choice in Themes.Children) choice.IsChecked = (string)choice.Tag == _theme.Theme.ToString();

        feed.Updated += Refresh;
        preferences.Changed += Refresh;
        if (driver() != DriverState.Ready && !preferences.Current.DriverDeclined) ShowDriver();
        Activated += (_, _) => Driver.Refresh(); // The user may be coming back from the installer.
        IsVisibleChanged += (_, _) => OnShowingChanged();
        StateChanged += (_, _) => OnShowingChanged();
    }

    /// <summary>Set when the app ends, so that closing really closes.</summary>
    public bool Exiting { get; set; }

    /// <summary>Whether the user can see the window. Without that it neither draws nor needs fast readings.</summary>
    public bool IsShowing => IsVisible && WindowState != WindowState.Minimized;
    public event Action? ShowingChanged;

    /// <summary>Brings the window to the front, wherever it was.</summary>
    public void Open()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    void OnShowingChanged()
    {
        ShowingChanged?.Invoke();
        Refresh();
    }

    void Refresh()
    {
        if (_feed.Latest is not { } snapshot || !IsShowing) return;
        DashboardView view = _builder.Build(snapshot, _preferences.Current, _range, _cursorAge);
        if (DashboardBuilder.Stale(snapshot, DateTimeOffset.UtcNow) is { } stale) view = view with { Status = stale };
        if (DataContext is DashboardView shown) view = KeepUnchangedLists(view, shown);
        DataContext = view;
        if (SensorsPane.IsVisible) Sensors.Update(snapshot, _average);
        if (FansPane.IsVisible) Fans.Update(snapshot);
        if (DriverPane.IsVisible) Driver.Refresh();
    }

    /// <summary>A new list makes WPF rebuild its rows, so keep the old one while its content is the same.</summary>
    static DashboardView KeepUnchangedLists(DashboardView view, DashboardView shown) => view with
    {
        Memory = view.Memory.SequenceEqual(shown.Memory) ? shown.Memory : view.Memory,
        Drives = view.Drives.SequenceEqual(shown.Drives) ? shown.Drives : view.Drives,
        Fans = view.Fans.SequenceEqual(shown.Fans) ? shown.Fans : view.Fans,
        Network = view.Network.SequenceEqual(shown.Network) ? shown.Network : view.Network,
        Pinned = view.Pinned.SequenceEqual(shown.Pinned) ? shown.Pinned : view.Pinned
    };

    void OnCursorChanged(object? sender, CursorChangedEventArgs e)
    {
        if (e.Age == _cursorAge) return;
        _cursorAge = e.Age;
        Refresh();
    }

    void OnViewChecked(object sender, RoutedEventArgs e)
    {
        if (SensorsPane is null) return; // Raised for the first choice while the window is still being built.
        ShowPane(sender == SensorsChoice ? SensorsPane : sender == FansChoice ? FansPane : Scroller);
    }

    void ShowPane(FrameworkElement pane)
    {
        foreach (FrameworkElement p in (FrameworkElement[])[Scroller, SensorsPane, FansPane, DriverPane])
            p.Visibility = p == pane ? Visibility.Visible : Visibility.Collapsed;
        Ranges.Visibility = Scroller.Visibility;
        Averages.Visibility = SensorsPane.Visibility;
        OfferHost.Visibility = pane == DriverPane ? Visibility.Collapsed : Visibility.Visible; // The page has its own buttons.
        Refresh();
    }

    void ShowDriver()
    {
        DashboardChoice.IsChecked = SensorsChoice.IsChecked = FansChoice.IsChecked = false;
        ShowPane(DriverPane);
    }

    void OnDriverDeclined(object? sender, EventArgs e)
    {
        _preferences.Change(s => s with { DriverDeclined = true });
        DashboardChoice.IsChecked = true;
    }

    void OnRangeChecked(object sender, RoutedEventArgs e)
    {
        _range = TimeSpan.FromMinutes(int.Parse((string)((RadioButton)sender).Tag));
        _cursorAge = null;
        Refresh();
    }

    void OnAverageChecked(object sender, RoutedEventArgs e)
    {
        _average = TimeSpan.FromSeconds(int.Parse((string)((RadioButton)sender).Tag));
        Refresh();
    }

    void OnThemeChecked(object sender, RoutedEventArgs e)
    {
        var chosen = Enum.Parse<Theme>((string)((RadioButton)sender).Tag);
        if (chosen == _theme.Theme) return; // Also raised when the window marks the saved choice.
        _theme.Theme = chosen;
        _preferences.Change(s => s with { Theme = chosen });
    }

    void OnOfferClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is DashboardView { Status.Offer: Offer.Driver }) ShowDriver();
        else ((App)Application.Current).RestartAsAdmin();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (Exiting)
        {
            _theme.Dispose();
            return;
        }
        e.Cancel = true;
        Hide();
    }
}
