using ClevoControl.Core.Hardware;
using ClevoControl.Core.Lighting;
using ClevoControl.Core.Services;
using ClevoControl.Core.Settings;

namespace ClevoControl.Core;

/// <summary>Which feature changed the state last (see <see cref="ControlCenter.LastChange"/>).</summary>
public enum ChangeSource
{
    None,
    /// <summary>Changed by hand on a page or in the tray.</summary>
    User,
    /// <summary>AC/battery profile auto-switch.</summary>
    PowerAutoSwitch,
    /// <summary>Fans per profile loaded the fan settings of the new profile.</summary>
    FanProfile,
}

/// <summary>Last state change: source, a localized one-line description and when it happened.</summary>
public sealed record StateChange(ChangeSource Source, string Description, DateTime Time);

/// <summary>Wires all services together. One instance per app.</summary>
public sealed class ControlCenter : IDisposable
{
    private readonly Timer _powerTimer;

    public ControlCenter(IClevoHardware hardware, SettingsStore store)
    {
        Hardware = hardware;
        Store = store;
        Sensors = new SensorService(hardware, SensorService.SelectPollingMode(Settings.Fan.Mode, backgrounded: true));
        Lighting = new LightingEngine(hardware, Settings.Keyboard);
        Fans = new FanController(hardware, Sensors, Settings.Fan, () => store.SaveSoon());
        Power = new PowerService(hardware);
        Power.ProfileApplied += OnProfileApplied;
        _fanProfileOwner = Settings.Power.Profile;

        if (store.IsFirstRun)
        {
            // Adopt whatever profile the laptop currently uses instead of overriding it.
            if (hardware.ReadStoredPerformanceProfile() is { } current) Settings.Power.Profile = current;
            store.SaveNow();
        }
        else
        {
            Power.SetProfile(Settings.Power.Profile);
        }
        var startProfile = Settings.Power.Profile;
        Power.CheckPowerSource(Settings.Power, force: Settings.Power.AutoSwitch);
        if (Settings.Power.Profile != startProfile) store.SaveSoon();
        _powerTimer = new Timer(_ => { try { CheckPowerSource(); } catch { } }, null, 5000, 5000);

        German = Language.IsGerman(Settings.General.Language);

        if (Hardware.ChassisLightBar is not null) ApplyChassisLightBar();
    }

    // ------------------------------------------------------------------ status: last change source

    /// <summary>Language of texts produced by Core (notifications, <see cref="StateChange.Description"/>), fixed at start like the apps' Loc.</summary>
    public bool German { get; }

    private string T(string de, string en) => German ? de : en;

    /// <summary>Who changed the state last, with a description for the UI (null = nothing since start).</summary>
    public StateChange? LastChange { get; private set; }

    public ChangeSource LastChangeSource => LastChange?.Source ?? ChangeSource.None;

    /// <summary>Raised (any thread) when <see cref="LastChange"/> changes.</summary>
    public event Action? StatusChanged;

    /// <summary>Nesting depth of changes made by a feature rather than by hand, per thread.</summary>
    [ThreadStatic] private static int t_featureDepth;

    /// <summary>Records who changed the state. Pages may call this for changes made through other features.</summary>
    public void ReportChange(ChangeSource source, string description)
    {
        LastChange = new StateChange(source, description, DateTime.Now);
        StatusChanged?.Invoke();
    }

    /// <summary>Runs <paramref name="action"/> as a change made by a feature: manual-change tracking is suspended.</summary>
    private void AsFeature(Action action)
    {
        t_featureDepth++;
        try { action(); }
        finally { t_featureDepth--; }
    }

    /// <summary>Lighting, profile or fans were changed: by hand unless a feature is running.</summary>
    private void NoteManualChange()
    {
        if (t_featureDepth > 0) return;
        if (LastChange?.Source is null or ChangeSource.User) return;
        LastChange = new StateChange(ChangeSource.User, T("Von Hand eingestellt", "Set by hand"), DateTime.Now);
        StatusChanged?.Invoke();
    }

    internal static string ProfileText(PerformanceProfile p, bool de) => p switch
    {
        PerformanceProfile.Quiet => de ? "Leise" : "Quiet",
        PerformanceProfile.PowerSaving => de ? "Stromsparen" : "Power saving",
        PerformanceProfile.Performance => de ? "Maximale Leistung" : "Max performance",
        _ => de ? "Ausgewogen" : "Balanced",
    };

    internal static string FanModeText(FanMode m, bool de) => m switch
    {
        FanMode.Max => "Maximum",
        FanMode.Custom => de ? "Eigene Kurve" : "Custom curve",
        FanMode.Static => de ? "Feste Drehzahl" : "Static speed",
        _ => de ? "Automatisch" : "Automatic",
    };

    /// <summary>
    /// AC/battery check (timer and power events). Records the change when the auto-switch set a profile.
    /// Does nothing while the laptop sleeps or the EC is still settling after resume.
    /// </summary>
    public void CheckPowerSource()
    {
        if (_suspended) return;
        var before = Power.ActiveProfile;
        Power.CheckPowerSource(Settings.Power);
        if (Settings.Power.AutoSwitch && Power.ActiveProfile is { } p && p != before)
        {
            Store.SaveSoon();
            ReportChange(ChangeSource.PowerAutoSwitch, T($"Profil „{ProfileText(p, true)}“ vom Netzteil-Automatismus gesetzt ({(PowerService.IsOnAc ? "Netzteil" : "Akku")})",
                $"Profile “{ProfileText(p, false)}” set by the AC/battery auto-switch ({(PowerService.IsOnAc ? "on AC" : "on battery")})"));
        }
    }

    public IClevoHardware Hardware { get; }
    public SettingsStore Store { get; }
    public AppSettings Settings => Store.Current;
    public SensorService Sensors { get; }
    public LightingEngine Lighting { get; }
    public FanController Fans { get; }
    public PowerService Power { get; }

    /// <summary>Raised when the active fan settings were swapped because the performance profile changed.</summary>
    public event Action? FanSettingsSwapped;

    private PerformanceProfile _fanProfileOwner;
    private FanMode? _modeBeforeBoost;

    public void ApplyKeyboard()
    {
        NoteManualChange();
        Lighting.Apply(Settings.Keyboard);
        Store.SaveSoon();
    }

    public string? ChassisLightBarError { get; private set; }

    public void ApplyChassisLightBar()
    {
        NoteManualChange();
        if (Hardware.ChassisLightBar is { } lightBar)
        {
            try
            {
                var settings = Settings.RearLightBar;
                lightBar.Apply(settings.Enabled, settings.Color, settings.Brightness);
                ChassisLightBarError = null;
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception)
            {
                ChassisLightBarError = ex.Message;
                Log.Warn("Rear light bar update failed: " + ex.Message);
            }
        }
        Store.SaveSoon();
    }

    public void ApplyFans()
    {
        NoteManualChange();
        Fans.Apply(Settings.Fan);
        UpdateSensorPolling();
        Store.SaveSoon();
    }

    private volatile bool _windowVisible;

    public void SetWindowVisible(bool visible)
    {
        _windowVisible = visible;
        UpdateSensorPolling();
    }

    private void UpdateSensorPolling() =>
        Sensors.PollingMode = SensorService.SelectPollingMode(Settings.Fan.Mode, backgrounded: !_windowVisible);

    public void ApplyPower()
    {
        NoteManualChange();
        // An explicit profile choice wins over the AC/battery auto-switch until the power source changes.
        Power.Apply(Settings.Power);
        Store.SaveSoon();
    }

    /// <summary>Toggles fans between maximum and the previous mode.</summary>
    public void ToggleFanBoost()
    {
        if (Settings.Fan.Mode == FanMode.Max)
        {
            Settings.Fan.Mode = _modeBeforeBoost ?? FanMode.Auto;
            _modeBeforeBoost = null;
        }
        else
        {
            _modeBeforeBoost = Settings.Fan.Mode;
            Settings.Fan.Mode = FanMode.Max;
        }
        ApplyFans();
    }

    private FanProfile SnapshotFans() => new()
    {
        Mode = Settings.Fan.Mode,
        StaticDuty = Settings.Fan.StaticDuty,
        CpuCurve = Settings.Fan.CpuCurve.Select(p => new FanCurvePoint(p.Temperature, p.Duty)).ToList(),
        GpuCurve = Settings.Fan.GpuCurve.Select(p => new FanCurvePoint(p.Temperature, p.Duty)).ToList(),
    };

    /// <summary>Call when "fans per profile" is switched on, so the current fans belong to the current profile.</summary>
    public void InitFanProfiles()
    {
        _fanProfileOwner = Settings.Power.Profile;
        Settings.Fan.Profiles[_fanProfileOwner] = SnapshotFans();
        Store.SaveSoon();
    }

    private void OnProfileApplied(PerformanceProfile profile)
    {
        var f = Settings.Fan;
        if (!f.PerProfile || profile == _fanProfileOwner)
        {
            _fanProfileOwner = profile;
            return;
        }
        f.Profiles[_fanProfileOwner] = SnapshotFans();
        if (f.Profiles.TryGetValue(profile, out var fp))
        {
            f.Mode = fp.Mode;
            f.StaticDuty = fp.StaticDuty;
            f.CpuCurve = fp.CpuCurve.Select(p => new FanCurvePoint(p.Temperature, p.Duty)).ToList();
            f.GpuCurve = fp.GpuCurve.Select(p => new FanCurvePoint(p.Temperature, p.Duty)).ToList();
        }
        _fanProfileOwner = profile;
        Fans.Apply(f);
        UpdateSensorPolling();
        Store.SaveSoon();
        if (t_featureDepth == 0)
            ReportChange(ChangeSource.FanProfile, T($"Lüfter vom Profil „{ProfileText(profile, true)}“ übernommen (Lüfter pro Profil)",
                $"Fans loaded from profile “{ProfileText(profile, false)}” (fans per profile)"));
        FanSettingsSwapped?.Invoke();
    }

    private Timer? _resumeTimer;

    /// <summary>Between <see cref="OnSuspend"/> and the end of the settle delay after <see cref="OnResume"/>: no AC/battery switching.</summary>
    private volatile bool _suspended;

    /// <summary>True while the laptop sleeps or the EC is still settling after resume.</summary>
    public bool IsSuspended => _suspended;

    /// <summary>Delay after resume before the EC is touched again.</summary>
    public static readonly TimeSpan ResumeSettle = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Before sleep: stop every access to the EC (lighting, sensors) and hand fans back to the firmware.
    /// </summary>
    public void OnSuspend()
    {
        Log.Info("Suspend: pausing EC access");
        _suspended = true;
        _resumeTimer?.Dispose();
        _resumeTimer = null;
        Lighting.Paused = true;
        Sensors.Paused = true;
        try { Fans.Suspend(); } catch (Exception ex) { Log.Error("Fan suspend failed", ex); }
    }

    /// <summary>
    /// After resume the ACPI/EC and the PCIe devices need a moment. Talking to the EC right away
    /// (as 0.2.0 did) is risky, so everything restarts only after a delay. The performance profile
    /// is kept by the firmware itself and is not re-sent.
    /// </summary>
    public void OnResume()
    {
        Log.Info("Resume: waiting before touching the EC");
        _resumeTimer?.Dispose();
        Timer? timer = null;
        timer = new Timer(_ =>
        {
            // A new suspend (or resume) replaced this timer: it must not re-enable anything.
            if (!ReferenceEquals(Volatile.Read(ref _resumeTimer), timer)) return;
            try
            {
                Sensors.Paused = false;
                Fans.Resume();
                Lighting.Invalidate();
                Lighting.Paused = false;
                Log.Info("Resume: EC access re-enabled");
            }
            catch (Exception ex)
            {
                Log.Error("Resume failed", ex);
            }
            finally
            {
                _suspended = false;
            }
        }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _resumeTimer = timer;
        timer.Change(ResumeSettle, Timeout.InfiniteTimeSpan);
    }

    public void Dispose() => Dispose(saveSettings: true);

    /// <summary>
    /// Stops everything. <paramref name="saveSettings"/> = false discards the in-memory settings (reload after
    /// settings.json was edited by hand: the old state must not overwrite the file).
    /// </summary>
    public void Dispose(bool saveSettings)
    {
        _powerTimer.Dispose();
        _resumeTimer?.Dispose();
        if (saveSettings) Store.SaveNow();
        Store.Dispose();
        Lighting.Dispose();
        Fans.StopStaticKeepAlive();
        if (Settings.General.RestoreAutoFanOnExit || Settings.Fan.Mode == FanMode.Custom) Fans.Dispose();
        Sensors.Dispose();
        if (Hardware is IDisposable disposableHardware) disposableHardware.Dispose();
        else Hardware.ChassisLightBar?.Dispose();
    }
}
