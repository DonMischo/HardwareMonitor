using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HardwareMonitor.Core;

namespace HardwareMonitor.App.Tests;

public class ChartControlTests
{
    static readonly DateTimeOffset End = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    static ChartData Data(int points, TimeSpan? cursor = null, string? note = null) => new("Test",
        [.. Enumerable.Range(0, points).Select(i => new HistoryPoint(End.AddSeconds(i - points + 1), 50))],
        End, TimeSpan.FromMinutes(10), 100, [0, 50, 100], 80, note, cursor, points > 0 ? new HistoryPoint(End, 50) : null);

    /// <summary>WPF controls only work on a thread of their own kind.</summary>
    internal static void OnWpfThread(Action test)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() => { try { test(); } catch (Exception e) { failure = ExceptionDispatchInfo.Capture(e); } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        failure?.Throw();
    }

    static Chart NewChart(ChartData? data) => new()
    {
        Data = data, ShowTimes = true, Trace = Brushes.Red, Wash = Brushes.Transparent,
        Grid = Brushes.Transparent, Ink = Brushes.Transparent, Label = Brushes.Transparent, Surface = Brushes.Transparent
    };

    [Theory]
    [InlineData(300, 120, 0, false)]
    [InlineData(300, 120, 1, true)]
    [InlineData(300, 120, 3600, true)]
    [InlineData(5, 5, 100, false)]
    public void Draws_a_line_when_there_is_one(int width, int height, int points, bool expected) => OnWpfThread(() =>
    {
        Chart chart = NewChart(Data(points, note: points == 0 ? "Loading…" : null));
        chart.Measure(new Size(width, height));
        chart.Arrange(new Rect(0, 0, width, height));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(chart);
        byte[] pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);
        Assert.Equal(expected, pixels.Chunk(4).Any(p => p[2] > 200));
    });

    [Theory]
    [InlineData(Key.Left, 0, 10.0)]
    [InlineData(Key.Left, 600, 600.0)]
    [InlineData(Key.Right, 30, 20.0)]
    [InlineData(Key.Right, 5, 0.0)]
    [InlineData(Key.Escape, 30, null)]
    public void Arrow_keys_move_the_shared_cursor(Key key, int secondsAgo, double? expected) => OnWpfThread(() =>
    {
        Chart chart = NewChart(Data(100, TimeSpan.FromSeconds(secondsAgo)));
        using var source = new HwndSource(new HwndSourceParameters("test", 300, 120)) { RootVisual = chart };
        var ages = new List<TimeSpan?>();
        chart.AddHandler(Chart.CursorChangedEvent, new EventHandler<CursorChangedEventArgs>((_, e) => ages.Add(e.Age)));
        chart.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
        Assert.Equal(expected, Assert.Single(ages)?.TotalSeconds);
    });
}
