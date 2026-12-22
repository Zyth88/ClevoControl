using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ClevoControl.Core.Hardware;

public interface IChassisLightBar : IDisposable
{
    bool UsesDiscreteColorPalette { get; }
    void Apply(bool enabled, RgbColor color, int brightnessPercent);
}

internal static class Ite8291LightBarProtocol
{
    public const ushort VendorId = 0x048D;
    public const ushort ClevoProductId = 0x7001;
    public const ushort IonicoProductId = 0x6005;
    public const ushort X58ProductId = 0x8911;
    public const ushort UsagePage = 0xFF03;
    public const ushort X58UsagePage = 0xFF89;
    public const int ClevoUsage = 0x02;
    public const int IonicoUsage = 0x01;
    public const int X58Usage = 0xCD;
    public const int ClevoFeatureReportLength = 8;
    public const int IonicoFeatureReportLength = 9;
    public const int X58FeatureReportLength = 9;
    public const int IonicoOutputReportLength = 65;
    public const int X58FrameLength = 0x40;
    private const int AddressableLedCount = 21;
    private static readonly (byte Id, byte R, byte G, byte B)[] X58Colors =
    [
        (0x01, 0xFF, 0x00, 0x00),
        (0x02, 0xFF, 0xFF, 0x00),
        (0x03, 0x80, 0xFF, 0x00),
        (0x04, 0x00, 0xFF, 0x00),
        (0x05, 0x00, 0xFF, 0xFF),
        (0x06, 0x00, 0x00, 0xFF),
        (0x07, 0x80, 0x00, 0xFF),
    ];

    public static bool IsClevo(HidInfo info) =>
        info.Vendor == VendorId && info.Product == ClevoProductId && info.UsagePage == UsagePage && info.Usage == ClevoUsage
        && info.FeatureLength >= ClevoFeatureReportLength;

    public static bool IsIonico(HidInfo info) =>
        info.Vendor == VendorId && info.Product == IonicoProductId && info.UsagePage == UsagePage && info.Usage == IonicoUsage
        && info.FeatureLength >= IonicoFeatureReportLength && info.OutputLength >= IonicoOutputReportLength;

    public static bool IsX58(HidInfo info) =>
        info.Vendor == VendorId && info.Product == X58ProductId && info.UsagePage == X58UsagePage && info.Usage == X58Usage
        && info.FeatureLength >= X58FeatureReportLength;

    public static bool Supports(HidInfo info) => IsClevo(info) || IsIonico(info) || IsX58(info);

    public static byte X58ColorId(RgbColor color)
    {
        var nearest = X58Colors[0];
        var nearestDistance = int.MaxValue;
        foreach (var candidate in X58Colors)
        {
            var red = color.R - candidate.R;
            var green = color.G - candidate.G;
            var blue = color.B - candidate.B;
            var distance = red * red + green * green + blue * blue;
            if (distance >= nearestDistance) continue;
            nearest = candidate;
            nearestDistance = distance;
        }
        return nearest.Id;
    }

    public static byte X58BrightnessLevel(int percent) => (byte)((Math.Clamp(percent, 0, 100) * 4 + 50) / 100);

    public static byte[] X58CommandReport(byte command, params byte[] payload)
    {
        if (payload.Length > X58FrameLength - 3)
            throw new ArgumentOutOfRangeException(nameof(payload), "X58 payload exceeds the 64-byte HID frame.");
        var report = new byte[X58FrameLength];
        report[0] = 0xCD;
        report[1] = 0xE2;
        report[2] = command;
        payload.CopyTo(report, 3);
        return report;
    }

    public static byte[] X58EffectReport() => X58CommandReport(0x05);
    public static byte[] X58ColorReport(RgbColor color) => X58CommandReport(0x03, X58ColorId(color));
    public static byte[] X58BrightnessReport(int percent) => X58CommandReport(0x02, (byte)(X58BrightnessLevel(percent) + 1));
    public static byte[] X58SpeedReport() => X58CommandReport(0x01, 0x03);

    public static byte[] ClevoColorReport(RgbColor color) => [0x14, 0x00, 0x01, color.R, color.G, color.B, 0x00, 0x00];

    public static byte[] ClevoModeReport(byte brightness) => [0x08, 0x22, 0x01, 0x0B, brightness, 0x01, 0x00, 0x00];

    public static byte[][] ClevoOffReports() =>
    [
        [0x12, 0x00, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00],
        [0x08, 0x05, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00],
        [0x08, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00],
        [0x1A, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01],
    ];

    public static byte HardwareBrightness(int percent)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        if (clamped == 0) return 0;
        return (byte)Math.Max(1, Math.Round(clamped * 50 / 100.0));
    }

    public static byte[] OffReport() => [0x00, 0x09, 0x02, 0, 0, 0, 0, 0, 0];

    public static byte[] ModeReport(byte brightness) => [0x00, 0x08, 0x02, 0x33, 0, brightness, 0x08, 0, 0];

    public static byte[] BeginReport() => [0x00, 0x12, 0, 0, 0, 0, 0, 0, 0];

    public static byte[] CommitReport() => [0x00, 0x12, 0, 1, 0, 0, 0, 0, 0];

    public static byte[] DirectFrame(RgbColor color)
    {
        var report = new byte[IonicoOutputReportLength];
        for (var led = 0; led < AddressableLedCount; led++)
        {
            var offset = 1 + led * 3;
            report[offset] = color.R;
            report[offset + 1] = color.B;
            report[offset + 2] = color.G;
        }
        return report;
    }
}

internal sealed class WindowsHidLightBar : IChassisLightBar
{
    private readonly object _gate = new();
    private readonly SafeFileHandle _handle;
    private readonly HidInfo _info;
    private readonly bool _clevoProtocol;
    private readonly bool _x58Protocol;
    private bool _disposed;

    private WindowsHidLightBar(SafeFileHandle handle, HidInfo info)
    {
        _handle = handle;
        _info = info;
        _clevoProtocol = Ite8291LightBarProtocol.IsClevo(info);
        _x58Protocol = Ite8291LightBarProtocol.IsX58(info);
    }

    public bool UsesDiscreteColorPalette => _x58Protocol;

    public static IChassisLightBar? TryOpen()
    {
        if (!OperatingSystem.IsWindows()) return null;

        foreach (var path in WindowsHid.HidPaths())
        {
            if (!path.Contains("vid_048d", StringComparison.OrdinalIgnoreCase)) continue;
            HidInfo info;
            using (var query = WindowsHid.CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (query.IsInvalid || WindowsHid.ReadInfo(query) is not { } found) continue;
                info = found;
            }

            if (info.Vendor == Ite8291LightBarProtocol.VendorId)
                Log.Info($"Rear light bar probe: ITE {info.Vendor:X4}:{info.Product:X4} usage {info.UsagePage:X4}/{info.Usage:X2}, reports feature {info.FeatureLength} B/output {info.OutputLength} B");
            if (!Ite8291LightBarProtocol.Supports(info)) continue;

            var handle = WindowsHid.CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                handle.Dispose();
                Log.Warn($"Rear light bar: found ITE {info.Vendor:X4}:{info.Product:X4}, but could not open it ({new Win32Exception(error).Message}).");
                return null;
            }

            var controller = Ite8291LightBarProtocol.IsClevo(info) ? "Clevo"
                : Ite8291LightBarProtocol.IsIonico(info) ? "Ionico" : "X58";
            Log.Info($"Rear light bar: {controller} ITE {info.Vendor:X4}:{info.Product:X4} at {path}");
            return new WindowsHidLightBar(handle, info);
        }
        return null;
    }

    public void Apply(bool enabled, RgbColor color, int brightnessPercent)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_x58Protocol)
            {
                SendFeature(Ite8291LightBarProtocol.X58EffectReport(), Ite8291LightBarProtocol.X58FrameLength);
                SendFeature(Ite8291LightBarProtocol.X58ColorReport(color), Ite8291LightBarProtocol.X58FrameLength);
                SendFeature(Ite8291LightBarProtocol.X58BrightnessReport(enabled ? brightnessPercent : 0), Ite8291LightBarProtocol.X58FrameLength);
                SendFeature(Ite8291LightBarProtocol.X58SpeedReport(), Ite8291LightBarProtocol.X58FrameLength);
                return;
            }

            var brightness = _clevoProtocol
                ? (byte)Math.Clamp(brightnessPercent, 0, 100)
                : Ite8291LightBarProtocol.HardwareBrightness(brightnessPercent);
            if (!enabled || brightness == 0)
            {
                if (_clevoProtocol)
                {
                    foreach (var report in Ite8291LightBarProtocol.ClevoOffReports()) SendFeature(report);
                }
                else SendFeature(Ite8291LightBarProtocol.OffReport());
                return;
            }

            if (_clevoProtocol)
            {
                SendFeature(Ite8291LightBarProtocol.ClevoColorReport(color));
                SendFeature(Ite8291LightBarProtocol.ClevoModeReport(brightness));
            }
            else
            {
                SendFeature(Ite8291LightBarProtocol.ModeReport(brightness));
                SendFeature(Ite8291LightBarProtocol.BeginReport());
                SendOutput(Ite8291LightBarProtocol.DirectFrame(color));
                SendFeature(Ite8291LightBarProtocol.CommitReport());
            }
        }
    }

    private void SendFeature(byte[] report) => SendFeature(report, _info.FeatureLength);

    private void SendFeature(byte[] report, int reportLength)
    {
        if (report.Length > reportLength)
            throw new ArgumentException("The HID report does not fit the selected report length.", nameof(report));
        var buffer = new byte[reportLength];
        report.CopyTo(buffer, 0);
        if (!WindowsHid.HidD_SetFeature(_handle, buffer, buffer.Length))
        {
            var error = Marshal.GetLastWin32Error();
            throw new IOException("Could not send a rear light bar feature report.", new Win32Exception(error));
        }
    }

    private void SendOutput(byte[] report)
    {
        var buffer = new byte[_info.OutputLength];
        report.CopyTo(buffer, 0);
        unsafe
        {
            fixed (byte* data = buffer)
            {
                if (!WriteFile(_handle, data, buffer.Length, out var written, IntPtr.Zero))
                {
                    var error = Marshal.GetLastWin32Error();
                    throw new IOException("Could not write the rear light bar color report.", new Win32Exception(error));
                }
                if (written != buffer.Length)
                    throw new IOException($"Rear light bar accepted {written} of {buffer.Length} report bytes.");
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _handle.Dispose();
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool WriteFile(SafeFileHandle handle, byte* buffer, int length, out int written, IntPtr overlapped);
}
