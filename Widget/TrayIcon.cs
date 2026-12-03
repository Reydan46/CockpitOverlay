using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using CockpitOverlay.Core;
using CockpitOverlay.Native;

namespace CockpitOverlay.Widget;

/// <summary>
/// Win32 system tray icon and native popup menu host without WinForms/System.Drawing dependencies.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const string ClassName = "CockpitOverlayTrayHost";
    private const uint WM_TRAYICON = Win32.WM_APP + 1;
    private const uint TrayIconId = 1;

    private const uint CmdTokenUsage = 1001;
    private const uint CmdRefresh = 1002;
    private const uint CmdWidget = 1003;
    private const uint CmdPin = 1004;
    private const uint CmdContextBar = 1005;
    private const uint CmdColorLevels = 1006;
    private const uint CmdAutostart = 1007;
    private const uint CmdExit = 1008;
    private const uint CmdStyleClassic = 1009;
    private const uint CmdStyleBars = 1010;
    private const uint CmdShowIcon = 1011;
    private const uint CmdShowBarLabels = 1012;
    private const uint CmdDisplayBase = 2000;
    private const uint CmdFontBase = 3000;

    private static Win32.WndProc? proc;
    private static bool classRegistered;
    private static readonly Dictionary<IntPtr, TrayIcon> Instances = new();

    private readonly IntPtr hwnd;
    private readonly IntPtr hIcon;
    private readonly uint taskbarCreatedMsg;

    private string accountText = "Antigravity: —";
    private string quotaText = "Quotas: —";
    private string tooltipText;
    private bool refreshEnabled;
    private bool widgetOn;
    private bool pinned;
    private bool contextBar;
    private bool colorLevels;
    private bool autostart;
    private string widgetStyle = OverlayConfig.WidgetStyleClassic;
    private bool showIcon;
    private bool showBarLabels = true;
    private string? widgetFont;
    private List<(string DeviceName, string Label, bool Enabled)> displays = new();
    private bool disposed;

    public bool IsMenuOpen { get; private set; }

    public event Action? TogglePopup;
    public event Action? OpenTokenUsage;
    public event Action? ForceRefresh;
    public event Action? ToggleWidget;
    public event Action<string, bool>? DisplayToggled;
    public event Action? TogglePin;
    public event Action? ToggleContextBar;
    public event Action? ToggleColorLevels;
    public event Action<string>? WidgetStyleSelected;
    public event Action? ToggleShowIcon;
    public event Action? ToggleShowBarLabels;
    public event Action<string?>? WidgetFontSelected;
    public event Action? ToggleAutostart;
    public event Action? Exit;
    public event Action? MenuOpened;
    public event Action? MenuClosed;

    public TrayIcon()
    {
        tooltipText = TruncateTooltip($"CockpitOverlay v{AppVersion.DisplayVersion}");
        taskbarCreatedMsg = Win32.RegisterWindowMessage("TaskbarCreated");

        EnsureClassRegistered();
        hwnd = Win32.CreateWindowEx(
            0,
            ClassName,
            string.Empty,
            0,
            0, 0, 0, 0,
            IntPtr.Zero,
            IntPtr.Zero,
            Win32.GetModuleHandle(null),
            IntPtr.Zero);

        hIcon = LoadAppIconHandle();

        if (hwnd != IntPtr.Zero)
        {
            Instances[hwnd] = this;
            AddOrUpdateTrayIcon(add: true);
        }
    }

    public void UpdateDisplays(IReadOnlyList<TaskbarTarget> taskbars, Func<TaskbarTarget, bool> isEnabled)
    {
        var updated = new List<(string DeviceName, string Label, bool Enabled)>(taskbars.Count);
        foreach (var tb in taskbars)
        {
            updated.Add((tb.DeviceName, EscapeMenuText(tb.DisplayLabel), isEnabled(tb)));
        }
        displays = updated;
    }

    public void UpdateState(
        OverlaySnapshot snapshot,
        bool isRefreshing,
        bool widgetOn,
        bool pinned,
        bool contextBar,
        bool colorLevels,
        bool autostart,
        string widgetStyle,
        bool showIcon,
        bool showBarLabels,
        string? widgetFont)
    {
        this.widgetOn = widgetOn;
        this.pinned = pinned;
        this.contextBar = contextBar;
        this.colorLevels = colorLevels;
        this.autostart = autostart;
        this.widgetStyle = OverlayConfig.NormalizeWidgetStyle(widgetStyle);
        this.showIcon = showIcon;
        this.showBarLabels = showBarLabels;
        this.widgetFont = string.IsNullOrWhiteSpace(widgetFont) ? null : widgetFont.Trim();
        refreshEnabled = snapshot.State == ConnectionState.Connected && !isRefreshing;

        string nextTooltip;
        if (snapshot.State != ConnectionState.Connected)
        {
            accountText = "Antigravity: offline";
            quotaText = EscapeMenuText(snapshot.StatusMessage ?? "Waiting for Cockpit Tools");
            nextTooltip = TruncateTooltip($"CockpitOverlay v{AppVersion.DisplayVersion} — {snapshot.StatusMessage ?? "offline"}");
        }
        else if (snapshot.ActiveAccount is { } active)
        {
            var tier = string.IsNullOrWhiteSpace(active.SubscriptionTier) ? "" : $" [{active.SubscriptionTier}]";
            accountText = EscapeMenuText($"{active.Email}{tier}");

            var now = DateTimeOffset.UtcNow;
            var s5 = active.FiveHour is { } fh
                ? $"5h: {fh.Percentage}% ({ResetTimeFormatter.FormatCompact(fh.ResetAt, now)})"
                : "5h: —";
            var sW = active.Weekly is { } wk
                ? $"Week: {wk.Percentage}% ({ResetTimeFormatter.FormatCompact(wk.ResetAt, now)})"
                : "Week: —";

            quotaText = EscapeMenuText($"{s5}  •  {sW}");
            nextTooltip = TruncateTooltip($"{active.Email}\n{s5} | {sW}");
        }
        else
        {
            accountText = "Antigravity: no accounts";
            quotaText = "Quotas: —";
            nextTooltip = "CockpitOverlay — no accounts";
        }

        if (!string.Equals(tooltipText, nextTooltip, StringComparison.Ordinal))
        {
            tooltipText = nextTooltip;
            if (!disposed && hwnd != IntPtr.Zero)
                UpdateTooltip();
        }
    }

    public void ShowMenu()
    {
        if (disposed || IsMenuOpen || hwnd == IntPtr.Zero)
            return;

        IsMenuOpen = true;
        uint cmd = 0;
        List<(string DeviceName, string Label, bool Enabled)> displaySnapshot;
        var fontOptions = new List<string?>();
        IntPtr hMenu = IntPtr.Zero;
        IntPtr hDisplays = IntPtr.Zero;
        IntPtr hStyle = IntPtr.Zero;
        IntPtr hFont = IntPtr.Zero;
        bool displaysAttached = false;
        bool styleAttached = false;
        bool fontAttached = false;

        try
        {
            MenuOpened?.Invoke();
            displaySnapshot = displays.ToList();

            hMenu = Win32.CreatePopupMenu();
            hDisplays = Win32.CreatePopupMenu();
            hStyle = Win32.CreatePopupMenu();
            hFont = Win32.CreatePopupMenu();
            if (hMenu == IntPtr.Zero || hDisplays == IntPtr.Zero || hStyle == IntPtr.Zero || hFont == IntPtr.Zero)
                return;

            Win32.AppendMenu(hMenu, Win32.MF_STRING | Win32.MF_GRAYED, 0, $"CockpitOverlay v{AppVersion.DisplayVersion}");
            Win32.AppendMenu(hMenu, Win32.MF_STRING | Win32.MF_GRAYED, 0, accountText);
            Win32.AppendMenu(hMenu, Win32.MF_STRING | Win32.MF_GRAYED, 0, quotaText);
            Win32.AppendMenu(hMenu, Win32.MF_SEPARATOR, 0, null);

            Win32.AppendMenu(hMenu, Win32.MF_STRING, CmdTokenUsage, "Token usage…");
            Win32.AppendMenu(
                hMenu,
                Win32.MF_STRING | (refreshEnabled ? 0u : Win32.MF_GRAYED),
                CmdRefresh,
                "Refresh quotas");
            Win32.AppendMenu(
                hMenu,
                Win32.MF_STRING | (widgetOn ? Win32.MF_CHECKED : 0u),
                CmdWidget,
                "Taskbar widget");

            if (displaySnapshot.Count == 0)
            {
                Win32.AppendMenu(hDisplays, Win32.MF_STRING | Win32.MF_GRAYED, 0, "No taskbars found");
            }
            else
            {
                for (int i = 0; i < displaySnapshot.Count; i++)
                {
                    var d = displaySnapshot[i];
                    uint flags = Win32.MF_STRING | (d.Enabled ? Win32.MF_CHECKED : 0u);
                    Win32.AppendMenu(hDisplays, flags, CmdDisplayBase + (uint)i, d.Label);
                }
            }

            if (Win32.AppendMenu(hMenu, Win32.MF_POPUP, (nuint)(nint)hDisplays, "Displays"))
                displaysAttached = true;

            Win32.AppendMenu(
                hMenu,
                Win32.MF_STRING | (pinned ? Win32.MF_CHECKED : 0u) | (widgetOn ? 0u : Win32.MF_GRAYED),
                CmdPin,
                "Pin position");
            Win32.AppendMenu(
                hMenu,
                Win32.MF_STRING | (contextBar ? Win32.MF_CHECKED : 0u),
                CmdContextBar,
                "Context bar");
            Win32.AppendMenu(
                hMenu,
                Win32.MF_STRING | (colorLevels ? Win32.MF_CHECKED : 0u),
                CmdColorLevels,
                "Color levels");

            bool isBars = string.Equals(widgetStyle, OverlayConfig.WidgetStyleBars, StringComparison.Ordinal);
            Win32.AppendMenu(
                hStyle,
                Win32.MF_STRING | (!isBars ? Win32.MF_CHECKED : 0u),
                CmdStyleClassic,
                "Classic (numbers)");
            Win32.AppendMenu(
                hStyle,
                Win32.MF_STRING | (isBars ? Win32.MF_CHECKED : 0u),
                CmdStyleBars,
                "Bars (progress)");
            if (Win32.AppendMenu(hMenu, Win32.MF_POPUP, (nuint)(nint)hStyle, "Widget style"))
                styleAttached = true;

            Win32.AppendMenu(
                hMenu,
                Win32.MF_STRING | (showIcon ? Win32.MF_CHECKED : 0u),
                CmdShowIcon,
                "Show icon");
            Win32.AppendMenu(
                hMenu,
                Win32.MF_STRING | (showBarLabels ? Win32.MF_CHECKED : 0u) | (isBars ? 0u : Win32.MF_GRAYED),
                CmdShowBarLabels,
                "Show bar labels (5h/7d)");

            fontOptions.Add(null);
            Win32.AppendMenu(
                hFont,
                Win32.MF_STRING | (widgetFont is null ? Win32.MF_CHECKED : 0u),
                CmdFontBase,
                "System default (Segoe UI)");

            bool matchedPreset = false;
            foreach (var preset in OverlayConfig.WidgetFontPresets)
            {
                bool isCurrent = widgetFont is not null &&
                    string.Equals(widgetFont, preset, StringComparison.OrdinalIgnoreCase);
                if (isCurrent)
                    matchedPreset = true;

                uint fontCmd = CmdFontBase + (uint)fontOptions.Count;
                fontOptions.Add(preset);
                Win32.AppendMenu(
                    hFont,
                    Win32.MF_STRING | (isCurrent ? Win32.MF_CHECKED : 0u),
                    fontCmd,
                    EscapeMenuText(preset));
            }

            if (widgetFont is not null && !matchedPreset)
            {
                uint customCmd = CmdFontBase + (uint)fontOptions.Count;
                fontOptions.Add(widgetFont);
                Win32.AppendMenu(
                    hFont,
                    Win32.MF_STRING | Win32.MF_CHECKED,
                    customCmd,
                    EscapeMenuText(widgetFont));
            }

            if (Win32.AppendMenu(hMenu, Win32.MF_POPUP, (nuint)(nint)hFont, "Widget font"))
                fontAttached = true;

            Win32.AppendMenu(
                hMenu,
                Win32.MF_STRING | (autostart ? Win32.MF_CHECKED : 0u),
                CmdAutostart,
                "Start with Windows");

            Win32.AppendMenu(hMenu, Win32.MF_SEPARATOR, 0, null);
            Win32.AppendMenu(hMenu, Win32.MF_STRING, CmdExit, "Exit");

            Win32.SetForegroundWindow(hwnd);
            Win32.GetCursorPos(out var pt);
            cmd = Win32.TrackPopupMenuEx(
                hMenu,
                Win32.TPM_RETURNCMD | Win32.TPM_RIGHTBUTTON | Win32.TPM_NONOTIFY,
                pt.X,
                pt.Y,
                hwnd,
                IntPtr.Zero);
            Win32.PostMessage(hwnd, Win32.WM_NULL, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            if (!displaysAttached && hDisplays != IntPtr.Zero)
                Win32.DestroyMenu(hDisplays);
            if (!styleAttached && hStyle != IntPtr.Zero)
                Win32.DestroyMenu(hStyle);
            if (!fontAttached && hFont != IntPtr.Zero)
                Win32.DestroyMenu(hFont);
            if (hMenu != IntPtr.Zero)
                Win32.DestroyMenu(hMenu);

            IsMenuOpen = false;
            MenuClosed?.Invoke();
        }

        if (cmd == 0 || disposed)
            return;

        switch (cmd)
        {
            case CmdTokenUsage:
                OpenTokenUsage?.Invoke();
                break;
            case CmdRefresh:
                ForceRefresh?.Invoke();
                break;
            case CmdWidget:
                ToggleWidget?.Invoke();
                break;
            case CmdPin:
                TogglePin?.Invoke();
                break;
            case CmdContextBar:
                ToggleContextBar?.Invoke();
                break;
            case CmdColorLevels:
                ToggleColorLevels?.Invoke();
                break;
            case CmdStyleClassic:
                WidgetStyleSelected?.Invoke(OverlayConfig.WidgetStyleClassic);
                break;
            case CmdStyleBars:
                WidgetStyleSelected?.Invoke(OverlayConfig.WidgetStyleBars);
                break;
            case CmdShowIcon:
                ToggleShowIcon?.Invoke();
                break;
            case CmdShowBarLabels:
                ToggleShowBarLabels?.Invoke();
                break;
            case CmdAutostart:
                ToggleAutostart?.Invoke();
                break;
            case CmdExit:
                Exit?.Invoke();
                break;
            default:
                if (cmd >= CmdFontBase)
                {
                    int idx = (int)(cmd - CmdFontBase);
                    if ((uint)idx < (uint)fontOptions.Count)
                        WidgetFontSelected?.Invoke(fontOptions[idx]);
                }
                else if (cmd >= CmdDisplayBase)
                {
                    int idx = (int)(cmd - CmdDisplayBase);
                    if ((uint)idx < (uint)displaySnapshot.Count)
                    {
                        var selected = displaySnapshot[idx];
                        DisplayToggled?.Invoke(selected.DeviceName, !selected.Enabled);
                    }
                }
                break;
        }
    }

    internal static string TruncateTooltip(string text) =>
        text.Length > 127 ? text[..127] : text;

    internal static string EscapeMenuText(string text) =>
        text.Replace("&", "&&");

    internal static IntPtr CreateIconFromIcoBytes(ReadOnlySpan<byte> icoBytes, int desiredWidth, int desiredHeight)
    {
        if (icoBytes.Length < 6)
            return IntPtr.Zero;

        ushort reserved = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.Slice(0, 2));
        ushort type = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.Slice(2, 2));
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.Slice(4, 2));

        if (reserved != 0 || type != 1 || count == 0)
            return IntPtr.Zero;

        int directoryEnd = 6 + count * 16;
        if (icoBytes.Length < directoryEnd)
            return IntPtr.Zero;

        int bestExactIdx = -1;
        ushort bestExactBpp = 0;

        int bestLargerIdx = -1;
        int bestLargerSize = int.MaxValue;
        ushort bestLargerBpp = 0;

        int bestFallbackIdx = -1;
        int bestFallbackSize = -1;
        ushort bestFallbackBpp = 0;

        for (int i = 0; i < count; i++)
        {
            var entry = icoBytes.Slice(6 + i * 16, 16);
            int w = entry[0] == 0 ? 256 : entry[0];
            int h = entry[1] == 0 ? 256 : entry[1];
            ushort bpp = BinaryPrimitives.ReadUInt16LittleEndian(entry.Slice(6, 2));
            uint bytesInRes = BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(8, 4));
            uint imageOffset = BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(12, 4));

            if (bytesInRes == 0 || (ulong)imageOffset + bytesInRes > (ulong)icoBytes.Length)
                continue;

            if (w == desiredWidth && h == desiredHeight)
            {
                if (bestExactIdx < 0 || bpp > bestExactBpp)
                {
                    bestExactIdx = i;
                    bestExactBpp = bpp;
                }
                continue;
            }

            int size = Math.Max(w, h);
            if (w >= desiredWidth && h >= desiredHeight)
            {
                if (size < bestLargerSize || (size == bestLargerSize && bpp > bestLargerBpp))
                {
                    bestLargerIdx = i;
                    bestLargerSize = size;
                    bestLargerBpp = bpp;
                }
            }
            else if (size > bestFallbackSize || (size == bestFallbackSize && bpp > bestFallbackBpp))
            {
                bestFallbackIdx = i;
                bestFallbackSize = size;
                bestFallbackBpp = bpp;
            }
        }

        int chosen = bestExactIdx >= 0
            ? bestExactIdx
            : (bestLargerIdx >= 0 ? bestLargerIdx : bestFallbackIdx);
        if (chosen < 0)
            return IntPtr.Zero;

        var chosenEntry = icoBytes.Slice(6 + chosen * 16, 16);
        uint resSize = BinaryPrimitives.ReadUInt32LittleEndian(chosenEntry.Slice(8, 4));
        uint resOffset = BinaryPrimitives.ReadUInt32LittleEndian(chosenEntry.Slice(12, 4));

        var slice = icoBytes.Slice((int)resOffset, (int)resSize).ToArray();
        return Win32.CreateIconFromResourceEx(
            slice,
            resSize,
            true,
            0x00030000,
            desiredWidth,
            desiredHeight,
            Win32.LR_DEFAULTCOLOR);
    }

    private static IntPtr LoadAppIconHandle()
    {
        int cx = Win32.GetSystemMetrics(Win32.SM_CXSMICON);
        int cy = Win32.GetSystemMetrics(Win32.SM_CYSMICON);
        if (cx <= 0) cx = 16;
        if (cy <= 0) cy = 16;

        try
        {
            var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (res?.Stream is { } stream)
            {
                using (stream)
                using (var ms = new MemoryStream())
                {
                    stream.CopyTo(ms);
                    var hResIcon = CreateIconFromIcoBytes(ms.ToArray(), cx, cy);
                    if (hResIcon != IntPtr.Zero)
                        return hResIcon;
                }
            }
        }
        catch { }

        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe))
            {
                if (Win32.ExtractIconEx(exe, 0, IntPtr.Zero, out var hSmall, 1) > 0 && hSmall != IntPtr.Zero)
                    return hSmall;
            }
        }
        catch { }

        var hDefault = Win32.LoadIcon(IntPtr.Zero, new IntPtr(Win32.IDI_APPLICATION));
        return hDefault != IntPtr.Zero ? Win32.CopyIcon(hDefault) : IntPtr.Zero;
    }

    private void AddOrUpdateTrayIcon(bool add)
    {
        if (disposed || hwnd == IntPtr.Zero)
            return;

        var nid = CreateNotifyIconData(
            Win32.NIF_MESSAGE | Win32.NIF_ICON | Win32.NIF_TIP,
            hIcon,
            tooltipText);
        if (!Win32.Shell_NotifyIcon(add ? Win32.NIM_ADD : Win32.NIM_MODIFY, ref nid) && add)
            Win32.Shell_NotifyIcon(Win32.NIM_MODIFY, ref nid);
    }

    private void UpdateTooltip()
    {
        var nid = CreateNotifyIconData(Win32.NIF_TIP, IntPtr.Zero, tooltipText);
        Win32.Shell_NotifyIcon(Win32.NIM_MODIFY, ref nid);
    }

    private Win32.NOTIFYICONDATA CreateNotifyIconData(uint flags, IntPtr iconHandle, string tip) => new()
    {
        cbSize = Marshal.SizeOf<Win32.NOTIFYICONDATA>(),
        hWnd = hwnd,
        uID = TrayIconId,
        uFlags = flags,
        uCallbackMessage = WM_TRAYICON,
        hIcon = iconHandle,
        szTip = tip,
        szInfo = string.Empty,
        szInfoTitle = string.Empty,
    };

    private static void EnsureClassRegistered()
    {
        if (classRegistered)
            return;

        proc ??= WndProcImpl;
        var wc = new Win32.WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<Win32.WNDCLASSEX>(),
            lpfnWndProc = proc,
            hInstance = Win32.GetModuleHandle(null),
            lpszClassName = ClassName,
        };
        Win32.RegisterClassEx(ref wc);
        classRegistered = true;
    }

    private static IntPtr WndProcImpl(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        if (Instances.TryGetValue(h, out var instance))
        {
            if (msg == WM_TRAYICON)
            {
                uint mouseMsg = unchecked((uint)(l.ToInt64() & 0xFFFF));
                if (mouseMsg == Win32.WM_LBUTTONUP)
                    instance.TogglePopup?.Invoke();
                else if (mouseMsg == Win32.WM_RBUTTONUP)
                    instance.ShowMenu();
                return IntPtr.Zero;
            }

            if (instance.taskbarCreatedMsg != 0 && msg == instance.taskbarCreatedMsg)
            {
                instance.AddOrUpdateTrayIcon(add: true);
                return IntPtr.Zero;
            }
        }

        return Win32.DefWindowProc(h, msg, w, l);
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;

        if (hwnd != IntPtr.Zero)
        {
            var nid = CreateNotifyIconData(0, IntPtr.Zero, string.Empty);
            Win32.Shell_NotifyIcon(Win32.NIM_DELETE, ref nid);

            Instances.Remove(hwnd);
            Win32.DestroyWindow(hwnd);
        }

        if (hIcon != IntPtr.Zero)
            Win32.DestroyIcon(hIcon);
    }
}
