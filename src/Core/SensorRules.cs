using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.Core;

/// <summary>Corrects what the library reports. Every rule comes from the phase 0 recordings.</summary>
public static partial class SensorRules
{
    public static DeviceGroup? GroupOf(HardwareType type) => type switch
    {
        HardwareType.Cpu => DeviceGroup.Cpu,
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => DeviceGroup.Gpu,
        HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController => DeviceGroup.Board,
        HardwareType.Storage => DeviceGroup.Storage,
        HardwareType.Network => DeviceGroup.Network,
        HardwareType.Memory => DeviceGroup.Memory,
        _ => null
    };

    public static SensorInfo Describe(string id, bool idIsShared, string name, SensorType type, DeviceGroup group, string device) =>
        // The library gives "GPU Bus" and "GPU Memory" the same id, so the name has to tell them apart.
        new(idIsShared ? $"{id}/{name}" : id, name, type, group, device.Trim(), RoleOf(name, type));

    static SensorRole RoleOf(string name, SensorType type) => (type, name) switch
    {
        (SensorType.Temperature, "Warning Temperature" or "Critical Temperature") => SensorRole.Limit,
        (SensorType.Temperature, "Temperature Sensor Resolution") => SensorRole.Fixed,
        (SensorType.Temperature, _) when name.StartsWith("Thermal Sensor ") => SensorRole.Fixed,
        (SensorType.Timing, _) => SensorRole.Fixed,
        (SensorType.Data, "Capacity" or "Total Space") => SensorRole.Fixed,
        (SensorType.SmallData, "GPU Memory Total") => SensorRole.Fixed,
        (SensorType.Level, "Available Spare Threshold") => SensorRole.Fixed,
        _ => SensorRole.Live
    };

    /// <summary>Turns placeholder values into "no value".</summary>
    public static float? Clean(SensorInfo sensor, float? value)
    {
        if (value is not { } v || !float.IsFinite(v)) return null;
        if (v != 0) return v;
        return (sensor.Group, sensor.Type) switch
        {
            // Without the driver the library reports 0 W. A running CPU never uses 0 W.
            (DeviceGroup.Cpu, SensorType.Power) => null,
            // Drives report 0 °C when the value could not be read.
            (DeviceGroup.Storage, SensorType.Temperature) => null,
            _ => v
        };
    }

    /// <summary>Windows lists every filter layer of an adapter as an adapter of its own, such as "WLAN-QoS Packet Scheduler-0000".</summary>
    public static bool IsFilterLayer(string adapterName) => FilterLayer().IsMatch(adapterName);

    [GeneratedRegex(@"-\d{4}$")]
    private static partial Regex FilterLayer();

    /// <summary>
    /// Whether to hide a sensor the user has not decided about. It uses the highest value seen,
    /// so a fan that stops after it has been running stays visible.
    /// </summary>
    public static bool HiddenByDefault(SensorInfo sensor, float? highest) =>
        sensor.Role != SensorRole.Live
        || highest is null
        || sensor is { Group: DeviceGroup.Board, Type: SensorType.Fan } && highest == 0
        // Inputs with nothing connected read far below room temperature.
        || sensor is { Group: DeviceGroup.Board, Type: SensorType.Temperature } && highest < 18;
}
