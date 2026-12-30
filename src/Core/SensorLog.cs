using System.Globalization;
using System.Text;
using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.Core;

/// <summary>
/// Writes every new reading of the shown sensors to a table, from the moment the user starts it until it is stopped.
/// Uses the separators of this PC's region, so that the spreadsheet program opens the file correctly.
/// </summary>
public sealed class SensorLog(string folder, CultureInfo? culture = null) : IDisposable
{
    readonly CultureInfo _culture = culture ?? CultureInfo.CurrentCulture;
    readonly Lock _lock = new();
    Func<SensorReading, bool>? _include;
    StreamWriter? _file;
    string[] _columns = [];
    bool _running;

    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Hardware monitor");

    public bool IsRunning { get { lock (_lock) return _running; } }

    /// <summary>The disk is full, for example. The log has ended. Raised on the thread that writes.</summary>
    public event Action<string>? Failed;

    /// <param name="include">Decides once, for the whole file, which sensors get a column.</param>
    public void Start(Func<SensorReading, bool> include)
    {
        lock (_lock)
        {
            if (_running) return;
            (_running, _include) = (true, include);
        }
    }

    /// <returns>The finished file, or null when nothing was written.</returns>
    public string? Stop()
    {
        lock (_lock)
        {
            string? path = (_file?.BaseStream as FileStream)?.Name;
            _running = false;
            StreamWriter? file = _file;
            _file = null;
            try { file?.Dispose(); }
            catch (IOException) { } // Every line was already written on its own.
            return path;
        }
    }

    public void Write(Snapshot snapshot)
    {
        string problem;
        lock (_lock)
        {
            if (!_running) return;
            try
            {
                // The columns stay the same for the whole file, so wait until every group is there.
                if (_file is null)
                {
                    if (snapshot.Groups.Values.Any(g => g.State == GroupState.Opening)) return;
                    Begin(snapshot);
                }
                var values = new Dictionary<string, float?>();
                foreach (SensorReading r in snapshot.Groups.Values.SelectMany(g => g.Readings)) values.TryAdd(r.Sensor.Id, r.Value);
                Line([snapshot.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    .. _columns.Select(id => values.GetValueOrDefault(id)?.ToString("0.###", _culture) ?? "")]);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { problem = e.Message; }
        }
        Stop();
        Failed?.Invoke(problem);
    }

    void Begin(Snapshot snapshot)
    {
        SensorInfo[] sensors = [.. snapshot.Groups.OrderBy(g => g.Key).SelectMany(g => g.Value.Readings).Where(_include!).Select(r => r.Sensor).DistinctBy(s => s.Id)];
        _columns = [.. sensors.Select(s => s.Id)];
        Directory.CreateDirectory(folder);
        string name = snapshot.Time.ToLocalTime().ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
        // Never writes into an older file. Others may read it while it grows.
        var stream = new FileStream(Path.Combine(folder, $"{name}.csv"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        _file = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)) { AutoFlush = true };
        Line(["Time", .. sensors.Select(s => $"{s.Device}: {s.Name} {s.Type}{Unit(s.Type)}")]);
    }

    void Line(IEnumerable<string> fields)
    {
        string separator = _culture.TextInfo.ListSeparator;
        _file!.WriteLine(string.Join(separator, fields.Select(f => f.Contains(separator) || f.Contains('"') ? $"\"{f.Replace("\"", "\"\"")}\"" : f)));
    }

    static string Unit(SensorType type) => type switch
    {
        SensorType.Temperature => " (°C)",
        SensorType.Load or SensorType.Control or SensorType.Level => " (%)",
        SensorType.Power => " (W)",
        SensorType.Fan => " (rpm)",
        SensorType.Throughput => " (B/s)",
        SensorType.Voltage => " (V)",
        SensorType.Current => " (A)",
        SensorType.Clock => " (MHz)",
        SensorType.Data => " (GB)",
        SensorType.SmallData => " (MB)",
        SensorType.Timing => " (ns)",
        SensorType.TimeSpan => " (s)",
        _ => ""
    };

    public void Dispose() => Stop();
}
