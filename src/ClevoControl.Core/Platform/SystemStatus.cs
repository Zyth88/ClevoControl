using ClevoControl.Core.Native;

namespace ClevoControl.Core.Platform;

/// <summary>Windows power source, CPU time, memory and idle time.</summary>
public static class SystemStatus
{
    /// <summary>Whether Windows reports AC power connected.</summary>
    public static bool IsOnAc() =>
        !Win32.GetSystemPowerStatus(out var status) || status.ACLineStatus == 1;

    /// <summary>Cumulative (idle, total) CPU time in arbitrary but consistent units.</summary>
    public static (ulong Idle, ulong Total)? CpuTimes()
    {
        if (!Win32.GetSystemTimes(out var idle, out var kernel, out var user)) return null;
        return (idle.Value, kernel.Value + user.Value); // kernel includes idle
    }

    public static (double Percent, double TotalGb) Memory()
    {
        var m = new Win32.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Win32.MEMORYSTATUSEX>() };
        return Win32.GlobalMemoryStatusEx(ref m) ? (m.dwMemoryLoad, m.ullTotalPhys / 1024d / 1024 / 1024) : (0, 0);
    }

    /// <summary>Time since the last keyboard/mouse input. Zero where unknown.</summary>
    public static TimeSpan IdleTime()
    {
        var info = new Win32.LASTINPUTINFO { cbSize = 8 };
        if (!Win32.GetLastInputInfo(ref info)) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime));
    }
}
