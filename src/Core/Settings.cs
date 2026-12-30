using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HardwareMonitor.Core;

public enum Theme { System, Light, Dark }

/// <summary>Everything the user has decided, keyed by sensor id. Immutable, so any thread can read it.</summary>
public sealed record Settings
{
    public Theme Theme { get; init; }
    public ImmutableDictionary<string, string> Names { get; init; } = ImmutableDictionary<string, string>.Empty;
    /// <summary>True to hide, false to show a sensor that is hidden by default.</summary>
    public ImmutableDictionary<string, bool> Hidden { get; init; } = ImmutableDictionary<string, bool>.Empty;
    public ImmutableArray<string> Pinned { get; init; } = [];
    public ImmutableDictionary<string, float> Limits { get; init; } = ImmutableDictionary<string, float>.Empty;
    /// <summary>Fans that run at a fixed speed, in percent. All others are left to the board.</summary>
    public ImmutableDictionary<string, int> Fans { get; init; } = ImmutableDictionary<string, int>.Empty;
    /// <summary>The groups that are closed in the list of all sensors.</summary>
    public ImmutableHashSet<string> Collapsed { get; init; } = [];
    public bool Notifications { get; init; } = true;
    public bool TemperatureInTray { get; init; } = true;
    /// <summary>Whether the user has been told that closing the window leaves the app in the tray.</summary>
    public bool TrayExplained { get; init; }

    /// <summary>Whether the user chose to go on without the PawnIO driver.</summary>
    public bool DriverDeclined { get; init; }

    public string NameOf(SensorInfo sensor) => Names.GetValueOrDefault(sensor.Id, sensor.Name);

    /// <summary>An empty name, or the sensor's own, takes the user's name away again.</summary>
    public Settings Rename(SensorInfo sensor, string name)
    {
        name = name.Trim();
        return this with { Names = name == "" || name == sensor.Name ? Names.Remove(sensor.Id) : Names.SetItem(sensor.Id, name) };
    }

    /// <summary>Hiding also unpins, because a pinned sensor is always shown.</summary>
    public Settings Hide(string id, bool hide) => this with { Hidden = Hidden.SetItem(id, hide), Pinned = hide ? Pinned.Remove(id) : Pinned };

    /// <summary>Pinning also shows a hidden sensor, so that it can be found again after it is unpinned.</summary>
    public Settings Pin(string id, bool pin) => !pin ? this with { Pinned = Pinned.Remove(id) }
        : Pinned.Contains(id) ? this
        : this with { Pinned = Pinned.Add(id), Hidden = Hidden.GetValueOrDefault(id, true) ? Hidden.SetItem(id, false) : Hidden };

    public Settings Collapse(string group, bool collapse) => this with { Collapsed = collapse ? Collapsed.Add(group) : Collapsed.Remove(group) };

    /// <param name="percent">Null leaves the fan to the board.</param>
    public Settings SetFan(string id, int? percent) => this with { Fans = percent is { } p ? Fans.SetItem(id, p) : Fans.Remove(id) };

    /// <param name="highest">The highest value seen, which decides for sensors the user has not touched.</param>
    public bool IsHidden(SensorInfo sensor, float? highest) =>
        !Pinned.Contains(sensor.Id)
        && (Hidden.TryGetValue(sensor.Id, out bool own) ? own : !Names.ContainsKey(sensor.Id) && SensorRules.HiddenByDefault(sensor, highest));
}

public sealed class SettingsStore(string path)
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HardwareMonitor", "settings.json");

    /// <summary>Where the last unreadable file was moved to, or null.</summary>
    public string? BrokenFile { get; private set; }

    public Settings Load()
    {
        if (!File.Exists(path)) return new Settings();
        try
        {
            Settings s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Options) ?? throw new JsonException("The file is empty.");
            // A key set to null by hand would otherwise fail much later.
            return s with
            {
                Names = s.Names ?? ImmutableDictionary<string, string>.Empty,
                Hidden = s.Hidden ?? ImmutableDictionary<string, bool>.Empty,
                Pinned = s.Pinned.IsDefault ? [] : s.Pinned,
                Collapsed = s.Collapsed ?? [],
                Fans = s.Fans ?? ImmutableDictionary<string, int>.Empty,
                Limits = s.Limits ?? ImmutableDictionary<string, float>.Empty
            };
        }
        catch (JsonException)
        {
            // Keep the file, so that names typed by the user can be rescued.
            BrokenFile = $"{path}.broken";
            File.Move(path, BrokenFile, overwrite: true);
            return new Settings();
        }
    }

    /// <summary>Writes a new file and swaps it in, so a crash cannot leave half a file behind.</summary>
    public void Save(Settings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temporary = $"{path}.new";
        File.WriteAllText(temporary, JsonSerializer.Serialize(settings, Options));
        File.Move(temporary, path, overwrite: true);
    }
}
