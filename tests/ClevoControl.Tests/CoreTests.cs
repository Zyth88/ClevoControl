using ClevoControl.Core;
using ClevoControl.Core.Hardware;
using ClevoControl.Core.Lighting;
using ClevoControl.Core.Services;
using ClevoControl.Core.Settings;
using Xunit;

namespace ClevoControl.Tests;

public class RgbColorTests
{
    [Theory]
    [InlineData("#FF8800", 255, 136, 0)]
    [InlineData("ff8800", 255, 136, 0)]
    [InlineData("#f80", 255, 136, 0)]
    [InlineData("0x0000FF", 0, 0, 255)]
    public void Parses_hex(string text, byte r, byte g, byte b) => Assert.Equal(new RgbColor(r, g, b), RgbColor.Parse(text));

    [Fact]
    public void Rejects_garbage() => Assert.False(RgbColor.TryParse("nope", out _));

    [Theory]
    [InlineData(255, 0, 0)]
    [InlineData(12, 200, 90)]
    [InlineData(255, 255, 255)]
    [InlineData(0, 0, 0)]
    public void Hsv_roundtrip(byte r, byte g, byte b)
    {
        var c = new RgbColor(r, g, b);
        var (h, s, v) = c.ToHsv();
        var back = RgbColor.FromHsv(h, s, v);
        Assert.InRange(Math.Abs(back.R - r), 0, 1);
        Assert.InRange(Math.Abs(back.G - g), 0, 1);
        Assert.InRange(Math.Abs(back.B - b), 0, 1);
    }

    [Fact]
    public void Kelvin_is_warm_at_night_and_neutral_at_day()
    {
        var warm = RgbColor.FromKelvin(2200);
        var day = RgbColor.FromKelvin(6500);
        Assert.True(warm.R > warm.B);
        Assert.InRange(day.R - day.B, -15, 15);
    }
}

public class StaticLightingTests
{
    private sealed class CapturingLightBar : IChassisLightBar
    {
        public bool UsesDiscreteColorPalette => false;
        public (bool Enabled, RgbColor Color, int Brightness)? State { get; private set; }
        public void Apply(bool enabled, RgbColor color, int brightnessPercent) => State = (enabled, color, brightnessPercent);
        public void Dispose() { }
    }

    [Fact]
    public void Rear_light_bar_follows_keyboard_enabled_color_and_brightness()
    {
        using var lightBar = new CapturingLightBar();
        var hardware = new ClevoControl.Core.Hardware.SimulatedHardware("test", lightBar);
        var settings = new KeyboardSettings { Color = new RgbColor(20, 40, 60), Brightness = 65 };
        using var lighting = new LightingEngine(hardware, settings);

        Assert.True(SpinWait.SpinUntil(() => lightBar.State == (true, settings.Color, 65), TimeSpan.FromSeconds(2)));

        settings.Color = new RgbColor(70, 80, 90);
        settings.Brightness = 35;
        lighting.Apply(settings);
        Assert.True(SpinWait.SpinUntil(() => lightBar.State == (true, settings.Color, 35), TimeSpan.FromSeconds(2)));

        settings.Enabled = false;
        lighting.Apply(settings);
        Assert.True(SpinWait.SpinUntil(() => lightBar.State == (false, RgbColor.Black, 0), TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void Applies_one_static_color_and_turns_the_keyboard_off_when_disabled()
    {
        var hardware = new ClevoControl.Core.Hardware.SimulatedHardware("test");
        var settings = new KeyboardSettings { Color = new RgbColor(20, 40, 60) };
        using var lighting = new LightingEngine(hardware, settings);
        using var changed = new ManualResetEventSlim();
        var expected = new RgbColor(60, 40, 20);
        lighting.ColorChanged += color => { if (color == expected) changed.Set(); };

        settings.Color = expected;
        lighting.Apply(settings);

        Assert.True(changed.Wait(TimeSpan.FromSeconds(2)));
        Assert.Equal(new RgbColor(43, 40, 16), hardware.LastColor);
        Assert.True(hardware.KeyboardOn);

        settings.Brightness = 40;
        lighting.Apply(settings);
        Assert.True(SpinWait.SpinUntil(() => hardware.LastBrightness == 102, TimeSpan.FromSeconds(2)));

        hardware.SetKeyboardColor(RgbColor.Black);
        hardware.SetKeyboardPower(false);
        lighting.Apply(settings);
        Assert.True(SpinWait.SpinUntil(() => hardware.KeyboardOn && hardware.LastColor == new RgbColor(43, 40, 16), TimeSpan.FromSeconds(2)));

        changed.Reset();
        settings.Enabled = false;
        lighting.Apply(settings);
        Assert.True(SpinWait.SpinUntil(() => !hardware.KeyboardOn, TimeSpan.FromSeconds(2)));

        settings.Enabled = true;
        lighting.Apply(settings);
        Assert.True(SpinWait.SpinUntil(() => hardware.KeyboardOn && hardware.LastBrightness == 102 && hardware.LastColor == new RgbColor(43, 40, 16), TimeSpan.FromSeconds(2)));
    }
}

public class FanCurveTests
{
    private static readonly List<FanCurvePoint> Curve = [new(40, 20), new(60, 40), new(80, 80)];

    [Theory]
    [InlineData(30, 20)]
    [InlineData(40, 20)]
    [InlineData(50, 30)]
    [InlineData(70, 60)]
    [InlineData(95, 80)]
    public void Interpolates(int temp, double expected) => Assert.Equal(expected, FanController.Evaluate(Curve, temp), 3);

    [Theory]
    [InlineData(0, 69, 0)]
    [InlineData(0, 70, 35)]
    [InlineData(10, 80, 70)]
    [InlineData(90, 82, 90)]
    [InlineData(0, 88, 100)]
    [InlineData(20, 99, 100)]
    public void Safety_floor_always_applies(double duty, int temp, double expected) => Assert.Equal(expected, FanController.Safe(duty, temp));
}

public class SettingsTests
{
    [Fact]
    public void Roundtrips_through_json()
    {
        var dir = Path.Combine(Path.GetTempPath(), "clevocontrol-test-" + Guid.NewGuid());
        try
        {
            var store = new SettingsStore(dir);
            Assert.True(store.IsFirstRun);
            store.Current.Keyboard.Color = new RgbColor(1, 2, 3);
            store.Current.Fan.CpuCurve.Add(new FanCurvePoint(99, 99));
            store.Current.Fan.Mode = FanMode.Static;
            store.Current.Fan.StaticDuty = 60;
            store.SaveNow();
            var again = new SettingsStore(dir);
            Assert.False(again.IsFirstRun);
            Assert.Equal(new RgbColor(1, 2, 3), again.Current.Keyboard.Color);
            Assert.Equal(FanMode.Static, again.Current.Fan.Mode);
            Assert.Equal(60, again.Current.Fan.StaticDuty);
            Assert.Contains(again.Current.Fan.CpuCurve, p => p.Temperature == 99);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("Music")]
    [InlineData("PerKey")]
    [InlineData("Off")]
    [InlineData("ScreenRegion")]
    public void Legacy_lighting_modes_load_as_static_color_settings(string effect)
    {
        var dir = Path.Combine(Path.GetTempPath(), "clevocontrol-test-" + Guid.NewGuid());
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "settings.json"), $$"""{"Keyboard":{"Effect":"{{effect}}","Color":"#010203"},"Fan":{"Mode":"Static","StaticDuty":60},"General":{"SceneHotkeys":true,"QuickTiles":["kblight","ambient","mute","micmute","throttle","winkey","hotkeys"]},"Cooling":{"Mode":"Cool","SavedBoostMode":0,"SavedMaxState":80},"KeyRemap":{"KeyboardLayout":"us","Enabled":true},"Games":{"OpenRgbServerEnabled":true},"Scenes":[{"Name":"Gaming"}]}""");
            using var store = new SettingsStore(dir);
            Assert.Equal(new RgbColor(1, 2, 3), store.Current.Keyboard.Color);
            Assert.DoesNotContain("hotkeys", store.Current.General.QuickTiles);
            Assert.DoesNotContain("ambient", store.Current.General.QuickTiles);
            Assert.DoesNotContain("mute", store.Current.General.QuickTiles);
            Assert.DoesNotContain("micmute", store.Current.General.QuickTiles);
            Assert.DoesNotContain("throttle", store.Current.General.QuickTiles);
            Assert.DoesNotContain("winkey", store.Current.General.QuickTiles);
            Assert.Equal(FanMode.Static, store.Current.Fan.Mode);
            Assert.Equal(60, store.Current.Fan.StaticDuty);
            Assert.True(store.SaveNow());

            var saved = File.ReadAllText(store.FilePath);
            Assert.DoesNotContain("\"Effect\"", saved);
            Assert.DoesNotContain("\"SceneHotkeys\"", saved);
            Assert.DoesNotContain("\"KeyRemap\"", saved);
            Assert.DoesNotContain("\"Cooling\"", saved);
            Assert.DoesNotContain("\"Games\"", saved);
            Assert.DoesNotContain("\"Scenes\"", saved);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}

public class ProfileMappingTests
{
    // Regression test for the 0.1.0 bug where Performance was sent to the EC as Quiet.
    [Theory]
    [InlineData(PerformanceProfile.Quiet, 0u)]
    [InlineData(PerformanceProfile.PowerSaving, 1u)]
    [InlineData(PerformanceProfile.Performance, 2u)]
    [InlineData(PerformanceProfile.Entertainment, 3u)]
    public void Ec_value_equals_clevo_ui_index(PerformanceProfile p, uint ec) =>
        Assert.Equal(ec, ClevoControl.Core.Hardware.ClevoHardware.ProfileToEc(p));
}

public class MonitorTests
{
    [Fact]
    public void Cpu_monitor_reports_cores()
    {
        using var cpu = new ClevoControl.Core.Monitoring.CpuMonitor();
        Assert.True(cpu.LogicalCores > 0);
        var s = cpu.Sample();
        Assert.All(s.Cores, c => Assert.InRange(c.LoadPercent, 0, 100));
    }
}

public class FanOverrideTests
{
    private sealed class CountingHardware : ClevoControl.Core.Hardware.IClevoHardware
    {
        public List<string> Calls { get; } = [];
        public bool IsReal => false;
        public string Description => "test";
        public KeyboardType KeyboardType => KeyboardType.SingleZoneRgb;
        public List<(byte Cpu, byte Gpu1, byte Gpu2)> Duties { get; } = [];
        public (FanReading Cpu, FanReading Gpu, FanReading? Gpu2) ReadFans() => (new(1000, 30, 50), new(1000, 30, 50), null);
        public void SetKeyboardColor(RgbColor color) { }
        public void SetKeyboardBrightness(byte level) { }
        public void SetKeyboardPower(bool on) { }
        public void SetFanMode(FanMode mode) => Calls.Add("mode:" + mode);
        public void SetFanDuty(byte cpu, byte gpu1, byte gpu2)
        {
            Calls.Add("duty");
            Duties.Add((cpu, gpu1, gpu2));
        }
        public void SetPerformanceProfile(PerformanceProfile profile) { }
        public PerformanceProfile? ReadStoredPerformanceProfile() => null;
        public byte[] ReadSpecBuffer() => new byte[256];
        public byte[] ReadFanBuffer() => new byte[256];
    }

    [Fact]
    public void Auto_without_override_sends_nothing_on_start_suspend_and_resume()
    {
        var hw = new CountingHardware();
        using var sensors = new ClevoControl.Core.Services.SensorService(hw) { Paused = true };
        var fans = new ClevoControl.Core.Services.FanController(hw, sensors, new FanSettings { Mode = FanMode.Auto });
        fans.Suspend();
        fans.Resume();
        fans.Dispose();
        Assert.Empty(hw.Calls);
    }

    [Fact]
    public void Max_then_auto_hands_control_back_once()
    {
        var hw = new CountingHardware();
        using var sensors = new ClevoControl.Core.Services.SensorService(hw) { Paused = true };
        var settings = new FanSettings { Mode = FanMode.Max };
        var fans = new ClevoControl.Core.Services.FanController(hw, sensors, settings);
        Assert.True(settings.OverrideActive);
        settings.Mode = FanMode.Auto;
        fans.Apply(settings);
        Assert.False(settings.OverrideActive);
        Assert.Equal(["mode:Max", "mode:Auto"], hw.Calls);
        fans.Dispose();
        Assert.Equal(2, hw.Calls.Count); // nothing more on exit
    }

    [Fact]
    public void Static_mode_applies_exact_speed_immediately_and_updates_while_active()
    {
        var hw = new CountingHardware();
        using var sensors = new ClevoControl.Core.Services.SensorService(hw) { Paused = true };
        var settings = new FanSettings { Mode = FanMode.Static, StaticDuty = 60 };
        using var fans = new ClevoControl.Core.Services.FanController(hw, sensors, settings);

        Assert.Equal((byte)153, hw.Duties[0].Cpu);
        Assert.Equal((byte)153, hw.Duties[0].Gpu1);
        Assert.Equal((byte)153, hw.Duties[0].Gpu2);
        Assert.True(settings.OverrideActive);

        settings.StaticDuty = 40;
        fans.Apply(settings);
        Assert.Equal((byte)102, hw.Duties[1].Cpu);
        Assert.Equal((byte)102, hw.Duties[1].Gpu1);
        Assert.Equal((byte)102, hw.Duties[1].Gpu2);
    }

    [Fact]
    public void Simulated_hardware_reports_fixed_duty_even_after_max_mode()
    {
        var hw = new ClevoControl.Core.Hardware.SimulatedHardware("test");
        hw.SetFanMode(FanMode.Max);
        hw.SetFanDuty(153, 153, 153);

        var fans = hw.ReadFans();
        Assert.Equal(60, fans.Cpu.DutyPercent);
        Assert.Equal(60, fans.Gpu.DutyPercent);
    }

    [Fact]
    public void Leftover_override_from_a_crash_is_restored_on_start()
    {
        var hw = new CountingHardware();
        using var sensors = new ClevoControl.Core.Services.SensorService(hw) { Paused = true };
        var settings = new FanSettings { Mode = FanMode.Auto, OverrideActive = true };
        _ = new ClevoControl.Core.Services.FanController(hw, sensors, settings);
        Assert.Equal(["mode:Auto"], hw.Calls);
        Assert.False(settings.OverrideActive);
    }
}

public class SleepGapTests
{
    [Fact]
    public void A_long_pause_of_the_lighting_loop_counts_as_resume()
    {
        var t = new DateTime(2026, 11, 15, 20, 0, 0, DateTimeKind.Utc);
        Assert.Null(LightingEngine.GapHold(t, t.AddSeconds(1)));     // normal frame
        Assert.Null(LightingEngine.GapHold(t, t.AddSeconds(10)));    // slow, but no sleep
        Assert.Equal(t.AddMinutes(30) + LightingEngine.ResumeSettle, LightingEngine.GapHold(t, t.AddMinutes(30)));
    }
}

public class AutostartTests
{
    [Fact]
    public void Task_xml_is_escaped_and_round_trips_the_exe_path()
    {
        var exe = @"C:\Users\A & B\Apps\ClevoControl\ClevoControl.exe";
        var xml = Autostart.TaskXml(exe, @"PC\A & B");
        Assert.Contains("<LogonTrigger>", xml);
        Assert.Contains(@"<UserId>PC\A &amp; B</UserId>", xml);
        Assert.Contains("<Arguments>--minimized</Arguments>", xml);
        Assert.Equal(exe, Autostart.ParseTaskCommand(xml));
        System.Xml.Linq.XDocument.Parse(xml); // well-formed
    }

    [Theory]
    [InlineData(@"""C:\Programs\ClevoControl\ClevoControl.exe"" --minimized", @"C:\Programs\ClevoControl\ClevoControl.exe")]
    [InlineData(@"C:\x\ClevoControl.exe --minimized", @"C:\x\ClevoControl.exe")]
    public void Parses_run_key_commands(string command, string exe) => Assert.Equal(exe, Autostart.ParseRunCommand(command));

    [Fact]
    public void Disabled_task_is_detected()
    {
        var xml = Autostart.TaskXml(@"C:\x\ClevoControl.exe", "S-1-5-21-1");
        Assert.True(Autostart.ParseTaskEnabled(xml));
        // The trigger's own <Enabled> must not count, only the task's <Settings>.
        var disabled = System.Text.RegularExpressions.Regex.Replace(xml, @"(<Settings>.*?)<Enabled>true</Enabled>", "$1<Enabled>false</Enabled>",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.False(Autostart.ParseTaskEnabled(disabled));
    }

    [Theory]
    [InlineData(@"C:\Code\ClevoControl\src\ClevoControl.App\bin\x64\Debug\net9.0-windows\win-x64\ClevoControl.exe", true)]
    [InlineData(@"C:\Users\A\AppData\Local\Programs\ClevoControl\ClevoControl.exe", false)]
    public void Development_builds_never_take_over_the_autostart(string path, bool dev) => Assert.Equal(dev, Autostart.IsDevelopmentBuild(path));
}
