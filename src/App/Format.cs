using System.Globalization;
using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.App;

/// <summary>Turns values into text. The interface is English, so numbers use a decimal point on every PC.</summary>
static class Format
{
    static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    public const string Missing = "–";

    public static string Whole(float? value) => value is { } v ? MathF.Round(v, MidpointRounding.AwayFromZero).ToString("0", Culture) : Missing;

    public static string Celsius(float? value) => value is null ? Missing : $"{Whole(value)} °C";

    public static string Rpm(float? value) => value switch { null => Missing, 0 => "Stopped", _ => $"{Whole(value)} rpm" };

    public static string BytesPerSecond(float? value) => value switch
    {
        null => Missing,
        < 1e6f => $"{Whole(value / 1e3f)} KB/s",
        < 99.95e6f => string.Create(Culture, $"{value / 1e6f:0.0} MB/s"),
        _ => $"{Whole(value / 1e6f)} MB/s"
    };

    public static string UsedOf(float used, float total) => string.Create(Culture, $"{used:0.0} of {total:0} GB");

    public static string WithUnit(float value, SensorType type) => type switch
    {
        SensorType.Temperature => Celsius(value),
        SensorType.Load or SensorType.Control or SensorType.Level => $"{Whole(value)} %",
        SensorType.Power => value < 10 ? string.Create(Culture, $"{value:0.0} W") : $"{Whole(value)} W",
        SensorType.Fan => Rpm(value),
        SensorType.Throughput => BytesPerSecond(value),
        SensorType.Voltage => string.Create(Culture, $"{value:0.000} V"),
        SensorType.Current => string.Create(Culture, $"{value:0.00} A"),
        SensorType.Clock => $"{Whole(value)} MHz",
        SensorType.Data => string.Create(Culture, $"{value:0.0} GB"),
        SensorType.SmallData => $"{Whole(value)} MB",
        SensorType.Timing => string.Create(Culture, $"{value:0.##} ns"),
        SensorType.TimeSpan => $"{Whole(value / 3600)} hours",
        _ => value.ToString("0.##", Culture)
    };

    public static string WithUnit(float? value, SensorType type) => value is { } v ? WithUnit(v, type) : Missing;

    public static string Kind(SensorType type) => type switch
    {
        SensorType.SmallData => "Data",
        SensorType.TimeSpan => "Time",
        SensorType.Throughput => "Speed",
        _ => type.ToString()
    };

    public static string Ago(TimeSpan age)
    {
        int seconds = (int)Math.Round(age.TotalSeconds);
        if (seconds < 1) return "Now";
        if (seconds < 100) return seconds == 1 ? "1 second ago" : $"{seconds} seconds ago";
        double minutes = Math.Round(age.TotalMinutes);
        return minutes == 60 ? "1 hour ago" : $"{minutes} minutes ago";
    }
}
