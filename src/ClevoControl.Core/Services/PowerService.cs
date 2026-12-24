using System.Runtime.InteropServices;
using ClevoControl.Core.Hardware;
using ClevoControl.Core.Native;
using ClevoControl.Core.Settings;

namespace ClevoControl.Core.Services;

/// <summary>Clevo performance profiles, AC/battery switching, and display refresh rate.</summary>
public sealed class PowerService
{
    private static readonly Guid OverlayEfficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    private static readonly Guid OverlayBalanced = Guid.Empty;
    private static readonly Guid OverlayPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");

    private readonly IClevoHardware _hw;
    private bool? _lastOnAc;

    public PowerService(IClevoHardware hw) => _hw = hw;

    internal Func<WindowsPowerMode, bool> WindowsModeSetter { get; set; } = TrySetWindowsPowerMode;

    public PerformanceProfile? ActiveProfile { get; private set; }

    public static bool IsOnAc => Platform.SystemStatus.IsOnAc();

    /// <summary>Raised after a profile was sent to the EC.</summary>
    public event Action<PerformanceProfile>? ProfileApplied;

    public void SetProfile(PerformanceProfile profile, bool syncWindows)
    {
        _hw.SetPerformanceProfile(profile);
        ActiveProfile = profile;
        Log.Info($"Performance profile -> {profile}" + (syncWindows ? " (+ Windows power mode)" : ""));
        ProfileApplied?.Invoke(profile);
        if (syncWindows && !WindowsModeSetter(WindowsModeForProfile(profile)))
            Log.Warn("Windows power mode could not be changed on this Windows version.");
    }

    internal static WindowsPowerMode WindowsModeForProfile(PerformanceProfile profile) => profile switch
    {
        PerformanceProfile.Performance => WindowsPowerMode.BestPerformance,
        PerformanceProfile.PowerSaving or PerformanceProfile.Quiet => WindowsPowerMode.BestEfficiency,
        _ => WindowsPowerMode.Balanced,
    };

    public static bool TrySetWindowsPowerMode(WindowsPowerMode mode)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var scheme = mode switch
        {
            WindowsPowerMode.BestEfficiency => OverlayEfficiency,
            WindowsPowerMode.BestPerformance => OverlayPerformance,
            _ => OverlayBalanced,
        };
        try { return Win32.PowerSetActiveOverlayScheme(scheme) == 0; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    public static WindowsPowerMode? GetWindowsPowerMode()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            if (Win32.PowerGetEffectiveOverlayScheme(out var scheme) != 0) return null;
            if (scheme == OverlayEfficiency) return WindowsPowerMode.BestEfficiency;
            if (scheme == OverlayPerformance) return WindowsPowerMode.BestPerformance;
            return WindowsPowerMode.Balanced;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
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
                SetProfile(profile, settings.SyncWindowsPowerMode);
            }

            if (settings.LowRefreshOnBattery)
            {
                if (onAc) DisplayService.SetRefreshRate(DisplayService.GetMaxRefreshRate());
                else DisplayService.SetRefreshRate(settings.BatteryRefreshRate);
            }
        }
    }

    private readonly object _gate = new();
    private (bool, PerformanceProfile, PerformanceProfile, bool, bool, int)? _rules;

    private static (bool, PerformanceProfile, PerformanceProfile, bool, bool, int) RulesOf(PowerSettings s) =>
        (s.AutoSwitch, s.ProfileOnAc, s.ProfileOnBattery, s.SyncWindowsPowerMode, s.LowRefreshOnBattery, s.BatteryRefreshRate);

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
            SetProfile(settings.Profile, settings.SyncWindowsPowerMode);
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
