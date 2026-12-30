using HardwareMonitor.Core;
using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.App;

/// <summary>The words for an alert. The status line and the notification say the same.</summary>
static class AlertText
{
    public static Alert? Worst(IReadOnlyList<Alert> alerts) => alerts.MaxBy(a => a.Value - a.Limit);

    public static string Headline(Alert alert, Settings settings) =>
        $"{Part(alert.Sensor, settings)} is {(alert.Sensor.Type == SensorType.Temperature ? "too hot" : "over its limit")}";

    public static string Detail(Alert alert, Settings settings)
    {
        SensorType type = alert.Sensor.Type;
        string advice = type != SensorType.Temperature ? ""
            : alert.Sensor.Group == DeviceGroup.Storage ? " Check the airflow around the drive."
            : $" Check the {Part(alert.Sensor, settings)} cooler and the airflow.";
        return $"{Format.WithUnit(alert.Value, type)}, with the limit set to {Format.WithUnit(alert.Limit, type)}.{advice}";
    }

    public static string Part(SensorInfo sensor, Settings settings) =>
        settings.Names.TryGetValue(sensor.Id, out string? own) ? own : sensor.Group switch
        {
            DeviceGroup.Cpu => "CPU",
            DeviceGroup.Gpu => "GPU",
            DeviceGroup.Storage => sensor.Device,
            _ => sensor.Name
        };
}

/// <summary>
/// Lets one notification per sensor through every 15 minutes. A part that keeps crossing its limit under
/// changing load would otherwise report all day. The tray icon still shows every alert.
/// </summary>
sealed class NotificationGate
{
    static readonly TimeSpan Quiet = TimeSpan.FromMinutes(15);
    readonly Dictionary<string, DateTimeOffset> _last = [];

    public bool Allows(Alert alert, DateTimeOffset now)
    {
        if (_last.TryGetValue(alert.Sensor.Id, out DateTimeOffset last) && now >= last && now - last < Quiet) return false;
        _last[alert.Sensor.Id] = now;
        return true;
    }
}
