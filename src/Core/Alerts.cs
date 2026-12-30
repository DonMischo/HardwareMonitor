using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.Core;

/// <summary>A sensor together with the limit it is held against. The dashboard uses this for headroom.</summary>
public sealed record LimitCheck(SensorInfo Sensor, float? Value, float Limit)
{
    public float? Headroom => Limit - Value;
}

public sealed record Alert(SensorInfo Sensor, float Value, float Limit, DateTimeOffset Since);

public static class Limits
{
    /// <summary>The CPU slows itself down at its own maximum, so warn a little before that.</summary>
    const float CpuMargin = 5;
    const float Gpu = 83;
    const float DriveWithoutOwnLimit = 70;

    /// <summary>The limits that apply to one group: the user's own first, then the default for the main temperature of each device.</summary>
    public static IReadOnlyList<LimitCheck> Check(IReadOnlyList<SensorReading> readings, IReadOnlyDictionary<string, float> userLimits)
    {
        var checks = new List<LimitCheck>();
        foreach ((SensorInfo sensor, float? value) in readings)
        {
            if (sensor.Role != SensorRole.Live) continue;
            float? limit = userLimits.TryGetValue(sensor.Id, out float own) ? own : Default(sensor, readings);
            if (limit is { } l) checks.Add(new LimitCheck(sensor, value, l));
        }
        return checks;
    }

    static float? Default(SensorInfo sensor, IReadOnlyList<SensorReading> readings)
    {
        if (sensor.Type != SensorType.Temperature) return null;
        return (sensor.Group, sensor.Name) switch
        {
            (DeviceGroup.Cpu, "CPU Package") => CpuMaximum(sensor.Device, readings) - CpuMargin,
            (DeviceGroup.Gpu, "GPU Core") => Gpu,
            (DeviceGroup.Storage, "Composite Temperature" or "Temperature") =>
                Find(readings, sensor.Device, "Warning Temperature") is { } w and > 0 ? w : DriveWithoutOwnLimit,
            _ => null
        };
    }

    /// <summary>The CPU reports how far each core is from its maximum, so temperature plus distance is the maximum.</summary>
    static float? CpuMaximum(string device, IReadOnlyList<SensorReading> readings) =>
        Find(readings, device, "CPU Core #1") + Find(readings, device, "CPU Core #1 Distance to TjMax");

    static float? Find(IReadOnlyList<SensorReading> readings, string device, string name)
    {
        foreach ((SensorInfo s, float? value) in readings)
            if (s.Type == SensorType.Temperature && s.Name == name && s.Device == device) return value;
        return null;
    }
}

/// <summary>Raises an alert once a value has stayed over its limit, and clears it once the value is clearly below again.</summary>
public sealed class AlertEngine
{
    static readonly TimeSpan Hold = TimeSpan.FromSeconds(10);
    /// <summary>Longer than the slowest polling rate. A larger gap means the PC slept, so the wait starts over.</summary>
    static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(90);
    const float ClearBelow = 5;

    readonly Dictionary<string, State> _states = [];

    public IReadOnlyList<Alert> Active => [.. _states.Values.Where(s => s.Alert is not null).Select(s => s.Alert!)];

    /// <summary>Takes all checks of one group. Sensors of that group that are no longer listed lose their alert.</summary>
    public (IReadOnlyList<Alert> Raised, IReadOnlyList<Alert> Cleared) Update(
        DeviceGroup group, DateTimeOffset now, IReadOnlyList<LimitCheck> checks)
    {
        List<Alert> raised = [], cleared = [];

        foreach (string id in _states.Keys.ToArray())
        {
            if (_states[id].Group != group || checks.Any(c => c.Sensor.Id == id)) continue;
            if (_states[id].Alert is { } gone) cleared.Add(gone);
            _states.Remove(id);
        }

        foreach (LimitCheck check in checks)
        {
            // Without a value we know nothing new: keep an alert, and do not start one.
            if (check.Value is not { } value) continue;
            string id = check.Sensor.Id;
            State? state = _states.GetValueOrDefault(id);

            if (state?.Alert is { } alert)
            {
                if (value > check.Limit - ClearBelow)
                    _states[id] = state with { Alert = alert with { Value = value, Limit = check.Limit }, LastSeen = now };
                else
                {
                    cleared.Add(alert);
                    _states.Remove(id);
                }
            }
            else if (value < check.Limit)
            {
                _states.Remove(id);
            }
            else if (state is null || now < state.LastSeen || now - state.LastSeen > MaxGap)
            {
                _states[id] = new State(group, now, now, null);
            }
            else if (now - state.Since >= Hold)
            {
                var fresh = new Alert(check.Sensor, value, check.Limit, state.Since);
                _states[id] = state with { Alert = fresh, LastSeen = now };
                raised.Add(fresh);
            }
            else
            {
                _states[id] = state with { LastSeen = now };
            }
        }
        return (raised, cleared);
    }

    sealed record State(DeviceGroup Group, DateTimeOffset Since, DateTimeOffset LastSeen, Alert? Alert);
}
