using System.Collections.Concurrent;
using ClevoControl.Core;
using ClevoControl.Core.Hardware;
using ClevoControl.Core.Services;
using ClevoControl.Core.Settings;
using Xunit;

namespace ClevoControl.Tests;

public sealed class SensorPollingBehaviorTests
{
    [Theory]
    [InlineData(false, FanMode.Auto, SensorPollingMode.FullTelemetry)]
    [InlineData(false, FanMode.Custom, SensorPollingMode.FullTelemetry)]
    [InlineData(false, FanMode.Static, SensorPollingMode.FullTelemetry)]
    [InlineData(false, FanMode.Max, SensorPollingMode.FullTelemetry)]
    [InlineData(true, FanMode.Custom, SensorPollingMode.TemperatureOnly)]
    [InlineData(true, FanMode.Auto, SensorPollingMode.Stopped)]
    [InlineData(true, FanMode.Static, SensorPollingMode.Stopped)]
    [InlineData(true, FanMode.Max, SensorPollingMode.Stopped)]
    public void Polling_mode_matches_visibility_and_fan_mode(bool backgrounded, FanMode fanMode, SensorPollingMode expected) =>
        Assert.Equal(expected, SensorService.SelectPollingMode(fanMode, backgrounded));

    [Fact]
    public async Task Stopped_mode_skips_reads_and_temperature_only_does_not_record_full_history()
    {
        var hardware = new CountingHardware(92, 92);
        using var sensors = new SensorService(hardware);
        await WaitForUpdate(sensors);
        var historyCount = sensors.History.Count;

        sensors.PollingMode = SensorPollingMode.Stopped;
        var reads = hardware.ReadCount;
        await Task.Delay(1200);
        Assert.Equal(reads, hardware.ReadCount);

        var temperatureUpdate = WaitForUpdate(sensors);
        sensors.PollingMode = SensorPollingMode.TemperatureOnly;
        await temperatureUpdate;
        Assert.Equal(historyCount, sensors.History.Count);
        Assert.Equal(reads, hardware.ReadCount);
        Assert.Equal(1, hardware.TemperatureReadCount);
        Assert.Equal(92, sensors.Latest.Cpu.TemperatureC);
    }

    [Fact]
    public async Task Static_mode_keeps_the_exact_requested_duty_at_high_temperature()
    {
        var hardware = new CountingHardware(92, 92);
        using var sensors = new SensorService(hardware);
        var settings = new FanSettings { Mode = FanMode.Static, StaticDuty = 25 };
        using var fans = new FanController(hardware, sensors, settings);

        await WaitForUpdate(sensors);

        Assert.Equal((byte)64, hardware.Duties.Last().Cpu);
        Assert.Equal((byte)64, hardware.Duties.Last().Gpu1);
    }

    [Fact]
    public async Task Custom_mode_retains_the_temperature_safety_floor()
    {
        var hardware = new CountingHardware(92, 92);
        using var sensors = new SensorService(hardware);
        var curve = new List<FanCurvePoint> { new(20, 10), new(100, 10) };
        var settings = new FanSettings { Mode = FanMode.Custom, CpuCurve = curve, GpuCurve = curve };
        using var fans = new FanController(hardware, sensors, settings);

        await WaitForUpdate(sensors);

        Assert.Equal((byte)255, hardware.Duties.Last().Cpu);
        Assert.Equal((byte)255, hardware.Duties.Last().Gpu1);
    }

    private static async Task WaitForUpdate(SensorService sensors)
    {
        var updated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(SensorSnapshot _) => updated.TrySetResult();
        sensors.Updated += Handler;
        try
        {
            await updated.Task.WaitAsync(TimeSpan.FromSeconds(4));
        }
        finally
        {
            sensors.Updated -= Handler;
        }
    }

    private sealed class CountingHardware(int cpuTemperature, int gpuTemperature) : IClevoHardware
    {
        private int _readCount;
        private int _temperatureReadCount;
        public int ReadCount => Volatile.Read(ref _readCount);
        public int TemperatureReadCount => Volatile.Read(ref _temperatureReadCount);
        public ConcurrentQueue<(byte Cpu, byte Gpu1, byte Gpu2)> Duties { get; } = new();
        public bool IsReal => false;
        public string Description => "test";
        public KeyboardType KeyboardType => KeyboardType.Unknown;

        public (FanReading Cpu, FanReading Gpu, FanReading? Gpu2) ReadFans()
        {
            Interlocked.Increment(ref _readCount);
            return (new(1000, 25, cpuTemperature), new(1000, 25, gpuTemperature), null);
        }

        public (int Cpu, int Gpu) ReadFanTemperatures()
        {
            Interlocked.Increment(ref _temperatureReadCount);
            return (cpuTemperature, gpuTemperature);
        }

        public void SetKeyboardColor(RgbColor color) { }
        public void SetKeyboardBrightness(byte level) { }
        public void SetKeyboardPower(bool on) { }
        public void SetFanMode(FanMode mode) { }
        public void SetFanDuty(byte cpu, byte gpu1, byte gpu2) => Duties.Enqueue((cpu, gpu1, gpu2));
        public void SetPerformanceProfile(PerformanceProfile profile) { }
        public PerformanceProfile? ReadStoredPerformanceProfile() => null;
        public ChargeLimitInfo? ReadChargeLimit() => null;
        public void SetChargeLimit(bool enabled, int start, int stop) { }
        public byte[] ReadSpecBuffer() => new byte[256];
        public byte[] ReadFanBuffer() => new byte[256];
    }
}
