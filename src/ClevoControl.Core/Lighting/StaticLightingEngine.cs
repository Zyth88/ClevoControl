using System.ComponentModel;
using ClevoControl.Core.Hardware;
using ClevoControl.Core.Settings;

namespace ClevoControl.Core.Lighting;

/// <summary>Applies one fixed keyboard color and handles brightness, power, and idle timeout.</summary>
public sealed class LightingEngine : IDisposable
{
    private readonly IClevoHardware _hardware;
    private readonly IChassisLightBar? _lightBar;
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private volatile KeyboardSettings _settings;
    private volatile bool _running = true;
    private volatile bool _invalidate = true;
    private DateTime _lastTick = DateTime.UtcNow;
    private DateTime _gapHoldUntil;
    private DateTime _lastErrorLog;
    private DateTime _lastLightBarErrorLog;
    private (bool Enabled, RgbColor Color, int Brightness)? _lastLightBarState;
    private RgbColor? _lastSent;
    private RgbColor? _lastPreview;
    private byte? _lastBrightness;
    private bool? _lastPower;
    private RgbColor? _overrideColor;
    private DateTime _overrideUntil;

    internal static readonly TimeSpan SleepGap = TimeSpan.FromSeconds(15);
    internal static readonly TimeSpan ResumeSettle = TimeSpan.FromSeconds(10);

    internal static DateTime? GapHold(DateTime last, DateTime now) => now - last > SleepGap ? now + ResumeSettle : null;

    public LightingEngine(IClevoHardware hardware, KeyboardSettings settings)
    {
        _hardware = hardware;
        _lightBar = hardware.ChassisLightBar;
        _settings = settings.Clone();
        _thread = new Thread(Loop) { IsBackground = true, Name = "LightingEngine", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public RgbColor CurrentColor { get; private set; }
    public bool KeyboardIsOn { get; private set; } = true;
    public volatile bool Paused;
    public event Action<RgbColor>? ColorChanged;

    public void Apply(KeyboardSettings settings)
    {
        _settings = settings.Clone();
        _invalidate = true;
        _wake.Set();
    }

    public void Invalidate()
    {
        _invalidate = true;
        _wake.Set();
    }

    public void Override(RgbColor color, TimeSpan duration)
    {
        _overrideColor = color;
        _overrideUntil = DateTime.UtcNow + duration;
        _wake.Set();
    }

    private void Loop()
    {
        while (_running)
        {
            var now = DateTime.UtcNow;
            if (GapHold(_lastTick, now) is { } hold && !Paused)
            {
                Log.Info("Lighting: system was asleep (no resume event) – re-sending the keyboard state shortly");
                _gapHoldUntil = hold;
            }
            _lastTick = now;

            if (now < _gapHoldUntil || Paused)
            {
                _wake.WaitOne(500);
                continue;
            }

            var settings = _settings;
            var overrideActive = _overrideColor is { } && now < _overrideUntil;
            var on = (settings.Enabled && !IsIdle(settings)) || overrideActive;
            try
            {
                if (_invalidate)
                {
                    _invalidate = false;
                    _lastSent = null;
                    _lastBrightness = null;
                    _lastPower = null;
                    _lastPreview = null;
                    _lastLightBarState = null;
                }

                if (_lastPower != on)
                {
                    _hardware.SetKeyboardPower(on);
                    _lastPower = on;
                    _lastSent = null;
                    _lastBrightness = null;
                    KeyboardIsOn = on;
                    if (!on) UpdatePreview(RgbColor.Black);
                }

                var color = overrideActive ? _overrideColor!.Value : settings.Color;
                if (on)
                {
                    var brightness = (byte)Math.Round(Math.Clamp(settings.Brightness, 0, 100) * 2.55);
                    if (_lastBrightness != brightness)
                    {
                        _hardware.SetKeyboardBrightness(brightness);
                        _lastBrightness = brightness;
                    }

                    var corrected = Correct(color, settings);
                    if (_lastSent != corrected)
                    {
                        _hardware.SetKeyboardColor(corrected);
                        _lastSent = corrected;
                    }
                    UpdatePreview(color);
                }
                ApplyLightBar(on, color, on ? settings.Brightness : 0);
            }
            catch (Exception ex)
            {
                if (DateTime.UtcNow - _lastErrorLog > TimeSpan.FromMinutes(1))
                {
                    _lastErrorLog = DateTime.UtcNow;
                    Log.Warn("Lighting: " + ex.Message);
                }
            }

            _wake.WaitOne(1000);
        }
    }

    private void ApplyLightBar(bool enabled, RgbColor color, int brightness)
    {
        if (_lightBar is null) return;
        if (!enabled) color = RgbColor.Black;
        var state = (enabled, color, brightness);
        if (_lastLightBarState == state) return;
        try
        {
            _lightBar.Apply(enabled, color, brightness);
            _lastLightBarState = state;
        }
        catch (Exception ex) when (ex is IOException or Win32Exception)
        {
            if (DateTime.UtcNow - _lastLightBarErrorLog > TimeSpan.FromMinutes(1))
            {
                _lastLightBarErrorLog = DateTime.UtcNow;
                Log.Warn("Rear light bar update failed: " + ex.Message);
            }
        }
    }

    private static bool IsIdle(KeyboardSettings settings) =>
        settings.IdleTimeoutMinutes > 0 && Platform.SystemStatus.IdleTime() > TimeSpan.FromMinutes(settings.IdleTimeoutMinutes);

    private static RgbColor Correct(RgbColor color, KeyboardSettings settings)
    {
        static byte ApplyGain(byte value, double gain) => (byte)Math.Clamp(Math.Round(value * gain), 0, 255);
        return new RgbColor(ApplyGain(color.R, settings.GainRed), ApplyGain(color.G, settings.GainGreen), ApplyGain(color.B, settings.GainBlue));
    }

    private void UpdatePreview(RgbColor color)
    {
        if (_lastPreview == color) return;
        _lastPreview = color;
        CurrentColor = color;
        ColorChanged?.Invoke(color);
    }

    public void Dispose()
    {
        _running = false;
        _wake.Set();
        _thread.Join(1000);
    }
}
