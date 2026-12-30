using HardwareMonitor.Core;

namespace HardwareMonitor.App;

/// <summary>Everything the dashboard shows at one moment. Built fresh for every update and never changed.</summary>
sealed record DashboardView(
    StatusView Status, PartView Cpu, PartView Gpu,
    IReadOnlyList<MeterView> Memory, string? MemoryNote,
    IReadOnlyList<DriveView> Drives, string? DrivesNote,
    IReadOnlyList<ValueView> Fans, string? FansNote,
    IReadOnlyList<ValueView> Network, string? NetworkNote,
    IReadOnlyList<ValueView> Pinned);

/// <summary>What the tray shows.</summary>
/// <param name="Attention">What needs attention, or null while all is fine.</param>
/// <param name="Temperature">The CPU temperature, or the value that raised an alert.</param>
sealed record TrayView(IReadOnlyList<ValueView> Readings, StatusView? Attention, string? Temperature, bool Alert, string Tooltip);

enum StatusLevel { Waiting, Good, Close, TooHot }

/// <summary>The next step that would show more.</summary>
enum Offer { None, Driver, Admin }

sealed record StatusView(StatusLevel Level, string Headline, string Detail, Offer Offer);

sealed record PartView(string Name, string Model, MetricView Temperature, MetricView Load, MetricView Power);

sealed record MetricView(string Label, string Reading, string Unit, ChartData Chart)
{
    /// <summary>What a screen reader says for the chart.</summary>
    public string Spoken => $"{Chart.Title}: {Reading} {Unit}, {Format.Ago(Chart.CursorAge ?? TimeSpan.Zero)}";
}

/// <param name="Ticks">Values that get a grid line and a label.</param>
/// <param name="Note">Shown in place of the line when there is nothing to draw.</param>
/// <param name="CursorAge">How long ago the pointed-at moment was. The same in all charts.</param>
/// <param name="Marked">The value at the cursor, or the latest one.</param>
sealed record ChartData(
    string Title, IReadOnlyList<HistoryPoint> Points, DateTimeOffset To, TimeSpan Range,
    float Max, IReadOnlyList<float> Ticks, float? Limit, string? Note, TimeSpan? CursorAge, HistoryPoint? Marked);

sealed record MeterView(string Name, string Text, double Fraction);
sealed record DriveView(string Name, string Temperature, string Read, string Write);
sealed record ValueView(string Name, string Text);

/// <summary>What this process may read. Decides how a missing value is explained.</summary>
sealed record Access(bool Elevated, bool Driver);
