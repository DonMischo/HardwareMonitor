using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using HardwareMonitor.Core;
using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.App;

abstract class SensorListItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}

/// <summary>The line above the sensors of one device, or above those of one kind within a device.</summary>
/// <param name="key">What the settings remember a closed group by.</param>
sealed class GroupHeader(string key, string name, bool isDevice) : SensorListItem
{
    int _count;
    bool _isExpanded = true, _canToggle = true;

    public string Key => key;
    public string Name => name;
    public bool IsDevice => isDevice;
    /// <summary>How many sensors the group shows when it is open.</summary>
    public int Count { get => _count; set => Set(ref _count, value); }
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
    /// <summary>False during a search, which opens every group that has a match.</summary>
    public bool CanToggle { get => _canToggle; set => Set(ref _canToggle, value); }

    /// <summary>What a screen reader says for the line.</summary>
    public override string ToString() => $"{Name}, {Count} {(Count == 1 ? "sensor" : "sensors")}, {(IsExpanded ? "expanded" : "collapsed")}";
}

/// <summary>One sensor. It stays the same object while its values change, so a name being typed is not lost.</summary>
sealed class SensorRow(SensorInfo sensor) : SensorListItem
{
    string _name = sensor.Name, _now = "", _average = "", _lowest = "", _highest = "";
    string? _ownName;
    bool _isPinned, _isHidden, _isEditing;

    public SensorInfo Sensor => sensor;
    public string Kind { get; } = Format.Kind(sensor.Type);
    public string Name { get => _name; set => Set(ref _name, value); }
    /// <summary>The name the hardware reports, or null while that is the one shown.</summary>
    public string? OwnName { get => _ownName; set => Set(ref _ownName, value); }
    public string Now { get => _now; set => Set(ref _now, value); }
    /// <summary>Over the time range chosen in the window.</summary>
    public string Average { get => _average; set => Set(ref _average, value); }
    public string Lowest { get => _lowest; set => Set(ref _lowest, value); }
    public string Highest { get => _highest; set => Set(ref _highest, value); }
    public bool IsPinned { get => _isPinned; set => Set(ref _isPinned, value); }
    public bool IsHidden { get => _isHidden; set => Set(ref _isHidden, value); }
    public bool IsEditing { get => _isEditing; set => Set(ref _isEditing, value); }

    /// <summary>What a screen reader says for the row.</summary>
    public override string ToString() => $"{Name}, {Kind}, {Now}";
}

/// <summary>Every sensor, grouped by device and then by kind, filtered by a search.</summary>
sealed class SensorList(SensorHistory history)
{
    static readonly DeviceGroup[] GroupOrder = [DeviceGroup.Cpu, DeviceGroup.Gpu, DeviceGroup.Board, DeviceGroup.Memory, DeviceGroup.Storage, DeviceGroup.Network];
    static readonly SensorType[] TypeOrder = [SensorType.Temperature, SensorType.Load, SensorType.Power, SensorType.Fan, SensorType.Clock, SensorType.Voltage];

    readonly Dictionary<string, SensorRow> _rows = [];
    readonly Dictionary<string, GroupHeader> _headers = [];

    public ObservableCollection<SensorListItem> Items { get; } = [];
    public string Search { get; set; } = "";
    public bool ShowHidden { get; set; }
    /// <summary>How far back the averages go.</summary>
    public TimeSpan Range { get; set; } = TimeSpan.FromSeconds(10);
    /// <summary>How many hidden sensors there are, without regard to the search.</summary>
    public int HiddenCount { get; private set; }
    /// <summary>How many hidden sensors the search would find.</summary>
    public int HiddenMatches { get; private set; }

    public void Update(Snapshot snapshot, Settings settings)
    {
        string[] words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool searching = words.Length > 0;
        var wanted = new List<SensorListItem>();
        HiddenCount = HiddenMatches = 0;

        foreach (DeviceGroup group in GroupOrder)
            foreach (var device in snapshot.Groups[group].Readings.GroupBy(r => r.Sensor.Device))
            {
                var rows = new List<SensorRow>();
                foreach (SensorReading reading in device.OrderBy(r => Rank(r.Sensor.Type)))
                {
                    SensorRow row = Refresh(reading, settings);
                    bool matches = Matches(row, words);
                    if (row.IsHidden) HiddenCount++;
                    if (row.IsHidden && matches) HiddenMatches++;
                    if (row.IsEditing || matches && (ShowHidden || !row.IsHidden)) rows.Add(row);
                }
                if (rows.Count == 0) continue;
                string key = $"{group}/{device.Key}";
                GroupHeader header = Header(key, device.Key, isDevice: true, rows.Count);
                wanted.Add(header);
                if (!header.IsExpanded) continue;
                foreach (var kind in rows.GroupBy(r => r.Kind))
                {
                    header = Header($"{key}/{kind.Key}", kind.Key, isDevice: false, kind.Count());
                    wanted.Add(header);
                    if (!header.IsExpanded) continue;
                    foreach (SensorRow row in kind)
                    {
                        row.Average = Format.WithUnit(history.Average(row.Sensor, snapshot.Time - Range), row.Sensor.Type);
                        wanted.Add(row);
                    }
                }
            }
        Show(wanted);

        GroupHeader Header(string key, string name, bool isDevice, int count)
        {
            if (!_headers.TryGetValue(key, out GroupHeader? header)) _headers[key] = header = new GroupHeader(key, name, isDevice);
            header.Count = count;
            header.CanToggle = !searching;
            header.IsExpanded = searching || !settings.Collapsed.Contains(key);
            return header;
        }
    }

    /// <summary>The group an item is in, or null for a device.</summary>
    public GroupHeader? GroupOf(SensorListItem item) => item is GroupHeader { IsDevice: true } ? null
        : Items.Take(Items.IndexOf(item)).OfType<GroupHeader>().LastOrDefault(h => item is SensorRow || h.IsDevice);

    static int Rank(SensorType type) => Array.IndexOf(TypeOrder, type) is >= 0 and var i ? i : TypeOrder.Length + (int)type;

    SensorRow Refresh(SensorReading reading, Settings settings)
    {
        SensorInfo sensor = reading.Sensor;
        if (!_rows.TryGetValue(sensor.Id, out SensorRow? row)) _rows[sensor.Id] = row = new SensorRow(sensor);
        (float Low, float High)? extremes = history.Extremes(sensor);
        row.Name = settings.NameOf(sensor);
        row.OwnName = row.Name == sensor.Name ? null : sensor.Name;
        row.Now = Format.WithUnit(reading.Value, sensor.Type);
        row.Lowest = Format.WithUnit(extremes?.Low, sensor.Type);
        row.Highest = Format.WithUnit(extremes?.High, sensor.Type);
        row.IsPinned = settings.Pinned.Contains(sensor.Id);
        row.IsHidden = settings.IsHidden(sensor, extremes?.High);
        return row;
    }

    static bool Matches(SensorRow row, string[] words) => words.All(w =>
        row.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || row.Sensor.Name.Contains(w, StringComparison.OrdinalIgnoreCase)
        || row.Sensor.Device.Contains(w, StringComparison.OrdinalIgnoreCase) || row.Kind.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>Only adds and removes what changed, so the list keeps its scroll position and selection.</summary>
    void Show(List<SensorListItem> wanted)
    {
        if (Items.SequenceEqual(wanted)) return;
        var keep = wanted.ToHashSet();
        for (int i = Items.Count - 1; i >= 0; i--)
            if (!keep.Contains(Items[i])) Items.RemoveAt(i);
        for (int i = 0; i < wanted.Count; i++)
        {
            if (i < Items.Count && Items[i] == wanted[i]) continue;
            int old = Items.IndexOf(wanted[i]);
            if (old >= 0) Items.Move(old, i);
            else Items.Insert(i, wanted[i]);
        }
    }
}
