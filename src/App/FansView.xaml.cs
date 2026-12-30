using System.Collections.Immutable;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using HardwareMonitor.Core;

namespace HardwareMonitor.App;

/// <summary>Leaves each fan to the board or runs it at a fixed speed.</summary>
internal partial class FansView : UserControl
{
    public static double Lowest => FanControl.Lowest;
    public static IValueConverter Not { get; } = new Negation();

    /// <summary>A slider passes many speeds on its way. Only the one where it rests is set.</summary>
    readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromMilliseconds(300) };
    FanList? _list;
    Preferences? _preferences;
    Snapshot? _snapshot;

    public FansView()
    {
        InitializeComponent();
        Explanation.Text = "Automatic leaves the fan to the board. A fixed speed holds while this app runs, and rises to 100 % " +
            $"when the CPU reaches {FanControl.CpuHot} °C or the graphics card {FanControl.GpuHot} °C. Leave a water pump on automatic.";
        _rest.Tick += (_, _) => PassOn();
    }

    public void Connect(SensorHistory history, Access access, Preferences preferences)
    {
        _preferences = preferences;
        _list = new FanList(history, access);
        Rows.ItemsSource = _list.Rows;
    }

    public void Update(Snapshot snapshot)
    {
        _snapshot = snapshot;
        Refresh();
    }

    void Refresh()
    {
        if (_list is null || _preferences is null || _snapshot is null) return;
        _list.Update(_snapshot, _preferences.Current);
        Left.Text = _list.Note;
        Titles.Visibility = Explanation.Visibility = AllFans.Visibility = _list.Rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AllFans.Content = AllAtMax ? "Set all to automatic" : "Set all to max";
    }

    void Change(Func<Settings, Settings> change)
    {
        _preferences!.Change(change);
        Refresh();
    }

    static FanRow RowOf(object sender) => (FanRow)((FrameworkElement)sender).DataContext;

    // Both are also raised when the page shows what is already chosen.
    void OnAutomatic(object sender, RoutedEventArgs e)
    {
        FanRow row = RowOf(sender);
        if (!_preferences!.Current.Fans.ContainsKey(row.Id)) return;
        row.IsMoving = false;
        Change(s => s.SetFan(row.Id, null));
    }

    void OnFixed(object sender, RoutedEventArgs e)
    {
        FanRow row = RowOf(sender);
        if (!_preferences!.Current.Fans.ContainsKey(row.Id)) Change(s => s.SetFan(row.Id, (int)row.Percent));
    }

    bool AllAtMax => _list!.Rows.All(r => _preferences!.Current.Fans.GetValueOrDefault(r.Id) == 100);

    /// <summary>Switches between full speed for every fan shown and leaving all of them to the board.</summary>
    void OnAllFans(object sender, RoutedEventArgs e)
    {
        bool automatic = AllAtMax;
        foreach (FanRow row in _list!.Rows) row.IsMoving = false;
        string[] shown = [.. _list.Rows.Select(r => r.Id)];
        Change(s => s with { Fans = automatic ? ImmutableDictionary<string, int>.Empty : s.Fans.SetItems(shown.Select(id => KeyValuePair.Create(id, 100))) });
    }

    void OnMoved(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // Also raised when a new reading moves the slider of a fan on automatic.
        if (((FrameworkElement)sender).DataContext is not FanRow { IsFixed: true } row || _preferences is null) return;
        if (_preferences.Current.Fans.TryGetValue(row.Id, out int set) && set == (int)e.NewValue && !row.IsMoving) return;
        row.IsMoving = true;
        _rest.Stop();
        _rest.Start();
    }

    void PassOn()
    {
        _rest.Stop();
        FanRow[] moved = [.. _list!.Rows.Where(r => r is { IsMoving: true, IsFixed: true })];
        foreach (FanRow row in moved) row.IsMoving = false;
        if (moved.Length > 0) Change(s => moved.Aggregate(s, (now, row) => now.SetFan(row.Id, (int)row.Percent)));
    }

    sealed class Negation : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => !(bool)value;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => !(bool)value;
    }
}
