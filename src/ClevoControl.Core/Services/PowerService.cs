using System.Runtime.InteropServices;
using ClevoControl.Core.Hardware;
using ClevoControl.Core.Settings;

namespace ClevoControl.Core.Services;

/// <summary>Clevo performance profiles, AC/battery switching, and display refresh rate.</summary>
public sealed class PowerService
{
    private readonly IClevoHardware _hw;
    private bool? _lastOnAc;

    public PowerService(IClevoHardware hw) => _hw = hw;

    public PerformanceProfile? ActiveProfile { get; private set; }

    public static bool IsOnAc => Platform.SystemStatus.Power().OnAc;

    /// <summary>Raised after a profile was sent to the EC.</summary>
    public event Action<PerformanceProfile>? ProfileApplied;

    public void SetProfile(PerformanceProfile profile)
    {
        _hw.SetPerformanceProfile(profile);
        ActiveProfile = profile;
        Log.Info($"Performance profile -> {profile}");
        ProfileApplied?.Invoke(profile);
    }

    /// <summary>Where <see cref="CheckPowerSource"/> reads the power source from (replaced by tests).</summary>
    internal Func<bool> OnAcSource { get; set; } = () => IsOnAc;

    /// <summary>
    /// Called periodically and on power events; applies AC/battery rules when the source changes
    /// (<paramref name="force"/>: at start and when the rules themselves changed). A profile set by the
    /// auto-switch is written to <see cref="PowerSettings.Profile"/> so the UI and fans per profile agree with the EC.
    /// </summary>
    public void CheckPowerSource(PowerSettings settings, bool force = false)
    {
        lock (_gate)
        {
            var onAc = OnAcSource();
            if (!force && _lastOnAc == onAc) return;
            _lastOnAc = onAc;
            if (force) _rules = RulesOf(settings);

            if (settings.AutoSwitch)
            {
                var profile = onAc ? settings.ProfileOnAc : settings.ProfileOnBattery;
                settings.Profile = profile;
                SetProfile(profile);
            }

            if (settings.LowRefreshOnBattery)
            {
                if (onAc) DisplayService.SetRefreshRate(DisplayService.GetMaxRefreshRate());
                else DisplayService.SetRefreshRate(settings.BatteryRefreshRate);
            }
        }
    }

    private readonly object _gate = new();
    private (bool, PerformanceProfile, PerformanceProfile, bool, int)? _rules;

    private static (bool, PerformanceProfile, PerformanceProfile, bool, int) RulesOf(PowerSettings s) =>
        (s.AutoSwitch, s.ProfileOnAc, s.ProfileOnBattery, s.LowRefreshOnBattery, s.BatteryRefreshRate);

    /// <summary>
    /// Applies <paramref name="settings"/> after they were changed (page or tray). An explicit
    /// profile choice is kept until the power source actually changes; the AC/battery rules are applied right away
    /// only when the rules themselves changed (auto-switch switched on, other profile for AC/battery …).
    /// </summary>
    public void Apply(PowerSettings settings)
    {
        lock (_gate)
        {
            var rulesChanged = _rules != RulesOf(settings);
            if (rulesChanged && settings.AutoSwitch)
            {
                CheckPowerSource(settings, force: true);
                return;
            }
            SetProfile(settings.Profile);
            if (rulesChanged) CheckPowerSource(settings, force: true);
        }
    }
}

/// <summary>Primary display refresh rate.</summary>
public static class DisplayService
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    private const int ENUM_CURRENT_SETTINGS = -1, DM_DISPLAYFREQUENCY = 0x400000, CDS_UPDATEREGISTRY = 1;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettings(string? device, int mode, ref DEVMODE dm);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettings(ref DEVMODE dm, int flags);

    private static DEVMODE New() => new() { dmSize = (short)Marshal.SizeOf<DEVMODE>() };

    public static int GetRefreshRate()
    {
        var dm = New();
        return EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref dm) ? dm.dmDisplayFrequency : 0;
    }

    /// <summary>Refresh rates available at the current resolution.</summary>
    public static List<int> GetRefreshRates()
    {
        var cur = New();
        if (!EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref cur)) return [];
        var set = new SortedSet<int>();
        var dm = New();
        for (var i = 0; EnumDisplaySettings(null, i, ref dm); i++)
        {
            if (dm.dmPelsWidth == cur.dmPelsWidth && dm.dmPelsHeight == cur.dmPelsHeight && dm.dmBitsPerPel == cur.dmBitsPerPel)
                set.Add(dm.dmDisplayFrequency);
        }
        return set.ToList();
    }

    public static int GetMaxRefreshRate() => GetRefreshRates().DefaultIfEmpty(60).Max();

    public static bool SetRefreshRate(int hz)
    {
        var rates = GetRefreshRates();
        if (rates.Count == 0) return false;
        var best = rates.OrderBy(r => Math.Abs(r - hz)).First();
        var dm = New();
        if (!EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref dm) || dm.dmDisplayFrequency == best) return true;
        dm.dmDisplayFrequency = best;
        dm.dmFields = DM_DISPLAYFREQUENCY;
        return ChangeDisplaySettings(ref dm, CDS_UPDATEREGISTRY) == 0;
    }
}
