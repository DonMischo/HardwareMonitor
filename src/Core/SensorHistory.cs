using System.Runtime.InteropServices;

namespace HardwareMonitor.Core;

public readonly record struct HistoryPoint(DateTimeOffset Time, float Value);
public readonly record struct MinuteStat(DateTimeOffset Time, float Low, float Average, float High);

/// <summary>One hour in full detail and 24 hours as one-minute lowest, average and highest. In memory only.</summary>
public sealed class SensorHistory
{
    static readonly TimeSpan Detail = TimeSpan.FromHours(1);
    const int Minutes = 24 * 60;
    /// <summary>Longer than the slowest polling rate, so a longer gap means that nothing was read, for example during sleep.</summary>
    static readonly TimeSpan LongestGap = TimeSpan.FromSeconds(90);

    readonly Lock _lock = new();
    readonly Dictionary<DeviceGroup, GroupHistory> _groups = [];

    public void Add(DeviceGroup group, DateTimeOffset time, IReadOnlyList<SensorReading> readings)
    {
        lock (_lock)
        {
            if (!_groups.TryGetValue(group, out GroupHistory? history))
                _groups[group] = history = new GroupHistory((int)(Detail / PollRates.Interval(group, PollMode.Window)));
            history.Add(time, readings);
        }
    }

    /// <summary>Every value since <paramref name="since"/>, oldest first. Reaches back one hour at the fastest rate.</summary>
    public IReadOnlyList<HistoryPoint> Recent(SensorInfo sensor, DateTimeOffset since)
    {
        lock (_lock) return _groups.TryGetValue(sensor.Group, out GroupHistory? g) ? g.Recent(sensor.Id, since) : [];
    }

    /// <summary>Completed minutes since <paramref name="since"/>, oldest first. Reaches back 24 hours.</summary>
    public IReadOnlyList<MinuteStat> PerMinute(SensorInfo sensor, DateTimeOffset since)
    {
        lock (_lock) return _groups.TryGetValue(sensor.Group, out GroupHistory? g) ? g.PerMinute(sensor.Id, since) : [];
    }

    /// <summary>Lowest and highest value since the app started, or null if there was none.</summary>
    public (float Low, float High)? Extremes(SensorInfo sensor)
    {
        lock (_lock) return _groups.TryGetValue(sensor.Group, out GroupHistory? g) ? g.Extremes(sensor.Id) : null;
    }

    /// <summary>
    /// The average since <paramref name="since"/>, or null without a value. Reaches back like <see cref="Recent"/>.
    /// Each value counts for as long as it was the current one, because readings are closer together while the window is open.
    /// </summary>
    public float? Average(SensorInfo sensor, DateTimeOffset since)
    {
        lock (_lock) return _groups.TryGetValue(sensor.Group, out GroupHistory? g) ? g.Average(sensor.Id, since) : null;
    }

    sealed class GroupHistory(int capacity)
    {
        readonly Table _detail = new(capacity, 1);
        readonly Table _minutes = new(Minutes, 3);
        readonly Dictionary<string, Totals> _current = [];
        readonly Dictionary<string, (float Low, float High)> _extremes = [];
        long _minute = -1;

        public void Add(DateTimeOffset time, IReadOnlyList<SensorReading> readings)
        {
            long minute = time.UtcTicks / TimeSpan.TicksPerMinute;
            if (minute != _minute)
            {
                if (_current.Count > 0) FinishMinute();
                _minute = minute;
            }

            _detail.AddRow(time);
            foreach ((SensorInfo sensor, float? value) in readings)
            {
                if (sensor.Role != SensorRole.Live || value is not { } v) continue;
                _detail.Set(sensor.Id, 0, v);

                ref Totals t = ref CollectionsMarshal.GetValueRefOrAddDefault(_current, sensor.Id, out bool exists);
                t = exists
                    ? new Totals(Math.Min(t.Low, v), Math.Max(t.High, v), t.Sum + v, t.Count + 1)
                    : new Totals(v, v, v, 1);

                ref (float Low, float High) e = ref CollectionsMarshal.GetValueRefOrAddDefault(_extremes, sensor.Id, out exists);
                e = exists ? (Math.Min(e.Low, v), Math.Max(e.High, v)) : (v, v);
            }
        }

        void FinishMinute()
        {
            _minutes.AddRow(new DateTimeOffset(_minute * TimeSpan.TicksPerMinute, TimeSpan.Zero));
            foreach ((string id, Totals t) in _current)
            {
                _minutes.Set(id, 0, t.Low);
                _minutes.Set(id, 1, (float)(t.Sum / t.Count));
                _minutes.Set(id, 2, t.High);
            }
            _current.Clear();
        }

        public List<HistoryPoint> Recent(string id, DateTimeOffset since)
        {
            var points = new List<HistoryPoint>();
            if (_detail.Column(id) is not { } column) return points;
            foreach (int row in _detail.Rows(since))
                if (!float.IsNaN(column[row])) points.Add(new HistoryPoint(_detail.Time(row), column[row]));
            return points;
        }

        public float? Average(string id, DateTimeOffset since)
        {
            if (_detail.Column(id) is not { } column) return null;
            double area = 0, duration = 0;
            (long Time, float Value)? newer = null;
            foreach ((long time, int row) in _detail.Back(since))
            {
                float value = column[row];
                if (float.IsNaN(value)) continue;
                if (newer is { } n && n.Time - time is > 0 and var gap && gap <= LongestGap.Ticks)
                {
                    area += (value + (double)n.Value) / 2 * gap;
                    duration += gap;
                }
                newer = (time, value);
            }
            return duration > 0 ? (float)(area / duration) : newer?.Value;
        }

        public List<MinuteStat> PerMinute(string id, DateTimeOffset since)
        {
            var stats = new List<MinuteStat>();
            if (_minutes.Column(id) is not { } column) return stats;
            foreach (int row in _minutes.Rows(since))
                if (!float.IsNaN(column[row * 3]))
                    stats.Add(new MinuteStat(_minutes.Time(row), column[row * 3], column[row * 3 + 1], column[row * 3 + 2]));
            return stats;
        }

        public (float Low, float High)? Extremes(string id) => _extremes.TryGetValue(id, out var e) ? e : null;

        readonly record struct Totals(float Low, float High, double Sum, int Count);
    }

    /// <summary>A ring of rows. Sensors that are read together share the time column, which keeps it small.</summary>
    sealed class Table(int capacity, int lanes)
    {
        readonly long[] _times = new long[capacity];
        readonly Dictionary<string, float[]> _columns = [];
        int _last = -1;
        int _count;

        public void AddRow(DateTimeOffset time)
        {
            _last = (_last + 1) % capacity;
            _count = Math.Min(_count + 1, capacity);
            _times[_last] = time.UtcTicks;
            foreach (float[] column in _columns.Values) column.AsSpan(_last * lanes, lanes).Fill(float.NaN);
        }

        public void Set(string id, int lane, float value)
        {
            if (!_columns.TryGetValue(id, out float[]? column))
            {
                _columns[id] = column = new float[capacity * lanes];
                column.AsSpan().Fill(float.NaN);
            }
            column[_last * lanes + lane] = value;
        }

        public float[]? Column(string id) => _columns.GetValueOrDefault(id);
        public DateTimeOffset Time(int row) => new(_times[row], TimeSpan.Zero);

        /// <summary>The rows since then, newest first.</summary>
        public IEnumerable<(long Time, int Row)> Back(DateTimeOffset since)
        {
            for (int i = 0; i < _count; i++)
            {
                int row = (_last - i + capacity) % capacity;
                if (_times[row] < since.UtcTicks) yield break;
                yield return (_times[row], row);
            }
        }

        public IEnumerable<int> Rows(DateTimeOffset since)
        {
            for (int i = _count - 1; i >= 0; i--)
            {
                int row = (_last - i + capacity) % capacity;
                if (_times[row] >= since.UtcTicks) yield return row;
            }
        }
    }
}
