using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using HardwareMonitor.Core;

namespace HardwareMonitor.App;

/// <summary>The searchable table of all sensors, where they are renamed, hidden and pinned.</summary>
internal partial class SensorsView : UserControl
{
    SensorList? _list;
    Preferences? _preferences;
    Snapshot? _snapshot;
    LogSwitch? _log;

    public SensorsView() => InitializeComponent();

    public void Connect(SensorHistory history, Preferences preferences)
    {
        _preferences = preferences;
        _list = new SensorList(history);
        Rows.ItemsSource = _list.Items;
    }

    public void Connect(LogSwitch log)
    {
        _log = log;
        log.Changed += ShowLog;
        ShowLog();
    }

    void OnLogToggled(object sender, RoutedEventArgs e) => _log?.Toggle();

    void ShowLog()
    {
        LogToggle.IsChecked = _log!.IsOn;
        LogToggle.Content = _log.IsOn ? "Stop log" : "Start log";
    }

    /// <param name="range">How far back the averages go.</param>
    public void Update(Snapshot snapshot, TimeSpan range)
    {
        _snapshot = snapshot;
        if (_list is not null) _list.Range = range;
        // Lowest and highest do not follow the choice, so the column says what it covers.
        AverageTitle.Text = $"Avg {range.TotalSeconds} sec";
        Refresh();
    }

    void Refresh()
    {
        if (_snapshot is null || _list is null || _preferences is null) return;
        _list.Update(_snapshot, _preferences.Current);
        HiddenToggle.Content = _list.HiddenCount == 0 ? "Show hidden" : $"Show hidden ({_list.HiddenCount})";
        ExpandAll.IsEnabled = CollapseAll.IsEnabled = _list.Search.Trim() == ""; // A search opens every group with a match.
        Empty.Text = _list.Items.Count > 0 ? ""
            : _list.Search.Trim() == "" ? "Reading the sensors…"
            : $"No sensor matches “{_list.Search.Trim()}”." + (_list.HiddenMatches, _list.ShowHidden) switch
            {
                (0, _) or (_, true) => "",
                (1, _) => " One hidden sensor does.",
                var (n, _) => $" {n} hidden sensors do."
            };
    }

    void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_list is null) return;
        _list.Search = SearchBox.Text;
        Refresh();
    }

    void OnHiddenToggled(object sender, RoutedEventArgs e)
    {
        if (_list is null) return;
        _list.ShowHidden = HiddenToggle.IsChecked == true;
        Refresh();
    }

    static SensorRow RowOf(object sender) => (SensorRow)((FrameworkElement)sender).DataContext;

    void Change(Func<Settings, Settings> change)
    {
        _preferences!.Change(change);
        Refresh();
    }

    void OnRename(object sender, RoutedEventArgs e) => RowOf(sender).IsEditing = true;

    void OnHide(object sender, RoutedEventArgs e)
    {
        SensorRow row = RowOf(sender);
        Change(s => s.Hide(row.Sensor.Id, !row.IsHidden));
    }

    void OnPin(object sender, RoutedEventArgs e)
    {
        SensorRow row = RowOf(sender);
        Change(s => s.Pin(row.Sensor.Id, !row.IsPinned));
    }

    void OnGroupClick(object sender, RoutedEventArgs e) => Toggle((GroupHeader)((FrameworkElement)sender).DataContext);

    void Toggle(GroupHeader header) => Change(s => s.Collapse(header.Key, header.IsExpanded));

    /// <summary>Closes the devices only, so that opening one again shows its kinds as they were.</summary>
    void OnCollapseAll(object sender, RoutedEventArgs e)
    {
        string[] devices = [.. _list!.Items.OfType<GroupHeader>().Where(h => h.IsDevice).Select(h => h.Key)];
        Change(s => s with { Collapsed = s.Collapsed.Union(devices) });
    }

    void OnExpandAll(object sender, RoutedEventArgs e) => Change(s => s with { Collapsed = [] });

    /// <summary>The keys of a tree: left closes a group or goes up to it, right opens it.</summary>
    void OnRowKey(object sender, KeyEventArgs e)
    {
        // Keys typed into the name box or pressed on a button are not meant for the row.
        if (e.OriginalSource is not ListBoxItem { DataContext: SensorListItem item }) return;
        switch (e.Key, item)
        {
            case (Key.F2, SensorRow row): row.IsEditing = true; break;
            case (Key.Enter or Key.Space, GroupHeader { CanToggle: true } header): Toggle(header); break;
            case (Key.Left, GroupHeader { CanToggle: true, IsExpanded: true } header): Toggle(header); break;
            case (Key.Right, GroupHeader { CanToggle: true, IsExpanded: false } header): Toggle(header); break;
            case (Key.Left, _): GoTo(_list!.GroupOf(item)); break;
            case (Key.Right, _): break;
            default: return;
        }
        e.Handled = true;
    }

    void GoTo(GroupHeader? header)
    {
        if (header is null) return;
        Rows.SelectedItem = header;
        Rows.ScrollIntoView(header);
        Rows.UpdateLayout();
        (Rows.ItemContainerGenerator.ContainerFromItem(header) as ListBoxItem)?.Focus();
    }

    void OnNameBoxShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        var box = (TextBox)sender;
        if (!box.IsVisible || box.DataContext is not SensorRow row) return;
        box.Text = row.Name;
        // The box cannot take the focus before it has been laid out.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => { box.Focus(); box.SelectAll(); });
    }

    void OnNameBoxKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        FinishRename((TextBox)sender, keep: e.Key == Key.Enter);
        // Back to the row, so that the arrow keys go on from here.
        (Rows.ItemContainerGenerator.ContainerFromItem(((TextBox)sender).DataContext) as ListBoxItem)?.Focus();
        e.Handled = true;
    }

    void OnNameBoxLeft(object sender, KeyboardFocusChangedEventArgs e) => FinishRename((TextBox)sender, keep: true);

    void FinishRename(TextBox box, bool keep)
    {
        if (box.DataContext is not SensorRow { IsEditing: true } row) return;
        row.IsEditing = false;
        if (keep) Change(s => s.Rename(row.Sensor, box.Text));
    }
}
