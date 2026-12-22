namespace ClevoControl.Core.Hardware;

/// <summary>
/// Talks to a Clevo laptop through InsydeDCHU.dll. Command numbers are documented in docs/PROTOCOL.md.
/// </summary>
public sealed class ClevoHardware : IClevoHardware, IDisposable
{
    // DCHU command ids (same numbering as the ACPI WMBB/_DSM methods).
    internal const int CmdGetFanInfo = 0x0C;       // buffer: fan rpm / duty / temps
    internal const int CmdGetSpecs = 0x0D;         // buffer: hardware capabilities
    internal const int CmdKeyboardRgb = 0x67;      // 103: keyboard color / brightness
    internal const int CmdFanDuty = 0x68;          // 104: direct fan duty (one byte per fan)
    internal const int CmdOption = 0x79;           // 121: option setter, sub-command in the high byte

    internal const uint KbZoneBase = 0xF0000000;   // + zone << 24, payload 0x00BBRRGG
    internal const uint KbBrightness = 0xF4000000; // + level (0..255)
    internal const uint KbOn = 0xE007F001;
    internal const uint KbOff = 0xE0003001;

    internal const uint OptFanMode = 0x01;         // value: 0 auto, 1 max
    internal const uint OptPerformanceProfile = 0x19;

    private readonly DchuNative _dchu;
    private readonly WindowsHidStaticKeyboard? _staticKeyboard;

    public ClevoHardware(DchuNative dchu)
    {
        _dchu = dchu;
        KeyboardType = DetectKeyboardType();
        try
        {
            _staticKeyboard = WindowsHidStaticKeyboard.TryOpen();
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            Log.Warn("Keyboard HID detection failed; using the Clevo EC: " + ex.Message);
        }
        try
        {
            ChassisLightBar = WindowsHidLightBar.TryOpen();
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            Log.Warn("Rear light bar: HID detection failed: " + ex.Message);
        }
    }

    public IChassisLightBar? ChassisLightBar { get; }

    public bool IsReal => true;

    public string Description => $"Clevo DCHU ({_dchu.LibraryPath})";

    public KeyboardType KeyboardType { get; }

    private KeyboardType DetectKeyboardType()
    {
        try
        {
            var spec = _dchu.GetBuffer(CmdGetSpecs);
            return spec[0x0F] switch
            {
                0x00 => KeyboardType.None,
                0x01 => KeyboardType.WhiteOnly,
                0x02 => KeyboardType.ThreeZoneRgb,
                0x06 or 0xF3 => KeyboardType.SingleZoneRgb,
                _ => KeyboardType.Unknown,
            };
        }
        catch
        {
            return KeyboardType.Unknown;
        }
    }

    public (FanReading Cpu, FanReading Gpu, FanReading? Gpu2) ReadFans()
    {
        var b = _dchu.GetBuffer(CmdGetFanInfo);
        static int Rpm(byte hi, byte lo)
        {
            var raw = (hi << 8) | lo;
            return raw <= 0 ? 0 : (int)Math.Round(2_156_250.0 / raw);
        }
        static int Pct(byte duty) => (int)Math.Round(duty * 100 / 255.0);

        var cpu = new FanReading(Rpm(b[2], b[3]), Pct(b[16]), b[18]);
        var gpu = new FanReading(Rpm(b[4], b[5]), Pct(b[19]), b[21]);
        FanReading? gpu2 = (b[6] | b[7] | b[22] | b[24]) != 0 ? new FanReading(Rpm(b[6], b[7]), Pct(b[22]), b[24]) : null;
        return (cpu, gpu, gpu2);
    }

    public (int Cpu, int Gpu) ReadFanTemperatures()
    {
        var buffer = _dchu.GetBuffer(CmdGetFanInfo);
        return (buffer[18], buffer[21]);
    }

    public void SetKeyboardColor(RgbColor color)
    {
        if (_staticKeyboard is { } keyboard)
        {
            keyboard.SetColor(color);
            return;
        }
        var zones = KeyboardType == KeyboardType.ThreeZoneRgb ? 3 : 1;
        for (var zone = 0; zone < zones; zone++) SetKeyboardZoneColor(zone, color);
    }

    private void SetKeyboardZoneColor(int zone, RgbColor c)
    {
        zone = Math.Clamp(zone, 0, 3);
        // Payload byte order is B, R, G (from most to least significant).
        var arg = KbZoneBase | ((uint)zone << 24) | ((uint)c.B << 16) | ((uint)c.R << 8) | c.G;
        _dchu.Set(CmdKeyboardRgb, arg);
    }

    public void SetKeyboardBrightness(byte level)
    {
        if (_staticKeyboard is { } keyboard) keyboard.SetBrightness(level);
        else _dchu.Set(CmdKeyboardRgb, KbBrightness | level);
    }

    public void SetKeyboardPower(bool on)
    {
        if (_staticKeyboard is { } keyboard) keyboard.SetPower(on);
        else _dchu.Set(CmdKeyboardRgb, on ? KbOn : KbOff);
    }

    public void Dispose()
    {
        _staticKeyboard?.Dispose();
        ChassisLightBar?.Dispose();
    }

    public void SetFanMode(FanMode mode)
    {
        switch (mode)
        {
            case FanMode.Max:
                SetOption(OptFanMode, 1);
                break;
            default:
                // Switching to "auto" while the EC already believes it is in auto mode does not
                // cancel a directly written duty. Going through "max" first resets it reliably.
                SetOption(OptFanMode, 1);
                Thread.Sleep(150);
                SetOption(OptFanMode, 0);
                break;
        }
    }

    public void SetFanDuty(byte cpu, byte gpu1, byte gpu2)
    {
        var arg = cpu | ((uint)gpu1 << 8) | ((uint)gpu2 << 16);
        _dchu.Set(CmdFanDuty, arg);
    }

    // The EC value equals Clevo's UI index: 0 Quiet, 1 Power saving, 2 Performance, 3 Entertainment.
    // Verified from Clevo's Fn-key app, which sends ReadAppSettings(1,1) unchanged as option 0x19
    // (only Performance may get extra flags: 0x80 = turbo fan, 0x40 = an unknown model option).
    // NOTE: v0.1.0 used a wrong, permuted mapping (Performance was sent as Quiet).
    internal static uint ProfileToEc(PerformanceProfile p) => p switch
    {
        PerformanceProfile.Quiet => 0,
        PerformanceProfile.PowerSaving => 1,
        PerformanceProfile.Performance => 2,
        _ => 3, // Entertainment
    };

    public void SetPerformanceProfile(PerformanceProfile profile)
    {
        SetOption(OptPerformanceProfile, ProfileToEc(profile));
        try
        {
            // Keep Clevo's own Control Center in sync so it does not re-apply an old mode.
            _dchu.WriteAppSettings(1, 1, [(byte)profile]);
        }
        catch { /* best effort */ }
    }

    public PerformanceProfile? ReadStoredPerformanceProfile()
    {
        try
        {
            var v = _dchu.ReadAppSettings(1, 1, 1)[0];
            return v <= 3 ? (PerformanceProfile)v : null;
        }
        catch
        {
            return null;
        }
    }

    // FlexiCharger via SetDCHU_DataEx(4, …): sub-command 30 reads, 31 writes (from Clevo's Control Center).
    private const int CmdEx = 4;
    private const byte ExGetCharger = 30, ExSetCharger = 31;
    private DchuEx? _ex;
    private bool _exTried;

    private DchuEx? Ex
    {
        get
        {
            if (!_exTried)
            {
                _exTried = true;
                _ex = DchuEx.TryLoad(_dchu.LibraryPath);
            }
            return _ex;
        }
    }

    public ChargeLimitInfo? ReadChargeLimit()
    {
        try
        {
            if (Ex is not { } ex) return null;
            var r = ex.Call(CmdEx, [ExGetCharger]);
            var starts = r[16..32].Where(b => b is > 0 and <= 100).Select(b => (int)b).ToList();
            var stops = r[32..48].Where(b => b is > 0 and <= 100).Select(b => (int)b).ToList();
            if (starts.Count == 0 || stops.Count == 0) return null; // not supported on this model
            return new ChargeLimitInfo(r[0] != 0, r[1], r[2], starts, stops);
        }
        catch
        {
            return null;
        }
    }

    public void SetChargeLimit(bool enabled, int start, int stop)
    {
        var info = ReadChargeLimit() ?? throw new NotSupportedException("FlexiCharger is not supported on this model.");
        if (!info.StartOptions.Contains(start) || !info.StopOptions.Contains(stop) || start >= stop)
            throw new ArgumentException("Charge thresholds must be one of the values offered by the firmware, start < stop.");
        Ex!.Call(CmdEx, [ExSetCharger, (byte)(enabled ? 1 : 0), (byte)start, (byte)stop]);
    }

    public byte[] ReadSpecBuffer() => _dchu.GetBuffer(CmdGetSpecs);

    public byte[] ReadFanBuffer() => _dchu.GetBuffer(CmdGetFanInfo);

    private void SetOption(uint sub, uint value) => _dchu.Set(CmdOption, (sub << 24) | (value & 0x00FFFFFF));
}
