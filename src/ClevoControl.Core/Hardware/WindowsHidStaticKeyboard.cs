using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ClevoControl.Core.Hardware;

internal enum StaticKeyboardController
{
    Ite8291,
    Ite829x,
}

internal static class StaticKeyboardProtocol
{
    public const ushort VendorId = 0x048D;
    public const ushort Ite829xProductId = 0x8910;
    private static readonly ushort[] Ite8291Products = [0xCE00, 0x6004, 0x6006, 0x600A, 0x600B];

    public static StaticKeyboardController? Classify(HidInfo info)
    {
        if (info.Vendor != VendorId) return null;
        if (Ite8291Products.Contains(info.Product))
        {
            if (info.Product == 0xCE00 && info.Version == 0x0002) return null;
            return info.UsagePage == 0xFF03 && info.Usage == 0x01 && info.FeatureLength >= 9 && info.OutputLength >= 65
                ? StaticKeyboardController.Ite8291 : null;
        }
        return info.Product == Ite829xProductId && info.UsagePage == 0xFF89 && info.Usage == 0xCC && info.FeatureLength >= 6
            ? StaticKeyboardController.Ite829x : null;
    }

    public static byte Scale8291Brightness(byte level) => (byte)Math.Round(level * 50 / 255.0);
    public static byte Scale829xBrightness(byte level) => (byte)Math.Round(level * 10 / 255.0);

    public static byte[] Ite8291UserMode(byte brightness) => [0x08, 0x02, 0x33, 0, Math.Min(brightness, (byte)0x32), 0, 0, 0];
    public static byte[] Ite8291Off() => [0x08, 0x01, 0, 0, 0, 0, 0, 0];
    public static byte[] Ite8291AnnounceRow(int row) => [0x16, 0, checked((byte)row), 0, 0, 0, 0, 0];

    public static byte[] Ite8291Row(RgbColor color)
    {
        var report = new byte[65];
        for (var col = 0; col < 21; col++)
        {
            report[2 + col] = color.B;
            report[2 + 21 + col] = color.G;
            report[2 + 42 + col] = color.R;
        }
        return report;
    }

    public static byte[] Ite829xSetKey(int row, int column, RgbColor color) =>
        [0xCC, 0x01, (byte)(((row & 0x07) << 5) | (column & 0x1F)), color.R, color.G, color.B];

    public static byte[] Ite829xBrightness(byte level) => [0xCC, 0x09, Math.Min(Scale829xBrightness(level), (byte)10), 0x02, 0, 0];
}

internal sealed class WindowsHidStaticKeyboard : IDisposable
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareReadWrite = 3;
    private const uint OpenExisting = 3;
    private const uint FileFlagOverlapped = 0x40000000;
    private const int ErrorIoPending = 997;

    private readonly SafeFileHandle _handle;
    private readonly HidInfo _info;
    private readonly StaticKeyboardController _controller;
    private readonly object _gate = new();
    private RgbColor _color = RgbColor.White;
    private byte _brightness = 255;
    private bool _on = true;
    private bool _disposed;

    private WindowsHidStaticKeyboard(SafeFileHandle handle, HidInfo info, StaticKeyboardController controller)
    {
        _handle = handle;
        _info = info;
        _controller = controller;
    }

    public static WindowsHidStaticKeyboard? TryOpen()
    {
        if (!OperatingSystem.IsWindows()) return null;
        foreach (var path in WindowsHid.HidPaths())
        {
            if (!path.Contains("vid_048d", StringComparison.OrdinalIgnoreCase)) continue;
            HidInfo info;
            using (var query = WindowsHid.CreateFile(path, 0, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero))
            {
                if (query.IsInvalid || WindowsHid.ReadInfo(query) is not { } found) continue;
                info = found;
            }

            if (StaticKeyboardProtocol.Classify(info) is not { } controller) continue;
            var handle = WindowsHid.CreateFile(path, GenericRead | GenericWrite, FileShareReadWrite, IntPtr.Zero, OpenExisting,
                controller == StaticKeyboardController.Ite8291 ? FileFlagOverlapped : 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                handle.Dispose();
                Log.Warn($"Keyboard HID: found ITE {info.Product:X4}, but could not open it ({new Win32Exception(error).Message}). Using the Clevo EC.");
                return null;
            }

            Log.Info($"Keyboard HID: using {controller} ITE {info.Product:X4} at {path} for static lighting");
            return new WindowsHidStaticKeyboard(handle, info, controller);
        }
        return null;
    }

    public void SetColor(RgbColor color)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            _color = color;
            if (_on) ApplyColor();
        }
    }

    public void SetBrightness(byte brightness)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            _brightness = brightness;
            if (!_on) return;
            if (_controller == StaticKeyboardController.Ite8291) ApplyColor();
            else Feature(StaticKeyboardProtocol.Ite829xBrightness(brightness));
        }
    }

    public void SetPower(bool on)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            _on = on;
            if (_controller == StaticKeyboardController.Ite8291)
            {
                if (on) ApplyColor();
                else Feature(StaticKeyboardProtocol.Ite8291Off());
            }
            else if (on)
            {
                Feature(StaticKeyboardProtocol.Ite829xBrightness(_brightness));
                ApplyColor();
            }
            else Feature(StaticKeyboardProtocol.Ite829xBrightness(0));
        }
    }

    private void ApplyColor()
    {
        if (_controller == StaticKeyboardController.Ite8291)
        {
            Feature(StaticKeyboardProtocol.Ite8291UserMode(StaticKeyboardProtocol.Scale8291Brightness(_brightness)));
            var row = StaticKeyboardProtocol.Ite8291Row(_color);
            for (var index = 0; index < 6; index++)
            {
                Feature(StaticKeyboardProtocol.Ite8291AnnounceRow(index));
                Output(row);
            }
            return;
        }

        for (var row = 0; row < 6; row++)
            for (var column = 0; column < 20; column++)
                Feature(StaticKeyboardProtocol.Ite829xSetKey(row, column, _color));
    }

    private void Feature(byte[] report)
    {
        var buffer = new byte[_info.FeatureLength];
        var offset = _controller == StaticKeyboardController.Ite8291 ? 1 : 0;
        report.CopyTo(buffer, offset);
        if (!WindowsHid.HidD_SetFeature(_handle, buffer, buffer.Length))
            throw new IOException($"Keyboard HID feature report failed: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
    }

    private unsafe void Output(byte[] report)
    {
        var buffer = new byte[_info.OutputLength];
        report.CopyTo(buffer, 0);
        using var done = new ManualResetEvent(false);
        var overlapped = new NativeOverlapped { EventHandle = done.SafeWaitHandle.DangerousGetHandle() };
        fixed (byte* pointer = buffer)
        {
            if (!WriteFile(_handle, pointer, buffer.Length, out _, &overlapped))
            {
                var error = Marshal.GetLastWin32Error();
                if (error != ErrorIoPending) throw new IOException($"Keyboard HID write failed: {new Win32Exception(error).Message}");
                if (!done.WaitOne(500))
                {
                    CancelIoEx(_handle, &overlapped);
                    GetOverlappedResult(_handle, &overlapped, out _, true);
                    throw new IOException("Keyboard HID write timed out.");
                }
            }
            if (!GetOverlappedResult(_handle, &overlapped, out _, false))
                throw new IOException($"Keyboard HID write failed: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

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
    private static extern unsafe bool WriteFile(SafeFileHandle handle, byte* buffer, int length, out int written, NativeOverlapped* overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern unsafe bool GetOverlappedResult(SafeFileHandle handle, NativeOverlapped* overlapped, out int transferred, bool wait);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern unsafe bool CancelIoEx(SafeFileHandle handle, NativeOverlapped* overlapped);
}
