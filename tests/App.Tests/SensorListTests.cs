using System.Collections.Specialized;
using HardwareMonitor.Core;
using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.App.Tests;

public class SensorListTests
{
    readonly Replayed _pc = new(Replayed.Full);
    readonly SensorList _list;
    Settings _settings = new();

    public SensorListTests()
    {
        _list = new SensorList(_pc.History);
        Update();
    }

    void Update() => _list.Update(_pc.Snapshot, _settings);
    void Search(string text) { _list.Search = text; Update(); }
    SensorRow[] Rows => [.. _list.Items.OfType<SensorRow>()];
    GroupHeader[] Headers => [.. _list.Items.OfType<GroupHeader>()];
    void Collapse(string key, bool collapse = true) { _settings = _settings.Collapse(key, collapse); Update(); }
    SensorRow Row(string name, SensorType type) => Rows.Single(r => r.Sensor.Name == name && r.Sensor.Type == type);

    [Fact]
    public void Lists_every_sensor_once_below_its_device()
    {
        _list.ShowHidden = true;
        Update();
        int all = _pc.Snapshot.Groups.Values.Sum(g => g.Readings.Count);
        Assert.Equal(all, Rows.Length);
        Assert.Equal(all, Rows.Distinct().Count());
        string device = "", kind = "";
        foreach (SensorListItem item in _list.Items)
            if (item is GroupHeader { IsDevice: true } d) device = d.Name;
            else if (item is GroupHeader k) kind = k.Name;
            else Assert.Equal((device, kind), (((SensorRow)item).Sensor.Device, ((SensorRow)item).Kind));
        Assert.Equal(["Intel Core i9-9900K", "Temperature"], _list.Items.Take(2).Cast<GroupHeader>().Select(h => h.Name));
        Assert.Equal(all, Headers.Where(h => h.IsDevice).Sum(h => h.Count));
        Assert.Equal(all, Headers.Where(h => !h.IsDevice).Sum(h => h.Count));
        Assert.Equal(Headers.Length, Headers.Select(h => h.Key).Distinct().Count());
        Assert.Equal(SensorType.Temperature, Rows[0].Sensor.Type);
    }

    [Fact]
    public void Hidden_sensors_are_counted_and_left_out()
    {
        int all = _pc.Snapshot.Groups.Values.Sum(g => g.Readings.Count);
        Assert.InRange(_list.HiddenCount, 1, all - 1);
        Assert.Equal(all - _list.HiddenCount, Rows.Length);
        Assert.DoesNotContain(Rows, r => r.Sensor.Name == "Warning Temperature");
    }

    [Fact]
    public void Shows_now_lowest_and_highest()
    {
        SensorRow r = Row("CPU Package", SensorType.Temperature);
        Assert.Equal(("100 °C", "99 °C", "100 °C"), (r.Now, r.Lowest, r.Highest));
    }

    [Fact]
    public void The_average_covers_the_chosen_time()
    {
        SensorRow r = Row("CPU Package", SensorType.Temperature);
        float[] values = [.. _pc.History.Recent(r.Sensor, Replayed.Start).Select(p => p.Value)];
        Assert.Equal(Format.WithUnit((values[0] / 2 + values[1] + values[2] / 2) / 2, SensorType.Temperature), r.Average);
        _list.Range = TimeSpan.Zero;
        Update();
        Assert.All(Rows.Where(x => x.Sensor is { Role: SensorRole.Live, Group: DeviceGroup.Cpu }), x => Assert.Equal(x.Now, x.Average));
    }

    [Theory]
    [InlineData("rtx 4090 temperature")]
    [InlineData("TEMPERATURE geforce")]
    public void Every_word_of_the_search_has_to_match(string text)
    {
        Search(text);
        Assert.NotEmpty(Rows);
        Assert.All(Rows, r => Assert.Equal((DeviceGroup.Gpu, SensorType.Temperature), (r.Sensor.Group, r.Sensor.Type)));
        Assert.Equal(["NVIDIA GeForce RTX 4090", "Temperature"], Headers.Select(h => h.Name));
    }

    [Fact]
    public void A_renamed_sensor_is_found_by_both_names()
    {
        _settings = _settings.Rename(Row("Fan #2", SensorType.Fan).Sensor, "CPU fan");
        Search("cpu fan");
        Assert.Equal(("CPU fan", "Fan #2"), (Assert.Single(Rows).Name, Rows[0].OwnName));
        Search("fan #2"); // The board also lists the control of the same fan.
        Assert.Equal([("CPU fan", SensorType.Fan), ("Fan #2", SensorType.Control)], Rows.Select(r => (r.Name, r.Sensor.Type)));
    }

    [Fact]
    public void Says_how_many_hidden_sensors_a_search_would_find()
    {
        Search("warning temperature");
        Assert.Empty(_list.Items);
        Assert.True(_list.HiddenMatches > 0);
    }

    [Fact]
    public void Hiding_one_row_leaves_the_others_untouched()
    {
        SensorRow gone = Row("Fan #2", SensorType.Fan);
        var changes = new List<NotifyCollectionChangedAction>();
        _list.Items.CollectionChanged += (_, e) => changes.Add(e.Action);
        Update();
        Assert.Empty(changes);
        _settings = _settings.Hide(gone.Sensor.Id, true);
        Update();
        Assert.Equal([NotifyCollectionChangedAction.Remove], changes);
        _settings = _settings.Hide(gone.Sensor.Id, false);
        Update();
        Assert.Equal([NotifyCollectionChangedAction.Remove, NotifyCollectionChangedAction.Add], changes);
        Assert.Same(gone, Row("Fan #2", SensorType.Fan));
    }

    [Fact]
    public void A_closed_kind_keeps_its_line_and_its_count()
    {
        int before = Rows.Length;
        GroupHeader kind = Headers.First(h => h is { IsDevice: false, Name: "Clock" });
        SensorRow row = Rows.First(r => r.Kind == "Clock");
        Assert.Same(kind, _list.GroupOf(row));
        Collapse(kind.Key);
        Assert.Equal((false, before - kind.Count), (kind.IsExpanded, Rows.Length));
        Assert.Contains(kind, _list.Items);
        Assert.Equal($"Clock, {kind.Count} sensors, collapsed", kind.ToString());
        Collapse(kind.Key, false);
        Assert.Equal(before, Rows.Length);
        Assert.Contains(row, Rows);
    }

    [Fact]
    public void A_closed_device_hides_its_kinds_and_leaves_them_as_they_were()
    {
        GroupHeader device = Headers[0], kind = Headers[1];
        Assert.Same(device, _list.GroupOf(kind));
        Collapse(kind.Key);
        Collapse(device.Key);
        Assert.DoesNotContain(Rows, r => r.Sensor.Device == device.Name);
        Assert.True(_list.Items[1] is GroupHeader { IsDevice: true });
        Collapse(device.Key, false);
        Assert.False(kind.IsExpanded);
        Assert.Contains(Rows, r => r.Sensor.Device == device.Name);
    }

    [Fact]
    public void A_search_opens_closed_groups_until_it_ends()
    {
        GroupHeader device = Headers[0];
        Collapse(device.Key);
        Search("cpu package temperature");
        Assert.Single(Rows);
        Assert.Equal((true, false), (device.IsExpanded, device.CanToggle));
        Search("");
        Assert.Equal((false, true), (device.IsExpanded, device.CanToggle));
    }

    [Fact]
    public void A_row_being_renamed_stays_while_the_search_changes()
    {
        SensorRow row = Row("Fan #2", SensorType.Fan);
        row.IsEditing = true;
        Search("nothing like this");
        Assert.Same(row, Assert.Single(Rows));
    }
}
