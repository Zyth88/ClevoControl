using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClevoControl.Core.Settings;

public sealed class KeyboardSettings
{
    public bool Enabled { get; set; } = true;
    public RgbColor Color { get; set; } = new(0, 140, 255);
    /// <summary>0..100 %.</summary>
    public int Brightness { get; set; } = 100;

    // White balance correction (gain per channel). Single-zone Clevo LEDs are strongly red/blue heavy.
    public double GainRed { get; set; } = 0.71;
    public double GainGreen { get; set; } = 1.0;
    public double GainBlue { get; set; } = 0.78;

    /// <summary>Turn the keyboard light off after this many minutes without input (0 = never).</summary>
    public int IdleTimeoutMinutes { get; set; } = 0;

    public List<RgbColor> Favorites { get; set; } =
    [
        new(255, 255, 255), new(255, 0, 0), new(255, 120, 0), new(255, 220, 0), new(0, 255, 60),
        new(0, 255, 200), new(0, 140, 255), new(40, 0, 255), new(170, 0, 255), new(255, 0, 140),
    ];

    public KeyboardSettings Clone() => JsonSerializer.Deserialize<KeyboardSettings>(JsonSerializer.Serialize(this, SettingsStore.JsonOptions), SettingsStore.JsonOptions)!;
}

public sealed class FanCurvePoint
{
    public int Temperature { get; set; }
    public int Duty { get; set; }

    public FanCurvePoint() { }
    public FanCurvePoint(int temperature, int duty) { Temperature = temperature; Duty = duty; }
}

public sealed class FanSettings
{
    public FanMode Mode { get; set; } = FanMode.Auto;
    /// <summary>Fixed manual fan duty, in percent (0..100), used by <see cref="FanMode.Static"/>.</summary>
    public int StaticDuty { get; set; } = 60;
    public List<FanCurvePoint> CpuCurve { get; set; } = DefaultCurve();
    public List<FanCurvePoint> GpuCurve { get; set; } = DefaultCurve();
    /// <summary>GPU fan also reacts to CPU temperature (shared heat pipes on most Clevos).</summary>
    public bool GpuFollowsCpu { get; set; } = true;
    /// <summary>Maximum duty decrease per second (percent points) to avoid fan pumping.</summary>
    public int RampDownPerSecond { get; set; } = 3;

    /// <summary>
    /// Internal: true while ClevoControl has overridden the firmware fan control (max or custom duty).
    /// Persisted so that after a crash the next start knows it must hand control back.
    /// </summary>
    public bool OverrideActive { get; set; }

    /// <summary>Each performance profile remembers its own fan mode and curves.</summary>
    public bool PerProfile { get; set; }
    public Dictionary<PerformanceProfile, FanProfile> Profiles { get; set; } = [];

    public static List<FanCurvePoint> DefaultCurve() =>
    [
        new(40, 20), new(55, 30), new(65, 45), new(75, 65), new(85, 90), new(95, 100),
    ];
}

public sealed class FanProfile
{
    public FanMode Mode { get; set; } = FanMode.Auto;
    public int StaticDuty { get; set; } = 60;
    public List<FanCurvePoint> CpuCurve { get; set; } = FanSettings.DefaultCurve();
    public List<FanCurvePoint> GpuCurve { get; set; } = FanSettings.DefaultCurve();
}

/// <summary>
/// UI language without the apps' Loc class: "de", "en" or "auto" (follows the system UI language),
/// the same rule the apps use.
/// </summary>
public static class Language
{
    public static bool IsGerman(string? setting = "auto") => setting switch
    {
        "de" => true,
        "en" => false,
        _ => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de",
    };
}

public sealed class PowerSettings
{
    public PerformanceProfile Profile { get; set; } = PerformanceProfile.Entertainment;
    public bool AutoSwitch { get; set; }
    public PerformanceProfile ProfileOnAc { get; set; } = PerformanceProfile.Performance;
    public PerformanceProfile ProfileOnBattery { get; set; } = PerformanceProfile.PowerSaving;
    /// <summary>Lower the display refresh rate on battery and restore the maximum on AC.</summary>
    public bool LowRefreshOnBattery { get; set; }
    public int BatteryRefreshRate { get; set; } = 60;
}

public sealed class GeneralSettings
{
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    /// <summary>"auto", "de" or "en".</summary>
    public string Language { get; set; } = "auto";
    public bool RestoreAutoFanOnExit { get; set; } = true;

    /// <summary>The first-run setup card on the home page was dismissed.</summary>
    public bool FirstRunDone { get; set; }
    /// <summary>The "keeps running in the tray" notification was shown once.</summary>
    public bool TrayHintShown { get; set; }

    /// <summary>Quick settings tiles shown on the home page (ids, in order).</summary>
    public List<string> QuickTiles { get; set; } = ["kblight", "profile", "fanmax"];
}

public sealed class RearLightBarSettings
{
    public bool Enabled { get; set; } = true;
    public RgbColor Color { get; set; } = new(0, 140, 255);
    /// <summary>0..100 %; the controller accepts 0..50.</summary>
    public int Brightness { get; set; } = 100;
}

public sealed class AppSettings
{
    public int Version { get; set; } = 1;
    public KeyboardSettings Keyboard { get; set; } = new();
    public RearLightBarSettings RearLightBar { get; set; } = new();
    public FanSettings Fan { get; set; } = new();
    public PowerSettings Power { get; set; } = new();
    public GeneralSettings General { get; set; } = new();
}

public sealed class SettingsStore : IDisposable
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>~/.config/ClevoControl or %APPDATA%ClevoControl; CLEVOCONTROL_CONFIG_DIR overrides it (tests, screenshots, portable use).</summary>
    public static string DefaultDirectory =>
        Environment.GetEnvironmentVariable("CLEVOCONTROL_CONFIG_DIR") is { Length: > 0 } custom ? custom :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClevoControl");

    private readonly string _path;
    private readonly object _sync = new();
    private Timer? _debounce;
    private volatile bool _disposed;
    private int _retries;
    private const int MaxRetries = 5;

    public SettingsStore(string? directory = null)
    {
        var dir = directory ?? DefaultDirectory;
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "settings.json");
        IsFirstRun = !File.Exists(_path);
        Current = Load();
    }

    public AppSettings Current { get; private set; }

    public string FilePath => _path;

    /// <summary>True when no settings file existed yet (first start of the app).</summary>
    public bool IsFirstRun { get; }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var json = File.ReadAllText(_path);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
                settings.General.QuickTiles?.RemoveAll(id => id is "ambient" or "mute" or "micmute" or "throttle" or "winkey" or "hotkeys");
                return settings;
            }
        }
        catch
        {
            try { File.Copy(_path, _path + ".broken", true); } catch { }
        }
        return new AppSettings();
    }

    /// <summary>Saves after a short delay so rapid slider changes do not hammer the disk. Does nothing after <see cref="Dispose"/>.</summary>
    public void SaveSoon()
    {
        if (_disposed) return;
        Schedule(800);
    }

    private void Schedule(int delayMs)
    {
        lock (_sync)
        {
            if (_disposed) return;
            _debounce?.Dispose();
            _debounce = new Timer(_ => SaveFromTimer(), null, delayMs, Timeout.Infinite);
        }
    }

    private void SaveFromTimer()
    {
        lock (_sync)
        {
            if (_disposed) return;
            SaveNow();
        }
    }

    /// <summary>
    /// Writes the settings right away (cancels a pending delayed save). Returns false if it failed; a failed save
    /// (e.g. another thread changed a list while it was serialized) is retried shortly.
    /// </summary>
    public bool SaveNow()
    {
        lock (_sync)
        {
            _debounce?.Dispose();
            _debounce = null;
            try
            {
                var json = JsonSerializer.Serialize(Current, JsonOptions);
                var tmp = _path + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, _path, true);
                _retries = 0;
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn($"Saving settings failed: {ex.Message}");
                if (!_disposed && _retries < MaxRetries)
                {
                    _retries++;
                    _debounce = new Timer(_ => SaveFromTimer(), null, 500, Timeout.Infinite);
                }
                return false;
            }
        }
    }

    /// <summary>
    /// Stops delayed saves without writing (an explicit <see cref="SaveNow"/> still works). Used when the
    /// settings are reloaded from disk: the old in-memory state must not overwrite the file afterwards.
    /// </summary>
    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            _debounce?.Dispose();
            _debounce = null;
        }
    }
}
