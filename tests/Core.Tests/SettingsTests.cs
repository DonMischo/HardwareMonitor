namespace HardwareMonitor.Core.Tests;

public sealed class SettingsTests : IDisposable
{
    readonly string _folder = Directory.CreateTempSubdirectory("hwmon-test").FullName;
    string File_ => Path.Combine(_folder, "sub", "settings.json");
    SettingsStore Store => new(File_);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    void Write(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
        File.WriteAllText(File_, json);
    }

    [Fact]
    public void Starts_with_defaults() => Assert.Empty(Store.Load().Names);

    [Fact]
    public void Saves_and_loads_everything()
    {
        Settings s = new();
        s = s with
        {
            Theme = Theme.Dark,
            Names = s.Names.Add("/fan/1", "Lüfter vorne"),
            Hidden = s.Hidden.Add("/fan/3", true),
            Pinned = ["/b", "/a"],
            Limits = s.Limits.Add("/cpu", 90.5f),
            Fans = s.Fans.Add("/control/4", 60)
        };
        Store.Save(s);
        Store.Save(s); // Replacing an existing file takes another path.
        Settings loaded = Store.Load();
        Assert.Equal(Theme.Dark, loaded.Theme);
        Assert.Equal("Lüfter vorne", loaded.Names["/fan/1"]);
        Assert.True(loaded.Hidden["/fan/3"]);
        Assert.Equal<string>(["/b", "/a"], loaded.Pinned.ToArray());
        Assert.Equal(90.5f, loaded.Limits["/cpu"]);
        Assert.Equal(60, loaded.Fans["/control/4"]);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(File_)!));
    }

    [Theory]
    [InlineData("{ \"Names\": { \"/fan")]
    [InlineData("")]
    [InlineData("null")]
    public void A_broken_file_is_kept_and_defaults_are_used(string content)
    {
        Write(content);
        SettingsStore store = Store;
        Assert.Empty(store.Load().Names);
        Assert.Equal(content, File.ReadAllText(store.BrokenFile!));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{ \"Names\": null, \"Hidden\": null, \"Limits\": null }")]
    public void Missing_parts_become_defaults(string json)
    {
        Write(json);
        Settings s = Store.Load();
        Assert.Empty(s.Names);
        Assert.Empty(s.Hidden);
        Assert.Empty(s.Pinned);
        Assert.Empty(s.Limits);
    }
}
