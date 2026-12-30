using HardwareMonitor.Core;
using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.App;

/// <summary>Picks the dashboard's sensors out of a snapshot and puts them into words. No WPF in here, so it can be tested.</summary>
sealed class DashboardBuilder(SensorHistory history, Access access)
{
    /// <summary>With this little left to the limit, the status line says so before any alert.</summary>
    const float CloseToLimit = 5;

    /// <summary>A pointed-at moment further from any reading than this has no value. The slowest chart rate is 5 seconds.</summary>
    static readonly TimeSpan Nearby = TimeSpan.FromSeconds(8);

    const string SystemMemory = "System memory";
    const string NeedsBoth = "Needs admin rights and the PawnIO driver";
    const string NeedsAdmin = "Needs admin rights";
    const string NeedsDriver = "Needs the PawnIO driver";

    public DashboardView Build(Snapshot snapshot, Settings settings, TimeSpan range, TimeSpan? cursorAge)
    {
        GroupSnapshot cpu = snapshot.Groups[DeviceGroup.Cpu], gpu = snapshot.Groups[DeviceGroup.Gpu];

        MetricView Metric(string part, string label, GroupSnapshot group, SensorType type, string sensor, string unit, float max) =>
            BuildMetric(snapshot.Time, range, cursorAge, part, label, group, type, sensor, unit, max);

        IReadOnlyList<MeterView> memory = Memory(snapshot);
        IReadOnlyList<DriveView> drives = Drives(snapshot.Groups[DeviceGroup.Storage]);
        IReadOnlyList<ValueView> fans = Fans(snapshot, settings);
        IReadOnlyList<ValueView> network = Network(snapshot.Groups[DeviceGroup.Network]);
        bool boardFans = snapshot.Groups[DeviceGroup.Board].Readings.Any(r => r.Sensor.Type == SensorType.Fan);

        return new DashboardView(
            Status(snapshot, settings),
            new PartView("CPU", Model(cpu, "CPU Total"),
                Metric("CPU", "Temperature", cpu, SensorType.Temperature, "CPU Package", "°C", 110),
                Metric("CPU", "Load", cpu, SensorType.Load, "CPU Total", "%", 100),
                Metric("CPU", "Power", cpu, SensorType.Power, "CPU Package", "W", 200)),
            new PartView("GPU", Model(gpu, "GPU Core"),
                Metric("GPU", "Temperature", gpu, SensorType.Temperature, "GPU Core", "°C", 110),
                Metric("GPU", "Load", gpu, SensorType.Load, "GPU Core", "%", 100),
                Metric("GPU", "Power", gpu, SensorType.Power, "GPU Package", "W", 400)),
            memory, snapshot.Groups[DeviceGroup.Memory].State == GroupState.Opening ? "Reading the memory modules…" : null,
            drives, drives.Count > 0 ? null : Explain(snapshot.Groups[DeviceGroup.Storage], access.Elevated ? "No drives found" : NeedsAdmin),
            fans, boardFans ? null : Explain(snapshot.Groups[DeviceGroup.Board], NeedsForBoard is { } needs ? $"CPU and case fans: {char.ToLowerInvariant(needs[0])}{needs[1..]}" : "No CPU or case fans found"),
            network, network.Count > 0 ? null : Explain(snapshot.Groups[DeviceGroup.Network], "Not connected"),
            Pinned(snapshot, settings));
    }

    /// <summary>The five key readings, and what the icon says.</summary>
    public TrayView BuildTray(Snapshot snapshot, Settings settings, DateTimeOffset now)
    {
        GroupSnapshot cpu = snapshot.Groups[DeviceGroup.Cpu], gpu = snapshot.Groups[DeviceGroup.Gpu];
        MeterView? memory = Memory(snapshot).FirstOrDefault(m => m.Name == SystemMemory);
        string cpuTemperature = Format.Celsius(Find(cpu, "CPU Package", SensorType.Temperature)?.Value), gpuTemperature = Format.Celsius(Find(gpu, "GPU Core", SensorType.Temperature)?.Value);
        string cpuLoad = Format.WithUnit(Find(cpu, "CPU Total", SensorType.Load)?.Value, SensorType.Load), gpuLoad = Format.WithUnit(Find(gpu, "GPU Core", SensorType.Load)?.Value, SensorType.Load);
        ValueView[] readings =
        [
            new("CPU temperature", cpuTemperature), new("CPU load", cpuLoad),
            new("GPU temperature", gpuTemperature), new("GPU load", gpuLoad),
            new(SystemMemory, memory is null ? Format.Missing : $"{Format.Whole((float)memory.Fraction * 100)} %")
        ];

        // An old temperature in the icon would look like a current one.
        if (Stale(snapshot, now) is { } stale)
            return new TrayView([.. readings.Select(r => r with { Text = Format.Missing })], stale, null, false, stale.Headline);

        StatusView status = Status(snapshot, settings);
        Alert? alert = AlertText.Worst(snapshot.Alerts);
        float? shown = alert is null ? Find(cpu, "CPU Package", SensorType.Temperature)?.Value
            : alert.Sensor.Type == SensorType.Temperature ? alert.Value : null;
        return new TrayView(readings, status.Level == StatusLevel.Good ? null : status, shown is null ? null : Format.Whole(shown), alert is not null,
            $"{(alert is null ? "" : $"{status.Headline}\n")}CPU {cpuTemperature}, {cpuLoad}\nGPU {gpuTemperature}, {gpuLoad}");
    }

    /// <summary>Several times the rate of the fastest group in the tray. After this the values can no longer be trusted.</summary>
    static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(20);

    public static bool IsStale(Snapshot snapshot, DateTimeOffset now) => now - snapshot.Time > StaleAfter;

    public static StatusView? Stale(Snapshot snapshot, DateTimeOffset now) => !IsStale(snapshot, now) ? null
        : new StatusView(StatusLevel.Close, "The sensors have stopped answering", $"The last values are from {snapshot.Time.ToLocalTime():HH:mm:ss}.", Offer.None);

    /// <summary>In the order they were pinned. A sensor that is missing at the moment is left out.</summary>
    static IReadOnlyList<ValueView> Pinned(Snapshot snapshot, Settings settings)
    {
        if (settings.Pinned.IsEmpty) return [];
        var readings = snapshot.Groups.Values.SelectMany(g => g.Readings).Where(r => settings.Pinned.Contains(r.Sensor.Id)).DistinctBy(r => r.Sensor.Id).ToDictionary(r => r.Sensor.Id);
        return [.. settings.Pinned.Where(readings.ContainsKey).Select(id => readings[id])
            .Select(r => new ValueView(settings.NameOf(r.Sensor), Format.WithUnit(r.Value, r.Sensor.Type)))];
    }

    string? NeedsForBoard => (access.Elevated, access.Driver) switch
    {
        (true, true) => null,
        (true, false) => NeedsDriver,
        (false, true) => NeedsAdmin,
        _ => NeedsBoth
    };

    static string Explain(GroupSnapshot group, string otherwise) => group.State switch
    {
        GroupState.Opening => "Loading…",
        GroupState.Failed => "Could not be read",
        _ => otherwise
    };

    StatusView Status(Snapshot snapshot, Settings settings)
    {
        Offer offer = !access.Driver ? Offer.Driver : !access.Elevated ? Offer.Admin : Offer.None;
        LimitCheck[] checks = [.. snapshot.Groups.Values.SelectMany(g => g.Limits).Where(c => c.Value is not null)];

        if (AlertText.Worst(snapshot.Alerts) is { } worst)
        {
            string others = snapshot.Alerts.Count == 1 ? "" : $" {snapshot.Alerts.Count - 1} more over the limit.";
            return new StatusView(StatusLevel.TooHot, AlertText.Headline(worst, settings), AlertText.Detail(worst, settings) + others, offer);
        }

        // Only temperatures share a unit, so only they can be ranked against each other.
        LimitCheck? closest = checks.Where(c => c.Sensor.Type == SensorType.Temperature).MinBy(c => c.Headroom);
        bool opening = snapshot.Groups.Values.Any(g => g.State == GroupState.Opening);
        if (closest is null)
            return opening
                ? new StatusView(StatusLevel.Waiting, "Reading the sensors", "The first values are on their way.", Offer.None)
                : new StatusView(StatusLevel.Waiting, "No temperatures available", $"{NeedsForBoard ?? "No sensor reported one"}.", offer);

        string name = AlertText.Part(closest.Sensor, settings);
        string room = $"{Format.Whole(MathF.Max(0, closest.Headroom!.Value))} °C to spare";
        if (closest.Headroom <= CloseToLimit)
            return new StatusView(StatusLevel.Close, closest.Headroom > 0 ? $"{name} is close to its limit" : $"{name} has reached its limit",
                $"{Format.Celsius(closest.Value)}, with the limit set to {Format.Celsius(closest.Limit)}.", offer);

        // Do not claim that everything is fine while the CPU temperature is unknown.
        bool cpuKnown = checks.Any(c => c.Sensor is { Group: DeviceGroup.Cpu, Type: SensorType.Temperature });
        if (cpuKnown)
            return new StatusView(StatusLevel.Good, "Everything is running within limits", $"{name} is closest, with {room}.", offer);
        string why = snapshot.Groups[DeviceGroup.Cpu].State == GroupState.Opening ? "is still loading" : NeedsForBoard switch
        {
            NeedsAdmin => "needs admin rights",
            NeedsDriver => "needs the PawnIO driver",
            NeedsBoth => "needs admin rights and the PawnIO driver",
            _ => "could not be read"
        };
        return new StatusView(StatusLevel.Waiting, "CPU temperature is unknown", $"It {why}. Of the rest, {name} is closest to its limit, with {room}.", offer);
    }

    MetricView BuildMetric(DateTimeOffset now, TimeSpan range, TimeSpan? cursorAge, string part, string label,
        GroupSnapshot group, SensorType type, string sensor, string unit, float usualMax)
    {
        SensorReading? reading = Find(group, sensor, type);
        IReadOnlyList<HistoryPoint> points = reading is { } r ? history.Recent(r.Sensor, now - range) : [];
        float? limit = reading is null ? null : group.Limits.FirstOrDefault(c => c.Sensor == reading.Value.Sensor)?.Limit;

        HistoryPoint? marked = cursorAge is { } age ? TimeSeries.Nearest(points, now - age, Nearby)
            : reading?.Value is { } v ? new HistoryPoint(group.Time ?? now, v) : null;

        float max = usualMax;
        if (type == SensorType.Power && points.Count > 0) max = TimeSeries.NiceMax(points.Max(p => p.Value), usualMax);
        float[] ticks = type == SensorType.Temperature ? [0, 50, 100] : [0, max / 2, max];

        string? note = points.Count > 0 ? null : Explain(group, group.Readings.Count == 0 ? $"No {part} found"
            : part == "CPU" && NeedsForBoard is { } needs ? needs : "No reading");
        string title = limit is { } l ? $"{label}, limit {Format.WithUnit(l, type)}" : label;
        return new MetricView(title, Format.Whole(marked?.Value), unit,
            new ChartData($"{part} {label.ToLowerInvariant()}", points, now, range, max, ticks, limit, note, cursorAge, marked));
    }

    /// <summary>The device without its maker, which the row has no room for.</summary>
    static string Model(GroupSnapshot group, string sensor)
    {
        string device = Find(group, sensor, SensorType.Load)?.Sensor.Device ?? "";
        foreach (string maker in (string[])["Intel ", "NVIDIA ", "AMD "])
            if (device.StartsWith(maker)) return device[maker.Length..];
        return device;
    }

    static SensorReading? Find(GroupSnapshot group, string name, SensorType type)
    {
        foreach (SensorReading r in group.Readings)
            if (r.Sensor.Type == type && r.Sensor.Name == name) return r;
        return null;
    }

    static IReadOnlyList<MeterView> Memory(Snapshot snapshot)
    {
        var meters = new List<MeterView>();
        // "Virtual Memory" has sensors with the same names but includes the page file.
        var system = snapshot.Groups[DeviceGroup.Memory].Readings.Where(r => r.Sensor.Device == "Total Memory").ToList();
        float? used = system.FirstOrDefault(r => r.Sensor.Name == "Memory Used").Value;
        float? free = system.FirstOrDefault(r => r.Sensor.Name == "Memory Available").Value;
        if (used is { } u && free is { } f) meters.Add(new MeterView(SystemMemory, Format.UsedOf(u, u + f), u / (u + f)));

        GroupSnapshot gpu = snapshot.Groups[DeviceGroup.Gpu];
        if (Find(gpu, "GPU Memory Used", SensorType.SmallData)?.Value is { } gu && Find(gpu, "GPU Memory Total", SensorType.SmallData)?.Value is { } gt and > 0)
            meters.Add(new MeterView("Graphics memory", Format.UsedOf(gu / 1024, gt / 1024), gu / gt));
        return meters;
    }

    static IReadOnlyList<DriveView> Drives(GroupSnapshot storage) =>
        [.. storage.Readings.GroupBy(r => r.Sensor.Device).Select(d => new DriveView(
            d.Key,
            Format.Celsius(d.FirstOrDefault(r => r.Sensor is { Type: SensorType.Temperature, Name: "Composite Temperature" or "Temperature" }).Value),
            Format.BytesPerSecond(d.FirstOrDefault(r => r.Sensor is { Type: SensorType.Throughput, Name: "Read Rate" }).Value),
            Format.BytesPerSecond(d.FirstOrDefault(r => r.Sensor is { Type: SensorType.Throughput, Name: "Write Rate" }).Value)))];

    IReadOnlyList<ValueView> Fans(Snapshot snapshot, Settings settings)
    {
        var fans = new List<ValueView>();
        foreach ((SensorInfo sensor, float? value) in snapshot.Groups[DeviceGroup.Board].Readings)
        {
            if (sensor.Type != SensorType.Fan) continue;
            if (!settings.IsHidden(sensor, history.Extremes(sensor)?.High)) fans.Add(new ValueView(settings.NameOf(sensor), Format.Rpm(value)));
        }
        float?[] gpu = [.. snapshot.Groups[DeviceGroup.Gpu].Readings.Where(r => r.Sensor.Type == SensorType.Fan).Select(r => r.Value)];
        if (gpu.Length > 0) fans.Add(new ValueView(gpu.Length == 1 ? "GPU fan" : "GPU fans", Format.Rpm(gpu.Max())));
        return fans;
    }

    static IReadOnlyList<ValueView> Network(GroupSnapshot network)
    {
        float? Sum(string name)
        {
            float[] values = [.. network.Readings.Where(r => r.Sensor.Type == SensorType.Throughput && r.Sensor.Name == name && r.Value is not null).Select(r => r.Value!.Value)];
            return values.Length == 0 ? null : values.Sum();
        }
        if (network.Readings.Count == 0) return [];
        return [new ValueView("Download", Format.BytesPerSecond(Sum("Download Speed"))), new ValueView("Upload", Format.BytesPerSecond(Sum("Upload Speed")))];
    }
}
