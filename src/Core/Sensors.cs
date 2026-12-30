using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.Core;

/// <summary>Devices that are opened and polled together, in opening order: memory is by far the slowest.</summary>
public enum DeviceGroup { Cpu, Gpu, Network, Storage, Board, Memory }

public enum SensorRole
{
    /// <summary>A changing measurement.</summary>
    Live,
    /// <summary>A threshold the device reports about itself, such as a drive's warning temperature.</summary>
    Limit,
    /// <summary>A constant, such as a capacity or a memory timing.</summary>
    Fixed
}

public sealed record SensorInfo(string Id, string Name, SensorType Type, DeviceGroup Group, string Device, SensorRole Role);

/// <param name="Value">Null when the sensor exists but has no usable value.</param>
public readonly record struct SensorReading(SensorInfo Sensor, float? Value);

/// <summary>
/// Where readings come from. Calls block. A group may be read while another one is still opening,
/// but is never read before its own <see cref="Open"/> has returned, also when it is opened again.
/// </summary>
public interface ISensorSource : IDisposable
{
    /// <summary>Opening a group again closes it first. Some chips need that after the PC has slept.</summary>
    void Open(DeviceGroup group);
    IReadOnlyList<SensorReading> Read(DeviceGroup group);
}
