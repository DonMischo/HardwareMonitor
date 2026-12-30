using HardwareMonitor.Core;

namespace HardwareMonitor.App.Tests;

public class ChartTests
{
    static readonly DateTimeOffset End = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
    static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    static HistoryPoint At(double secondsAgo, float value) => new(End.AddSeconds(-secondsAgo), value);

    [Fact]
    public void A_one_second_spike_survives_the_reduction_to_pixels()
    {
        HistoryPoint[] points = [.. Enumerable.Range(0, 3600).Select(i => At(3599 - i, i == 1234 ? 99 : i == 2345 ? 1 : 40))];
        var run = Assert.Single(TimeSeries.Runs(points, End, Hour, 280));
        Assert.InRange(run.Count, 280, 562);
        Assert.Contains(run, p => p.Value == 99);
        Assert.Contains(run, p => p.Value == 1);
        Assert.Equal(run.Select(p => p.X).Order(), run.Select(p => p.X));
    }

    [Fact]
    public void Few_points_are_kept_as_they_are() =>
        Assert.Equal([(0, 1f), (50, 2f), (100, 3f)], Assert.Single(TimeSeries.Runs([At(10, 1), At(5, 2), At(0, 3)], End, TimeSpan.FromSeconds(10), 100)));

    [Fact]
    public void Sleep_breaks_the_line_but_the_tray_rate_does_not()
    {
        HistoryPoint[] points = [At(500, 1), At(495, 1), At(490, 1), At(60, 2), At(59, 2)];
        Assert.Equal([3, 2], TimeSeries.Runs(points, End, Hour, 300).Select(r => r.Count));
        Assert.Empty(TimeSeries.Runs([], End, Hour, 300));
    }

    [Theory]
    [InlineData(9.0, 1f)]
    [InlineData(4.0, 2f)]
    [InlineData(-3.0, 3f)]
    public void Finds_the_nearest_reading(double secondsAgo, float expected) =>
        Assert.Equal(expected, TimeSeries.Nearest([At(10, 1), At(5, 2), At(0, 3)], End.AddSeconds(-secondsAgo), TimeSpan.FromSeconds(8))!.Value.Value);

    [Fact]
    public void Finds_nothing_far_away()
    {
        Assert.Null(TimeSeries.Nearest([At(100, 1), At(0, 3)], End.AddSeconds(-50), TimeSpan.FromSeconds(8)));
        Assert.Null(TimeSeries.Nearest([], End, TimeSpan.FromSeconds(8)));
    }

    [Theory]
    [InlineData(135, 200, 200)]
    [InlineData(201, 200, 300)]
    [InlineData(451, 400, 500)]
    public void The_power_axis_grows_when_needed(float highest, float usual, float expected) => Assert.Equal(expected, TimeSeries.NiceMax(highest, usual));

    [Theory]
    [InlineData(null, "–")]
    [InlineData(0f, "0 KB/s")]
    [InlineData(38_400f, "38 KB/s")]
    [InlineData(1_260_140f, "1.3 MB/s")]
    [InlineData(212_000_000f, "212 MB/s")]
    public void Formats_speeds(float? value, string expected) => Assert.Equal(expected, Format.BytesPerSecond(value));

    [Theory]
    [InlineData(0, "Now")]
    [InlineData(1, "1 second ago")]
    [InlineData(60, "60 seconds ago")]
    [InlineData(600, "10 minutes ago")]
    [InlineData(3600, "1 hour ago")]
    public void Formats_ages(int seconds, string expected) => Assert.Equal(expected, Format.Ago(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Both_themes_define_the_same_colours()
    {
        string[] Keys(string theme) => [.. System.Xml.Linq.XDocument.Load(Path.Combine(AppContext.BaseDirectory, "../../../../../src/App/Themes", $"{theme}.xaml"))
            .Root!.Elements().Select(e => e.Attributes().First(a => a.Name.LocalName == "Key").Value)];
        Assert.Equal(Keys("Light"), Keys("Dark"));
    }
}
