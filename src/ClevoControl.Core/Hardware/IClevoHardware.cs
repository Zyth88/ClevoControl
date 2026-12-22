namespace ClevoControl.Core.Hardware;

/// <summary>Everything the app needs from the laptop's embedded controller.</summary>
public interface IClevoHardware
{
    /// <summary>True when talking to real hardware, false in simulation mode.</summary>
    bool IsReal { get; }

    string Description { get; }

    KeyboardType KeyboardType { get; }

    /// <summary>A separately detected chassis light bar, if this model exposes a supported controller.</summary>
    IChassisLightBar? ChassisLightBar => null;

    /// <summary>Reads fan speed, duty cycle and temperature of CPU/GPU from the EC.</summary>
    (FanReading Cpu, FanReading Gpu, FanReading? Gpu2) ReadFans();

    /// <summary>Reads only CPU/GPU temperatures for background fan-curve control.</summary>
    (int Cpu, int Gpu) ReadFanTemperatures()
    {
        var (cpu, gpu, _) = ReadFans();
        return (cpu.TemperatureC, gpu.TemperatureC);
    }

    /// <summary>Sets the whole keyboard (all zones) to one color. Values are sent as-is.</summary>
    void SetKeyboardColor(RgbColor color);

    /// <summary>Hardware brightness 0..255.</summary>
    void SetKeyboardBrightness(byte level);

    void SetKeyboardPower(bool on);

    void SetFanMode(FanMode mode);

    /// <summary>Sets fan duty directly (0..255 per fan). FanController applies user-selected Static duty or a safety-checked Custom curve.</summary>
    void SetFanDuty(byte cpu, byte gpu1, byte gpu2);

    void SetPerformanceProfile(PerformanceProfile profile);

    /// <summary>Reads the profile stored by Clevo's Control Center (may be null if unknown).</summary>
    PerformanceProfile? ReadStoredPerformanceProfile();

    /// <summary>FlexiCharger state, or null if the model does not report support.</summary>
    ChargeLimitInfo? ReadChargeLimit();

    /// <summary>Sets FlexiCharger. Only call with values from <see cref="ChargeLimitInfo"/> options.</summary>
    void SetChargeLimit(bool enabled, int start, int stop);

    /// <summary>Raw spec buffer (EC command 0x0D) for diagnostics.</summary>
    byte[] ReadSpecBuffer();

    /// <summary>Raw fan buffer (EC command 0x0C) for diagnostics.</summary>
    byte[] ReadFanBuffer();
}
