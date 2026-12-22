namespace ClevoControl.Core.Platform;

public enum SupportVerdict
{
    /// <summary>Clevo interface found – ClevoControl should work.</summary>
    Supported,
    /// <summary>Clevo interface found, but something limits it (e.g. per-key keyboard, driver missing).</summary>
    Partial,
    /// <summary>Not a Clevo EC interface (TongFang/Uniwill, System76 open firmware …).</summary>
    NotSupported,
    Unknown,
}

public sealed record SupportFinding(string Text, bool Ok);

public sealed record SupportReport(SupportVerdict Verdict, string Summary, IReadOnlyList<SupportFinding> Findings);

/// <summary>Reports whether the Windows Clevo driver was detected.</summary>
public static class SupportCheck
{
    public static SupportReport Run(Hardware.IClevoHardware? hw = null)
    {
        var real = hw?.IsReal == true;
        return new SupportReport(real ? SupportVerdict.Supported : SupportVerdict.Unknown,
            real ? "Clevo driver (InsydeDCHU) found." : "Clevo driver (InsydeDCHU.dll) not found – install Clevo Control Center / your vendor's driver.",
            [new SupportFinding(hw?.Description ?? "no hardware", real)]);
    }
}
