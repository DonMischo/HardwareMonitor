using HardwareMonitor.Core;

namespace HardwareMonitor.App;

/// <summary>The arithmetic behind the charts.</summary>
static class TimeSeries
{
    /// <summary>The slowest chart rate is 5 seconds, so a longer pause means the PC slept or the value was missing.</summary>
    static readonly TimeSpan Gap = TimeSpan.FromSeconds(16);

    /// <summary>
    /// Turns points into connected runs of positions, with x from 0 to <paramref name="width"/>.
    /// With more points than pixels it keeps the lowest and highest per pixel, so short spikes stay visible.
    /// </summary>
    public static List<List<(double X, float Value)>> Runs(IReadOnlyList<HistoryPoint> points, DateTimeOffset to, TimeSpan range, double width)
    {
        var runs = new List<List<(double, float)>>();
        List<(double, float)>? run = null;
        DateTimeOffset from = to - range;
        bool reduce = points.Count > width;

        int i = 0;
        while (i < points.Count)
        {
            HistoryPoint low = points[i], high = points[i];
            if (run is null || points[i].Time - points[i - 1].Time > Gap) runs.Add(run = []);
            double column = Math.Floor(Position(points[i]));
            int next = i + 1;
            while (reduce && next < points.Count && points[next].Time - points[next - 1].Time <= Gap && Math.Floor(Position(points[next])) == column)
            {
                if (points[next].Value < low.Value) low = points[next];
                if (points[next].Value > high.Value) high = points[next];
                next++;
            }
            (HistoryPoint first, HistoryPoint second) = low.Time <= high.Time ? (low, high) : (high, low);
            run.Add((Position(first), first.Value));
            if (second != first) run.Add((Position(second), second.Value));
            i = next;
        }
        return runs;

        double Position(HistoryPoint p) => Math.Clamp((p.Time - from) / range, 0, 1) * width;
    }

    /// <summary>The point closest to a moment, or null if none is within <paramref name="tolerance"/>. Points are in time order.</summary>
    public static HistoryPoint? Nearest(IReadOnlyList<HistoryPoint> points, DateTimeOffset time, TimeSpan tolerance)
    {
        int low = 0, high = points.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (points[middle].Time < time) low = middle + 1; else high = middle;
        }
        HistoryPoint? best = null;
        for (int i = Math.Max(0, low - 1); i <= Math.Min(points.Count - 1, low); i++)
            if ((points[i].Time - time).Duration() <= tolerance && (best is null || (points[i].Time - time).Duration() < (best.Value.Time - time).Duration()))
                best = points[i];
        return best;
    }

    /// <summary>The usual top of the axis, or the next multiple of 100 if a value goes beyond it.</summary>
    public static float NiceMax(float highest, float usual) => highest <= usual ? usual : MathF.Ceiling(highest / 100) * 100;
}
