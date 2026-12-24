using ClevoControl.Core;
using ClevoControl.Core.Hardware;
using ClevoControl.Core.Platform;
using ClevoControl.Core.Services;
using ClevoControl.Core.Settings;
using Xunit;

namespace ClevoControl.Tests;

public class PowerAutoSwitchTests
{
    private static (PowerService Power, PowerSettings Settings, Func<bool> Ac, Action<bool> SetAc) Create()
    {
        var onAc = true;
        var power = new PowerService(new SimulatedHardware("test")) { OnAcSource = () => onAc };
        var s = new PowerSettings
        {
            Profile = PerformanceProfile.Entertainment,
            AutoSwitch = true,
            ProfileOnAc = PerformanceProfile.Performance,
            ProfileOnBattery = PerformanceProfile.PowerSaving,
            SyncWindowsPowerMode = false,
            LowRefreshOnBattery = false,
        };
        return (power, s, () => onAc, v => onAc = v);
    }

    [Theory]
    [InlineData(PerformanceProfile.Quiet, WindowsPowerMode.BestEfficiency)]
    [InlineData(PerformanceProfile.PowerSaving, WindowsPowerMode.BestEfficiency)]
    [InlineData(PerformanceProfile.Entertainment, WindowsPowerMode.Balanced)]
    [InlineData(PerformanceProfile.Performance, WindowsPowerMode.BestPerformance)]
    public void Profile_switch_applies_its_windows_power_mode(PerformanceProfile profile, WindowsPowerMode expected)
    {
        var power = new PowerService(new SimulatedHardware("test"));
        WindowsPowerMode? applied = null;
        power.WindowsModeSetter = mode => { applied = mode; return true; };
        power.Apply(new PowerSettings { Profile = profile, SyncWindowsPowerMode = true });
        Assert.Equal(expected, applied);
    }

    [Fact]
    public void Auto_switch_keeps_the_settings_profile_in_sync()
    {
        var (power, s, _, setAc) = Create();
        power.CheckPowerSource(s, force: true); // start
        Assert.Equal(PerformanceProfile.Performance, s.Profile);
        Assert.Equal(PerformanceProfile.Performance, power.ActiveProfile);

        setAc(false);
        power.CheckPowerSource(s);
        Assert.Equal(PerformanceProfile.PowerSaving, s.Profile);
        Assert.Equal(PerformanceProfile.PowerSaving, power.ActiveProfile);
    }

    [Fact]
    public void Explicit_profile_choice_is_not_overridden_until_the_source_changes()
    {
        var (power, s, _, setAc) = Create();
        power.CheckPowerSource(s, force: true);

        s.Profile = PerformanceProfile.Quiet; // user-selected profile
        power.Apply(s);
        Assert.Equal(PerformanceProfile.Quiet, power.ActiveProfile);
        Assert.Equal(PerformanceProfile.Quiet, s.Profile);

        power.CheckPowerSource(s); // timer, same source
        Assert.Equal(PerformanceProfile.Quiet, power.ActiveProfile);

        setAc(false);
        power.CheckPowerSource(s);
        Assert.Equal(PerformanceProfile.PowerSaving, power.ActiveProfile);
        Assert.Equal(PerformanceProfile.PowerSaving, s.Profile);
    }

    [Fact]
    public void Changed_rules_apply_right_away()
    {
        var (power, s, _, setAc) = Create();
        s.AutoSwitch = false;
        power.CheckPowerSource(s, force: true);
        s.Profile = PerformanceProfile.Quiet;
        power.Apply(s);
        Assert.Equal(PerformanceProfile.Quiet, power.ActiveProfile);

        s.AutoSwitch = true; // switched on: the rule for the current source applies now
        power.Apply(s);
        Assert.Equal(PerformanceProfile.Performance, power.ActiveProfile);
        Assert.Equal(PerformanceProfile.Performance, s.Profile);

        s.ProfileOnAc = PerformanceProfile.Entertainment;
        power.Apply(s);
        Assert.Equal(PerformanceProfile.Entertainment, s.Profile);
    }
}

public class SettingsStoreLifetimeTests
{
    [Fact]
    public void Disposed_store_never_writes_a_pending_save()
    {
        var dir = Directory.CreateTempSubdirectory("clevo-store-").FullName;
        try
        {
            var store = new SettingsStore(dir);
            store.SaveSoon();
            store.Dispose();
            Thread.Sleep(1200);
            Assert.False(File.Exists(Path.Combine(dir, "settings.json")));
            store.SaveSoon(); // ignored after Dispose
            Thread.Sleep(1000);
            Assert.False(File.Exists(Path.Combine(dir, "settings.json")));
            Assert.True(store.SaveNow()); // an explicit save still works
            Assert.True(File.Exists(Path.Combine(dir, "settings.json")));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
