using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using CockpitOverlay.Native;

namespace CockpitOverlay.Widget;

public sealed record TaskbarTarget(
    string DeviceName,
    IntPtr TaskbarHwnd,
    bool IsPrimary,
    Win32.RECT MonitorRect,
    int DisplayIndex)
{
    public string DisplayLabel
    {
        get
        {
            var res = MonitorRect.Width > 0 && MonitorRect.Height > 0
                ? $" — {MonitorRect.Width}×{MonitorRect.Height}"
                : string.Empty;
            var tag = IsPrimary ? " (Primary)" : string.Empty;
            return $"Display {DisplayIndex}{tag}{res}";
        }
    }
}

/// <summary>
/// Discovers all Windows taskbars (primary Shell_TrayWnd and secondary Shell_SecondaryTrayWnd windows)
/// and maps each to its monitor device name and geometry.
/// </summary>
public static class TaskbarDiscovery
{
    public static IReadOnlyList<TaskbarTarget> GetTaskbars()
    {
        var raw = new List<(string DeviceName, IntPtr Hwnd, bool IsPrimary, Win32.RECT MonitorRect)>();
        var seenDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var primaryHwnd = Win32.FindWindow("Shell_TrayWnd", null);
        if (primaryHwnd != IntPtr.Zero && Win32.IsWindow(primaryHwnd))
        {
            var info = DescribeTaskbar(primaryHwnd, isPrimaryFallback: true);
            if (seenDevices.Add(info.DeviceName))
                raw.Add(info);
        }

        var secHwnd = IntPtr.Zero;
        while (true)
        {
            secHwnd = Win32.FindWindowEx(IntPtr.Zero, secHwnd, "Shell_SecondaryTrayWnd", null);
            if (secHwnd == IntPtr.Zero)
                break;
            if (!Win32.IsWindow(secHwnd))
                continue;

            var info = DescribeTaskbar(secHwnd, isPrimaryFallback: false);
            if (seenDevices.Add(info.DeviceName))
                raw.Add(info);
        }

        var sorted = raw
            .OrderByDescending(x => x.IsPrimary)
            .ThenBy(x => x.MonitorRect.Left)
            .ThenBy(x => x.MonitorRect.Top)
            .ThenBy(x => x.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var result = new List<TaskbarTarget>(sorted.Count);
        for (int i = 0; i < sorted.Count; i++)
        {
            var item = sorted[i];
            result.Add(new TaskbarTarget(
                item.DeviceName,
                item.Hwnd,
                item.IsPrimary,
                item.MonitorRect,
                i + 1));
        }

        return result;
    }

    private static (string DeviceName, IntPtr Hwnd, bool IsPrimary, Win32.RECT MonitorRect) DescribeTaskbar(
        IntPtr taskbarHwnd,
        bool isPrimaryFallback)
    {
        var hMonitor = Win32.MonitorFromWindow(taskbarHwnd, Win32.MONITOR_DEFAULTTONEAREST);
        if (hMonitor != IntPtr.Zero)
        {
            var mi = new Win32.MONITORINFOEX { cbSize = Marshal.SizeOf<Win32.MONITORINFOEX>() };
            if (Win32.GetMonitorInfoEx(hMonitor, ref mi))
            {
                var device = string.IsNullOrWhiteSpace(mi.szDevice)
                    ? (isPrimaryFallback ? "PRIMARY" : $"TASKBAR_{taskbarHwnd.ToInt64():X}")
                    : mi.szDevice.Trim();
                bool isPrimary = isPrimaryFallback || (mi.dwFlags & Win32.MONITORINFOF_PRIMARY) != 0;
                return (device, taskbarHwnd, isPrimary, mi.rcMonitor);
            }
        }

        Win32.GetWindowRect(taskbarHwnd, out var tbRect);
        var fallbackName = isPrimaryFallback ? "PRIMARY" : $"TASKBAR_{taskbarHwnd.ToInt64():X}";
        return (fallbackName, taskbarHwnd, isPrimaryFallback, tbRect);
    }
}
