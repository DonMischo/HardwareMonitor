using System.Collections.ObjectModel;
using HardwareMonitor.Core;
using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.App;

/// <summary>One fan that can be set. It stays the same object while its values change, so a slider being moved is not disturbed.</summary>
sealed class FanRow(string id) : SensorListItem
{
    string _name = "", _speed = "", _power = "", _note = "";
    bool _isFixed, _isProblem;
    double _percent = 100;

    public string Id => id;
    public string Name { get => _name; set => Set(ref _name, value); }
    /// <summary>Turns per minute.</summary>
    public string Speed { get => _speed; set => Set(ref _speed, value); }
    /// <summary>What the board drives the fan with now.</summary>
    public string Power { get => _power; set => Set(ref _power, value); }
    /// <summary>Why the fan does not run at the chosen speed.</summary>
    public string Note { get => _note; set => Set(ref _note, value); }
    public bool IsProblem { get => _isProblem; set => Set(ref _isProblem, value); }
    public bool IsFixed { get => _isFixed; set => Set(ref _isFixed, value); }
    /// <summary>Where the slider is.</summary>
    public double Percent { get => _percent; set => Set(ref _percent, value); }
    /// <summary>The slider has moved, but the new speed has not been passed on yet.</summary>
    public bool IsMoving { get; set; }

    public override string ToString() => $"{Name}, {Speed}, {(IsFixed ? $"fixed at {Percent} %" : "automatic")}";
}

sealed class FanList(SensorHistory history, Access access)
{
    const int Step = 5;
    readonly Dictionary<string, FanRow> _rows = [];

    public ObservableCollection<FanRow> Rows { get; } = [];
    /// <summary>Why there is no fan, or which ones are left out.</summary>
    public string Note { get; private set; } = "";

    public void Update(Snapshot snapshot, Settings settings)
    {
        GroupSnapshot board = snapshot.Groups[DeviceGroup.Board];
        var readings = board.Readings.Where(r => r.Sensor.Type is SensorType.Fan or SensorType.Control).DistinctBy(r => r.Sensor.Id).ToDictionary(r => r.Sensor.Id);
        var wanted = new List<FanRow>();
        int still = 0;
        foreach (FanState state in snapshot.Fans)
        {
            if (!readings.TryGetValue(FanControl.SpeedSensorOf(state.Id), out SensorReading speed)) continue;
            // Every board has connectors that nothing is plugged into.
            if (state.Percent is null && history.Extremes(speed.Sensor) is not { High: > 0 }) { still++; continue; }
            if (!_rows.TryGetValue(state.Id, out FanRow? row)) _rows[state.Id] = row = new FanRow(state.Id);
            float? power = readings.TryGetValue(state.Id, out SensorReading control) ? control.Value : null;
            row.Name = settings.NameOf(speed.Sensor);
            row.Speed = Format.Rpm(speed.Value);
            row.Power = Format.WithUnit(power, SensorType.Control);
            row.Note = Words(state);
            row.IsProblem = state.Mode == FanMode.Failed;
            // The settings are ahead of the reader thread.
            int? chosen = settings.Fans.TryGetValue(state.Id, out int c) ? Math.Clamp(c, FanControl.Lowest, 100) : null;
            row.IsFixed = chosen is not null;
            if (!row.IsMoving) row.Percent = chosen ?? Nearest(power);
            wanted.Add(row);
        }
        if (!Rows.SequenceEqual(wanted))
        {
            Rows.Clear();
            foreach (FanRow row in wanted) Rows.Add(row);
        }
        Note = snapshot.Fans.Count > 0 ? still switch
            {
                0 => "",
                1 => "One connector has no turning fan and is not shown.",
                _ => $"{still} connectors have no turning fan and are not shown."
            }
            : board.State == GroupState.Opening ? "Reading the board…"
            : board.State == GroupState.Failed ? "The board could not be read."
            : (access.Elevated, access.Driver) switch
            {
                (true, true) => "The fans of this board cannot be set. So far this only works with the chip Nuvoton NCT6798D.",
                (false, true) => "Setting fans needs admin rights.",
                (true, false) => "Setting fans needs the PawnIO driver.",
                _ => "Setting fans needs admin rights and the PawnIO driver."
            };
    }

    /// <summary>Choosing a fixed speed starts where the fan is, so nothing jumps.</summary>
    public static int Nearest(float? power) => Math.Clamp((int)MathF.Round((power ?? 100) / Step) * Step, FanControl.Lowest, 100);

    public static string Words(FanState state) => (state.Mode, state.Reason) switch
    {
        (FanMode.Automatic or FanMode.Fixed, _) => "",
        (FanMode.Paused, FanReason.TooHot) => $"At full speed while the PC is hot. {state.Percent} % comes back a minute after it has cooled down.",
        (FanMode.Paused, FanReason.NoTemperature) => "On automatic until the CPU temperature is known.",
        (FanMode.Paused, _) => "Being set…",
        (_, FanReason.Stopped) => $"Back on automatic, because the fan stopped at {state.Percent} %.",
        (_, FanReason.Interfered) => "Back on automatic, because another program keeps changing this fan.",
        (_, FanReason.Unprotected) => "Back on automatic, because the process that guards the fans could not run.",
        _ when state.Percent is null => "The board has not taken this fan back yet. Trying again.",
        _ => "Back on automatic, because the board did not accept the speed."
    };
}
