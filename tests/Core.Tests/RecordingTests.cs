using LibreHardwareMonitor.Hardware;
using static HardwareMonitor.Core.Tests.TestData;

namespace HardwareMonitor.Core.Tests;

public class RecordingTests
{
    static readonly DeviceGroup[] Groups = Enum.GetValues<DeviceGroup>();

    [Theory]
    [InlineData(NoAdmin)]
    [InlineData(NoDriver)]
    [InlineData(Full)]
    public void Every_sensor_has_its_own_id(string recording)
    {
        ReplaySensorSource source = Replay(recording);
        string[] ids = [.. Groups.SelectMany(source.Read).Select(r => r.Sensor.Id)];
        Assert.NotEmpty(ids);
        Assert.Equal(ids.Length, ids.Distinct().Count());
    }

    [Fact]
    public void Gpu_bus_and_memory_load_keep_their_own_values()
    {
        var gpu = Read(Full, DeviceGroup.Gpu);
        Assert.Equal(3, gpu.Named("GPU Bus", SensorType.Load).Value!.Value, 0.5);
        Assert.Equal(11.67, gpu.Named("GPU Memory", SensorType.Load).Value!.Value, 0.5);
    }

    [Theory]
    [InlineData(NoAdmin)]
    [InlineData(NoDriver)]
    public void Cpu_power_and_temperature_have_no_value_without_the_driver(string recording)
    {
        var cpu = Read(recording, DeviceGroup.Cpu);
        Assert.Null(cpu.Named("CPU Package", SensorType.Power).Value);
        Assert.Null(cpu.Named("CPU Package", SensorType.Temperature).Value);
        Assert.NotNull(cpu.Named("CPU Total", SensorType.Load).Value);
    }

    [Fact]
    public void Cpu_power_and_temperature_have_values_with_the_driver()
    {
        var cpu = Read(Full, DeviceGroup.Cpu);
        Assert.InRange(cpu.Named("CPU Package", SensorType.Power).Value!.Value, 130, 140);
        Assert.InRange(cpu.Named("CPU Package", SensorType.Temperature).Value!.Value, 99, 100);
    }

    [Theory]
    [InlineData(NoAdmin)]
    [InlineData(Full)]
    public void Only_the_connected_network_adapter_is_listed(string recording) =>
        Assert.Equal(["Ethernet"], Read(recording, DeviceGroup.Network).Select(r => r.Sensor.Device).Distinct());

    [Fact]
    public void Drives_need_admin_rights()
    {
        Assert.Empty(Read(NoAdmin, DeviceGroup.Storage));
        Assert.Equal(["Samsung SSD 980 PRO 1TB", "Samsung SSD 870 EVO 4TB"],
            Read(NoDriver, DeviceGroup.Storage).Select(r => r.Sensor.Device).Distinct());
    }

    [Fact]
    public void Fixed_values_are_not_live_measurements()
    {
        var drives = Read(Full, DeviceGroup.Storage);
        Assert.Equal(SensorRole.Limit, drives.Named("Warning Temperature", SensorType.Temperature).Sensor.Role);
        Assert.Equal(SensorRole.Live, drives.Named("Composite Temperature", SensorType.Temperature).Sensor.Role);

        var liveMemory = Read(Full, DeviceGroup.Memory).Where(r => r.Sensor.Role == SensorRole.Live && r.Sensor.Type is SensorType.Temperature or SensorType.Timing);
        Assert.Equal(["DIMM #0", "DIMM #2"], liveMemory.Where(r => r.Sensor.Role == SensorRole.Live).Select(r => r.Sensor.Name));
    }

    [Fact]
    public void Default_limits_cover_the_main_temperature_of_each_device()
    {
        ReplaySensorSource source = Replay(Full);
        var checks = Groups.SelectMany(g => Limits.Check(source.Read(g), new Dictionary<string, float>()))
            .Select(c => (c.Sensor.Device, Math.Round(c.Limit)));
        Assert.Equal(
        [
            ("Intel Core i9-9900K", 95), ("NVIDIA GeForce RTX 4090", 83),
            ("Samsung SSD 980 PRO 1TB", 81), ("Samsung SSD 870 EVO 4TB", 70)
        ], checks);
    }

    [Fact]
    public void No_cpu_limit_without_the_driver() =>
        Assert.Empty(Limits.Check(Read(NoDriver, DeviceGroup.Cpu), new Dictionary<string, float>()));

    [Fact]
    public void The_users_limit_wins()
    {
        var cpu = Read(Full, DeviceGroup.Cpu);
        string id = cpu.Named("CPU Package", SensorType.Temperature).Sensor.Id;
        Assert.Equal(80, Assert.Single(Limits.Check(cpu, new Dictionary<string, float> { [id] = 80 })).Limit);
    }

    [Fact]
    public void Unused_fan_headers_and_unconnected_inputs_are_hidden()
    {
        string[] visible = [.. Read(Full, DeviceGroup.Board)
            .Where(r => r.Sensor.Type is SensorType.Fan or SensorType.Temperature && !SensorRules.HiddenByDefault(r.Sensor, r.Value))
            .Select(r => r.Sensor.Name)];
        Assert.Equal(["Temperature #1", "Temperature #2", "Temperature #3", "Temperature #6", "Fan #1", "Fan #2", "Fan #3", "Fan #5", "Fan #6"], visible);
    }

    [Fact]
    public void A_fan_that_stopped_stays_visible() =>
        Assert.False(SensorRules.HiddenByDefault(Sensor(group: DeviceGroup.Board, type: SensorType.Fan), highest: 900));

    [Fact]
    public void Replay_moves_on_and_starts_over()
    {
        ReplaySensorSource source = Replay(Full);
        float?[] power = [.. Enumerable.Range(0, 5).Select(_ => source.Read(DeviceGroup.Cpu).Named("CPU Package", SensorType.Power).Value)];
        Assert.NotEqual(power[0], power[1]);
        Assert.Equal(power[0], power[4]);
    }
}
