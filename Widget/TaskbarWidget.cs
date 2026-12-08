using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CockpitOverlay.Core;
using CockpitOverlay.Native;
using Microsoft.Win32;

namespace CockpitOverlay.Widget;

/// <summary>
/// Two-column taskbar overlay hosted inside Shell_TrayWnd or Shell_SecondaryTrayWnd (with topmost fallback)
/// showing 5h &amp; Week quotas. Supports multiple simultaneous instances across monitors.
/// </summary>
public sealed class TaskbarWidget : IDisposable
{
    private const string ClassName = "CockpitOverlayTaskbarWidget";
    private static Win32.WndProc? proc;
    private static bool classRegistered;
    private static readonly Dictionary<IntPtr, TaskbarWidget> Instances = new();

    private IntPtr hwnd;
    private IntPtr taskbar;
    private bool child;
    private OverlaySnapshot? snapshot;
    private ActiveSessionContext? sessionContext;
    private bool hover;
    private bool pressed;
    private int pressX;
    private int pressOffset;
    private int lastW;
    private int trayLeft;
    private int barLeft;
    private int barRight;

    private RenderStateKey? lastRenderState;
    private int lastContentW;
    private int lastRenderedX = int.MinValue;
    private int lastRenderedY = int.MinValue;
    private int lastRenderedW;
    private int lastRenderedH;

    private static readonly object ThemeSync = new();
    private static bool? cachedLightTaskbar;
    private static bool themeWatcherSubscribed;

    private readonly DispatcherTimer attachTimer;

    public string DeviceName { get; }
    public bool IsPrimary { get; private set; }
    public bool Dragging { get; private set; }
    public bool Pinned { get; set; }
    public bool FixedPosition { get; set; }
    public bool ColorLevels { get; set; } = true;
    public bool ShowContextBar { get; set; } = true;
    public string WidgetStyle { get; set; } = OverlayConfig.WidgetStyleClassic;
    public bool ShowIcon { get; set; } = false;
    public bool ShowBarLabels { get; set; } = true;
    public bool ShowBarPercent { get; set; } = false;
    public string BarTimeAlign { get; set; } = OverlayConfig.BarTimeAlignLeft;
    public string? WidgetFont { get; set; } = null;
    public double FontScale { get; set; } = OverlayConfig.DefaultWidgetFontScale;
    public int PaddingX { get; set; } = OverlayConfig.DefaultWidgetPaddingX;
    public int ElementGap { get; set; } = OverlayConfig.DefaultWidgetGap;
    public int BarWidth { get; set; } = OverlayConfig.DefaultWidgetBarWidth;
    public double BarHeight { get; set; } = OverlayConfig.DefaultWidgetBarHeight;
    public int IconSize { get; set; } = OverlayConfig.DefaultWidgetIconSize;
    public int Offset { get; set; }
    public Win32.RECT ScreenRect { get; private set; }
    public double CurrentScale => Scale;

    public event Action? Moved;
    public event Action? Clicked;
    public event Action? RightMouseDown;
    public event Action? RightClicked;
    public event Action? HoverEntered;
    public event Action? HoverLeft;

    public TaskbarWidget(TaskbarTarget target)
    {
        DeviceName = target.DeviceName;
        IsPrimary = target.IsPrimary;
        taskbar = target.TaskbarHwnd;

        EnsureClassRegistered();
        Attach();

        attachTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        attachTimer.Tick += (_, _) =>
        {
            if (taskbar == IntPtr.Zero || !Win32.IsWindow(taskbar) || hwnd == IntPtr.Zero || !Win32.IsWindow(hwnd))
            {
                var found = TaskbarDiscovery.GetTaskbars()
                    .FirstOrDefault(t => string.Equals(t.DeviceName, DeviceName, StringComparison.OrdinalIgnoreCase));
                if (found is not null)
                {
                    taskbar = found.TaskbarHwnd;
                    IsPrimary = found.IsPrimary;
                    Attach();
                }
            }
            Render();
        };
        attachTimer.Start();
    }

    private static void EnsureClassRegistered()
    {
        if (classRegistered) return;
        proc ??= WndProcImpl;
        var wc = new Win32.WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<Win32.WNDCLASSEX>(),
            lpfnWndProc = proc,
            hInstance = Win32.GetModuleHandle(null),
            lpszClassName = ClassName,
            hCursor = Win32.LoadCursor(IntPtr.Zero, Win32.IDC_HAND),
        };
        Win32.RegisterClassEx(ref wc);
        classRegistered = true;
    }

    public void UpdateTarget(TaskbarTarget target)
    {
        IsPrimary = target.IsPrimary;
        if (taskbar != target.TaskbarHwnd || !Win32.IsWindow(taskbar) || hwnd == IntPtr.Zero || !Win32.IsWindow(hwnd))
        {
            taskbar = target.TaskbarHwnd;
            Attach();
        }
        else
        {
            Render();
        }
    }

    public bool Visible
    {
        get => hwnd != IntPtr.Zero && Win32.IsWindowVisible(hwnd);
        set
        {
            if (hwnd != IntPtr.Zero)
                Win32.ShowWindow(hwnd, value ? Win32.SW_SHOWNA : Win32.SW_HIDE);
        }
    }

    public void Update(OverlaySnapshot next, ActiveSessionContext? context = null)
    {
        snapshot = next;
        sessionContext = context;
        Render();
    }

    private double Scale => taskbar != IntPtr.Zero && Win32.IsWindow(taskbar)
        ? Win32.GetDpiForWindow(taskbar) / 96.0
        : 1.0;

    private void Attach()
    {
        if (hwnd != IntPtr.Zero)
        {
            Instances.Remove(hwnd);
            Win32.DestroyWindow(hwnd);
            hwnd = IntPtr.Zero;
        }

        if (taskbar == IntPtr.Zero || !Win32.IsWindow(taskbar))
        {
            if (IsPrimary)
                taskbar = Win32.FindWindow("Shell_TrayWnd", null);
            else
                return;
        }

        hwnd = Win32.CreateWindowEx(
            Win32.WS_EX_LAYERED | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE,
            ClassName,
            "CockpitOverlay",
            Win32.WS_POPUP,
            0, 0, 10, 10,
            IntPtr.Zero, IntPtr.Zero, Win32.GetModuleHandle(null), IntPtr.Zero);

        if (hwnd == IntPtr.Zero)
            return;

        Instances[hwnd] = this;

        child = false;
        if (taskbar != IntPtr.Zero)
        {
            var style = (int)Win32.GetWindowLongPtr(hwnd, Win32.GWL_STYLE);
            Win32.SetWindowLongPtr(
                hwnd,
                Win32.GWL_STYLE,
                (IntPtr)((style & ~Win32.WS_POPUP) | Win32.WS_CHILD | Win32.WS_CLIPSIBLINGS));
            child = Win32.SetParent(hwnd, taskbar) != IntPtr.Zero;
            if (!child)
            {
                Win32.SetWindowLongPtr(hwnd, Win32.GWL_STYLE, (IntPtr)style);
                var ex = (int)Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE);
                Win32.SetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE, (IntPtr)(ex | Win32.WS_EX_TOPMOST));
            }
        }

        lastRenderState = null;
        lastContentW = 0;
        lastRenderedX = int.MinValue;
        lastRenderedY = int.MinValue;
        lastRenderedW = 0;
        lastRenderedH = 0;

        Render();
        Win32.ShowWindow(hwnd, Win32.SW_SHOWNA);
    }

    private (int X, int Y, int W, int H) Bounds(int w)
    {
        double s = Scale;
        if (taskbar == IntPtr.Zero || !Win32.GetWindowRect(taskbar, out var tb))
            return (0, 0, w, (int)(40 * s));

        int h = Math.Min(tb.Height, (int)(48 * s));
        int right;
        if (IsPrimary)
        {
            var tray = Win32.FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            right = tray != IntPtr.Zero && Win32.GetWindowRect(tray, out var tr)
                ? tr.Left
                : tb.Right - (int)(300 * s);
        }
        else
        {
            var clock = Win32.FindWindowEx(taskbar, IntPtr.Zero, "ClockButton", null);
            right = clock != IntPtr.Zero && Win32.GetWindowRect(clock, out var cr) && cr.Left > tb.Left && cr.Left < tb.Right
                ? cr.Left
                : tb.Right - (int)(84 * s);
        }

        trayLeft = right;
        barLeft = tb.Left;
        barRight = tb.Right;

        int x = ComputeWidgetX(tb.Left, tb.Right, right, w, Offset, s, FixedPosition);
        int y = tb.Top + (tb.Height - h) / 2;
        return (x, y, w, h);
    }

    public int ConvertOffsetForMode(bool toFixed)
    {
        if (barRight == 0 && trayLeft == 0 && lastContentW > 0)
            _ = Bounds(lastContentW);
        return ConvertOffsetForAnchorMode(Offset, barRight, trayLeft, Scale, toFixed);
    }

    public int ComputeCenteredOffset()
    {
        int w = Math.Max(lastW, lastContentW);
        if (barRight == 0 && barLeft == 0 && w > 0)
            _ = Bounds(w);
        return ComputeCenteredOffset(barLeft, barRight, trayLeft, w, Scale, FixedPosition);
    }

    internal static int ComputeCenteredOffset(
        int barLeft,
        int barRight,
        int trayLeft,
        int contentW,
        double scale,
        bool fixedPosition)
    {
        double safeScale = scale > 0 && double.IsFinite(scale) ? scale : 1.0;
        int centerX = (int)Math.Round((barLeft + (double)barRight - contentW) / 2.0);
        int anchorRight = fixedPosition ? barRight : trayLeft;
        int rawOffset = (int)Math.Round((anchorRight - contentW - centerX) / safeScale);
        var (minOff, maxOff) = DragOffsetBounds(barLeft, barRight, trayLeft, contentW, safeScale, fixedPosition);
        return Math.Clamp(rawOffset, minOff, maxOff);
    }

    internal static int ComputeWidgetX(
        int barLeft,
        int barRight,
        int trayLeft,
        int contentW,
        int offsetDip,
        double scale,
        bool fixedPosition)
    {
        double safeScale = scale > 0 && double.IsFinite(scale) ? scale : 1.0;
        int offsetPx = (int)Math.Round(Math.Max(0, offsetDip) * safeScale);
        int maxX = Math.Max(barLeft, trayLeft - contentW);
        int anchorRight = fixedPosition ? barRight : trayLeft;
        int desiredX = anchorRight - contentW - offsetPx;
        return Math.Clamp(desiredX, barLeft, maxX);
    }

    internal static int ConvertOffsetForAnchorMode(
        int offsetDip,
        int barRight,
        int trayLeft,
        double scale,
        bool toFixed)
    {
        double safeScale = scale > 0 && double.IsFinite(scale) ? scale : 1.0;
        int trayWidthDip = (int)Math.Round(Math.Max(0, barRight - trayLeft) / safeScale);
        if (toFixed)
            return Math.Max(0, offsetDip) + trayWidthDip;
        return Math.Max(0, Math.Max(0, offsetDip) - trayWidthDip);
    }

    internal static (int MinOffset, int MaxOffset) DragOffsetBounds(
        int barLeft,
        int barRight,
        int trayLeft,
        int widgetW,
        double scale,
        bool fixedPosition)
    {
        double safeScale = scale > 0 && double.IsFinite(scale) ? scale : 1.0;
        if (fixedPosition)
        {
            int minOff = (int)Math.Round(Math.Max(0, barRight - trayLeft) / safeScale);
            int maxOff = Math.Max(minOff, (int)Math.Round(Math.Max(0, barRight - widgetW - barLeft) / safeScale));
            return (minOff, maxOff);
        }

        int maxRel = Math.Max(0, (int)Math.Round(Math.Max(0, trayLeft - widgetW - barLeft) / safeScale));
        return (0, maxRel);
    }

    private void Press()
    {
        Win32.GetCursorPos(out var p);
        pressX = p.X;
        pressOffset = Offset;
        pressed = true;
    }

    private void Drag()
    {
        Win32.GetCursorPos(out var p);
        int dx = p.X - pressX;
        if (!Dragging)
        {
            if (Pinned || Math.Abs(dx) < Win32.GetSystemMetrics(Win32.SM_CXDRAG))
                return;
            Dragging = true;
            Win32.SetCapture(hwnd);
            if (hover)
            {
                hover = false;
                HoverLeft?.Invoke();
            }
        }

        Win32.SetCursor(Win32.LoadCursor(IntPtr.Zero, Win32.IDC_SIZEWE));
        double s = Scale;
        var (minOff, maxOff) = DragOffsetBounds(barLeft, barRight, trayLeft, lastW, s, FixedPosition);
        double safeScale = s > 0 && double.IsFinite(s) ? s : 1.0;
        Offset = Math.Clamp((int)Math.Round(pressOffset - dx / safeScale), minOff, maxOff);
        Render();
    }

    private void Release(bool click)
    {
        bool moved = Dragging;
        pressed = false;
        Dragging = false;
        if (Win32.GetCapture() == hwnd)
            Win32.ReleaseCapture();

        bool stillInside = Win32.GetCursorPos(out var pt) && ScreenRect.Contains(pt.X, pt.Y);
        hover = stillInside;
        if (stillInside && hwnd != IntPtr.Zero)
        {
            var tme = new Win32.TRACKMOUSEEVENT
            {
                cbSize = Marshal.SizeOf<Win32.TRACKMOUSEEVENT>(),
                dwFlags = 2, // TME_LEAVE
                hwndTrack = hwnd,
            };
            Win32.TrackMouseEvent(ref tme);
        }

        Render();
        if (moved)
            Moved?.Invoke();
        else if (click)
            Clicked?.Invoke();
    }

    private static Color PercentColor(int? percentage, bool colorLevels, bool light, Color fg, Color muted)
    {
        if (percentage is null)
            return muted;

        if (!colorLevels)
            return fg;

        return percentage.Value switch
        {
            >= 50 => fg,
            >= 20 => light ? Color.FromRgb(0xB4, 0x53, 0x09) : Color.FromRgb(0xFD, 0xE0, 0x47),
            _ => light ? Color.FromRgb(0xDC, 0x26, 0x26) : Color.FromRgb(0xFB, 0x71, 0x85),
        };
    }

    internal enum RenderAction
    {
        Skip,
        MoveOnly,
        FullRender,
    }

    internal readonly record struct RenderStateKey(
        int ScaleMilli,
        bool Light,
        bool Hover,
        bool ColorLevels,
        string WidgetStyle,
        bool ShowIcon,
        bool ShowBarLabels,
        bool ShowBarPercent,
        string BarTimeAlign,
        string WidgetFont,
        int FontScaleMilli,
        int PaddingX,
        int ElementGap,
        int BarWidth,
        int BarHeightDeci,
        int IconSize,
        bool ShowQuota,
        int? FiveHourPercent,
        string FiveHourResetText,
        int? WeeklyPercent,
        string WeeklyResetText,
        bool IsStale,
        bool DrawContextBar,
        int ContextFillPermille,
        string OfflineTitle,
        string OfflineSubtitle,
        uint OfflineSubColorArgb);

    private static uint ToArgb(Color c) =>
        ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;

    internal static RenderStateKey BuildRenderStateKey(
        double scale,
        bool light,
        bool hover,
        bool colorLevels,
        string widgetStyle,
        bool showIcon,
        bool showBarLabels,
        bool showBarPercent,
        string? barTimeAlign,
        string? widgetFont,
        double fontScale,
        int paddingX,
        int elementGap,
        int barWidth,
        double barHeight,
        int iconSize,
        bool showQuota,
        int? fiveHourPercent,
        string fiveHourResetText,
        int? weeklyPercent,
        string weeklyResetText,
        bool isStale,
        bool drawContextBar,
        int contextFillPermille,
        string offlineTitle,
        string offlineSubtitle,
        uint offlineSubColorArgb) =>
        new(
            ScaleMilli: (int)Math.Round(scale * 1000),
            Light: light,
            Hover: hover,
            ColorLevels: colorLevels,
            WidgetStyle: OverlayConfig.NormalizeWidgetStyle(widgetStyle),
            ShowIcon: showIcon,
            ShowBarLabels: showBarLabels,
            ShowBarPercent: showBarPercent,
            BarTimeAlign: OverlayConfig.NormalizeBarTimeAlign(barTimeAlign),
            WidgetFont: ResolveFontFamilyKey(widgetFont),
            FontScaleMilli: (int)Math.Round(fontScale * 1000),
            PaddingX: paddingX,
            ElementGap: elementGap,
            BarWidth: barWidth,
            BarHeightDeci: (int)Math.Round(barHeight * 10),
            IconSize: iconSize,
            ShowQuota: showQuota,
            FiveHourPercent: fiveHourPercent,
            FiveHourResetText: fiveHourResetText,
            WeeklyPercent: weeklyPercent,
            WeeklyResetText: weeklyResetText,
            IsStale: isStale,
            DrawContextBar: drawContextBar,
            ContextFillPermille: contextFillPermille,
            OfflineTitle: offlineTitle,
            OfflineSubtitle: offlineSubtitle,
            OfflineSubColorArgb: offlineSubColorArgb);

    internal static RenderAction DecideRenderAction(
        RenderStateKey? previous,
        RenderStateKey current,
        int lastX,
        int lastY,
        int lastW,
        int lastH,
        int x,
        int y,
        int w,
        int h)
    {
        if (!previous.HasValue || !previous.Value.Equals(current) || lastW != w || lastH != h)
            return RenderAction.FullRender;
        if (lastX != x || lastY != y)
            return RenderAction.MoveOnly;
        return RenderAction.Skip;
    }

    public void Render()
    {
        if (hwnd == IntPtr.Zero) return;

        double s = Scale;
        bool light = LightTaskbar();
        var fg = light ? Color.FromRgb(0x11, 0x18, 0x27) : Color.FromRgb(0xF8, 0xFA, 0xFC);
        var secondary = light ? Color.FromRgb(0x4B, 0x55, 0x63) : Color.FromRgb(0xD6, 0xDC, 0xE8);
        var muted = light ? Color.FromRgb(0x6B, 0x72, 0x80) : Color.FromRgb(0x94, 0xA3, 0xB8);

        var snap = snapshot;
        bool showQuota = snap is not null && snap.State == ConnectionState.Connected && snap.ActiveAccount is not null;

        string t5 = string.Empty;
        string tW = string.Empty;
        string offlineTitle = string.Empty;
        string offlineSubtitle = string.Empty;
        Color offlineSubColor = default;
        RenderStateKey stateKey;

        double fs = double.IsNaN(FontScale) || double.IsInfinity(FontScale) || FontScale <= 0
            ? OverlayConfig.DefaultWidgetFontScale
            : Math.Round(Math.Clamp(FontScale, OverlayConfig.MinWidgetFontScale, OverlayConfig.MaxWidgetFontScale), 2);
        int clampedPadX = Math.Clamp(PaddingX, OverlayConfig.MinWidgetPaddingX, OverlayConfig.MaxWidgetPaddingX);
        int clampedGap = Math.Clamp(ElementGap, OverlayConfig.MinWidgetGap, OverlayConfig.MaxWidgetGap);
        int clampedBarW = Math.Clamp(BarWidth, OverlayConfig.MinWidgetBarWidth, OverlayConfig.MaxWidgetBarWidth);
        double clampedBarH = double.IsNaN(BarHeight) || double.IsInfinity(BarHeight) || BarHeight <= 0
            ? OverlayConfig.DefaultWidgetBarHeight
            : Math.Round(Math.Clamp(BarHeight, OverlayConfig.MinWidgetBarHeight, OverlayConfig.MaxWidgetBarHeight), 1);
        int clampedIconSize = Math.Clamp(IconSize, OverlayConfig.MinWidgetIconSize, OverlayConfig.MaxWidgetIconSize);

        if (showQuota)
        {
            var active = snap!.ActiveAccount!;
            var now = DateTimeOffset.UtcNow;
            t5 = active.FiveHour is not null
                ? ResetTimeFormatter.FormatCompact(active.FiveHour.ResetAt, now)
                : "—";
            tW = active.Weekly is not null
                ? ResetTimeFormatter.FormatCompact(active.Weekly.ResetAt, now)
                : "—";

            bool drawCtxBar = ShowContextBar && sessionContext is { ContextTokens: > 0 };
            int ctxFillPermille = drawCtxBar
                ? (int)Math.Round(Math.Clamp(sessionContext!.FillPercent, 0.0, 100.0) * 10)
                : 0;

            stateKey = BuildRenderStateKey(
                s,
                light,
                hover,
                ColorLevels,
                WidgetStyle,
                ShowIcon,
                ShowBarLabels,
                ShowBarPercent,
                BarTimeAlign,
                WidgetFont,
                fs,
                clampedPadX,
                clampedGap,
                clampedBarW,
                clampedBarH,
                clampedIconSize,
                showQuota: true,
                active.FiveHour?.Percentage,
                t5,
                active.Weekly?.Percentage,
                tW,
                active.IsStale,
                drawCtxBar,
                ctxFillPermille,
                string.Empty,
                string.Empty,
                0);
        }
        else
        {
            (offlineTitle, offlineSubtitle, offlineSubColor) = OfflineLines(snap, light, secondary, muted);
            stateKey = BuildRenderStateKey(
                s,
                light,
                hover,
                ColorLevels,
                WidgetStyle,
                ShowIcon,
                ShowBarLabels,
                ShowBarPercent,
                BarTimeAlign,
                WidgetFont,
                fs,
                clampedPadX,
                clampedGap,
                clampedBarW,
                clampedBarH,
                clampedIconSize,
                showQuota: false,
                null,
                string.Empty,
                null,
                string.Empty,
                false,
                false,
                0,
                offlineTitle,
                offlineSubtitle,
                ToArgb(offlineSubColor));
        }

        if (lastRenderState.HasValue && lastRenderState.Value.Equals(stateKey) && lastContentW > 0)
        {
            var (x, y, w, h) = Bounds(lastContentW);
            if (w <= 0 || h <= 0) return;

            var action = DecideRenderAction(
                lastRenderState,
                stateKey,
                lastRenderedX,
                lastRenderedY,
                lastRenderedW,
                lastRenderedH,
                x, y, w, h);

            if (action == RenderAction.Skip)
                return;

            if (action == RenderAction.MoveOnly)
            {
                lastW = w;
                ScreenRect = new Win32.RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
                lastRenderedX = x;
                lastRenderedY = y;

                var pos = new Win32.POINT(x, y);
                if (child)
                    Win32.ScreenToClient(taskbar, ref pos);

                Win32.SetWindowPos(
                    hwnd,
                    child ? IntPtr.Zero : Win32.HWND_TOPMOST,
                    pos.X, pos.Y, w, h,
                    Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
                return;
            }
        }

        if (showQuota)
        {
            if (string.Equals(OverlayConfig.NormalizeWidgetStyle(WidgetStyle), OverlayConfig.WidgetStyleBars, StringComparison.Ordinal))
                RenderBarsQuota(s, light, fg, secondary, muted, snap!.ActiveAccount!, t5, tW, stateKey, fs, clampedPadX, clampedGap, clampedBarW, clampedBarH, clampedIconSize);
            else
                RenderTwoColumnQuota(s, light, fg, secondary, muted, snap!.ActiveAccount!, t5, tW, stateKey, fs, clampedPadX, clampedGap, clampedIconSize);
        }
        else
        {
            double padX = clampedPadX * s;
            double iconSize = Math.Round(clampedIconSize * s);
            double iconGap = clampedGap * 0.7 * s;
            double iconBlockW = ShowIcon ? iconSize + iconGap : 0;
            double titleSize = 13 * s * fs;
            double subSize = 11.5 * s * fs;
            double w1 = Text(offlineTitle, FontWeights.SemiBold, titleSize, fg).Width;
            double w2 = Text(offlineSubtitle, FontWeights.Normal, subSize, offlineSubColor).Width;
            int contentW = Math.Max((int)Math.Ceiling(padX * 2 + iconBlockW + Math.Max(w1, w2)), (int)Math.Ceiling(92 * s + iconBlockW));
            RenderOfflineVisual(s, light, fg, contentW, padX, iconBlockW, iconSize, titleSize, subSize, offlineTitle, offlineSubtitle, offlineSubColor, stateKey);
        }
    }

    private void RenderTwoColumnQuota(
        double s,
        bool light,
        Color fg,
        Color secondary,
        Color muted,
        AccountQuotaState active,
        string t5,
        string tW,
        RenderStateKey stateKey,
        double fs,
        int clampedPadX,
        int clampedGap,
        int clampedIconSize)
    {

        double padX = clampedPadX * s;
        double colGap = clampedGap * s;
        double sepW = Math.Max(1, Math.Round(s));
        double iconSize = Math.Round(clampedIconSize * s);
        double iconGap = clampedGap * 0.7 * s;
        double iconBlockW = ShowIcon ? iconSize + iconGap : 0;

        double pctSize = 15 * s * fs;
        double timeSize = 12 * s * fs;

        double pctReserve = Text("100%", FontWeights.SemiBold, pctSize, fg).Width;

        double col1W = Math.Max(
            pctReserve,
            Math.Max(
                Text("23h59m", FontWeights.Normal, timeSize, secondary).Width,
                Text(t5, FontWeights.Normal, timeSize, secondary).Width));
        double col2W = Math.Max(
            pctReserve,
            Math.Max(
                Text("6d23h", FontWeights.Normal, timeSize, secondary).Width,
                Text(tW, FontWeights.Normal, timeSize, secondary).Width));

        int contentW = (int)Math.Ceiling(padX * 2 + iconBlockW + col1W + colGap + sepW + colGap + col2W);
        var (x, y, w, h) = Bounds(contentW);
        if (w <= 0 || h <= 0) return;

        lastW = w;
        ScreenRect = new Win32.RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };

        var dv = new DrawingVisual();
        TextOptions.SetTextFormattingMode(dv, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(dv, TextRenderingMode.Grayscale);

        using (var dc = dv.RenderOpen())
        {
            DrawFrameBackground(dc, s, light, w, h);

            bool drawCtxBar = ShowContextBar && sessionContext is { ContextTokens: > 0 };
            if (ShowIcon)
            {
                double ctxReserve = drawCtxBar ? Math.Max(4.5, 5.0 * s) : 0;
                double iconY = Math.Round(((h - ctxReserve) - iconSize) / 2.0);
                DrawAntigravityIcon(dc, padX, iconY, iconSize, fg);
            }

            double mid1 = drawCtxBar ? h * 0.27 : h * 0.30;
            double mid2 = drawCtxBar ? h * 0.67 : h * 0.74;

            double col1X = padX + iconBlockW;
            DrawColumnBlock(
                dc, col1X, col1W, mid1, mid2,
                pctSize, timeSize,
                ColorLevels, light, fg, secondary, muted,
                active.FiveHour?.Percentage, t5, active.IsStale);

            double sepX = Math.Round(col1X + col1W + colGap);
            var sepColor = Color.FromArgb(light ? (byte)45 : (byte)55, secondary.R, secondary.G, secondary.B);
            double sepTop = Math.Round(h * (drawCtxBar ? 0.19 : 0.23));
            double sepH = Math.Round(h * (drawCtxBar ? 0.50 : 0.54));
            dc.DrawRectangle(
                GetFrozenBrush(sepColor),
                null,
                new Rect(sepX, sepTop, sepW, sepH));

            double col2X = sepX + sepW + colGap;
            DrawColumnBlock(
                dc, col2X, col2W, mid1, mid2,
                pctSize, timeSize,
                ColorLevels, light, fg, secondary, muted,
                active.Weekly?.Percentage, tW, active.IsStale);

            if (drawCtxBar)
                DrawContextProgressBar(dc, s, light, w, h, padX, sessionContext!);
        }

        CommitVisual(dv, x, y, w, h);
        lastRenderState = stateKey;
        lastContentW = contentW;
        lastRenderedX = x;
        lastRenderedY = y;
        lastRenderedW = w;
        lastRenderedH = h;
    }

    private void RenderBarsQuota(
        double s,
        bool light,
        Color fg,
        Color secondary,
        Color muted,
        AccountQuotaState active,
        string t5,
        string tW,
        RenderStateKey stateKey,
        double fs,
        int clampedPadX,
        int clampedGap,
        int clampedBarW,
        double clampedBarH,
        int clampedIconSize)
    {
        double padX = clampedPadX * s;
        double iconSize = Math.Round(clampedIconSize * s);
        double iconGap = clampedGap * 0.7 * s;
        double iconBlockW = ShowIcon ? iconSize + iconGap : 0;

        double labelSize = 11 * s * fs;
        double pctSize = 11.5 * s * fs;
        double timeSize = 11.5 * s * fs;

        double labelW = ShowBarLabels
            ? Math.Max(
                Text("5h", FontWeights.Normal, labelSize, muted).Width,
                Text("7d", FontWeights.Normal, labelSize, muted).Width)
            : 0;
        double labelToBarGap = ShowBarLabels ? clampedGap * 0.6 * s : 0;
        double barW = Math.Round(clampedBarW * s);
        double barH = Math.Max(3.0, Math.Round(clampedBarH * s));
        double barToTimeGap = clampedGap * 0.7 * s;
        double pctW = ShowBarPercent ? Text("100%", FontWeights.SemiBold, pctSize, fg).Width : 0;
        double pctToTimeGap = ShowBarPercent ? clampedGap * 0.6 * s : 0;

        double timeW = Math.Max(
            Text("6d23h", FontWeights.Normal, timeSize, secondary).Width,
            Math.Max(
                Text(t5, FontWeights.Normal, timeSize, secondary).Width,
                Text(tW, FontWeights.Normal, timeSize, secondary).Width));

        int contentW = (int)Math.Ceiling(padX * 2 + iconBlockW + labelW + labelToBarGap + barW + barToTimeGap + pctW + pctToTimeGap + timeW);
        var (x, y, w, h) = Bounds(contentW);
        if (w <= 0 || h <= 0) return;

        lastW = w;
        ScreenRect = new Win32.RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };

        var dv = new DrawingVisual();
        TextOptions.SetTextFormattingMode(dv, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(dv, TextRenderingMode.Grayscale);

        using (var dc = dv.RenderOpen())
        {
            DrawFrameBackground(dc, s, light, w, h);

            bool drawCtxBar = ShowContextBar && sessionContext is { ContextTokens: > 0 };
            if (ShowIcon)
            {
                double ctxReserve = drawCtxBar ? Math.Max(4.5, 5.0 * s) : 0;
                double iconY = Math.Round(((h - ctxReserve) - iconSize) / 2.0);
                DrawAntigravityIcon(dc, padX, iconY, iconSize, fg);
            }

            double mid1 = drawCtxBar ? h * 0.27 : h * 0.30;
            double mid2 = drawCtxBar ? h * 0.65 : h * 0.72;

            double labelX = Math.Round(padX + iconBlockW);
            double barX = Math.Round(labelX + labelW + labelToBarGap);
            double pctX = Math.Round(barX + barW + barToTimeGap);
            double timeX = Math.Round(pctX + pctW + pctToTimeGap);

            DrawQuotaBarRow(
                dc, labelX, barX, barW, barH, pctX, pctW, timeX, timeW, mid1,
                labelSize, pctSize, timeSize, light, fg, secondary, muted,
                "5h", active.FiveHour?.Percentage, t5, active.IsStale);

            DrawQuotaBarRow(
                dc, labelX, barX, barW, barH, pctX, pctW, timeX, timeW, mid2,
                labelSize, pctSize, timeSize, light, fg, secondary, muted,
                "7d", active.Weekly?.Percentage, tW, active.IsStale);

            if (drawCtxBar)
                DrawContextProgressBar(dc, s, light, w, h, padX, sessionContext!);
        }

        CommitVisual(dv, x, y, w, h);
        lastRenderState = stateKey;
        lastContentW = contentW;
        lastRenderedX = x;
        lastRenderedY = y;
        lastRenderedW = w;
        lastRenderedH = h;
    }

    private void DrawQuotaBarRow(
        DrawingContext dc,
        double labelX,
        double barX,
        double barW,
        double barH,
        double pctX,
        double pctW,
        double timeX,
        double timeW,
        double midY,
        double labelSize,
        double pctSize,
        double timeSize,
        bool light,
        Color fg,
        Color secondary,
        Color muted,
        string label,
        int? percentage,
        string resetText,
        bool isStale)
    {
        var labelColor = muted;
        var timeColor = secondary;
        if (isStale)
        {
            labelColor = Color.FromArgb(190, labelColor.R, labelColor.G, labelColor.B);
            timeColor = Color.FromArgb(190, timeColor.R, timeColor.G, timeColor.B);
        }

        if (ShowBarLabels)
        {
            var labelFt = Text(label, FontWeights.Normal, labelSize, labelColor);
            dc.DrawText(labelFt, new Point(labelX, Math.Round(midY - labelFt.Height / 2.0)));
        }

        double barY = Math.Round(midY - barH / 2.0);
        double radius = barH / 2.0;
        var trackColor = light ? Color.FromArgb(46, 0, 0, 0) : Color.FromArgb(55, 255, 255, 255);
        dc.DrawRoundedRectangle(
            GetFrozenBrush(trackColor),
            null,
            new Rect(barX, barY, barW, barH),
            radius,
            radius);

        if (percentage is > 0)
        {
            double fillW = Math.Clamp(barW * (percentage.Value / 100.0), barH, barW);
            var fillColor = QuotaBarColor(percentage, ColorLevels, light);
            if (isStale)
                fillColor = Color.FromArgb(190, fillColor.R, fillColor.G, fillColor.B);
            dc.DrawRoundedRectangle(
                GetFrozenBrush(fillColor),
                null,
                new Rect(barX, barY, fillW, barH),
                radius,
                radius);
        }

        if (ShowBarPercent)
        {
            var pctColor = PercentColor(percentage, ColorLevels, light, fg, muted);
            if (isStale)
                pctColor = Color.FromArgb(190, pctColor.R, pctColor.G, pctColor.B);
            string pctStr = percentage is not null ? $"{percentage.Value}%" : "—";
            var pctFt = Text(pctStr, FontWeights.SemiBold, pctSize, pctColor);
            double drawX = Math.Round(pctX + pctW - pctFt.Width);
            dc.DrawText(pctFt, new Point(drawX, Math.Round(midY - pctFt.Height / 2.0)));
        }

        var timeFt = Text(resetText, FontWeights.Normal, timeSize, timeColor);
        double timeDrawX = OverlayConfig.NormalizeBarTimeAlign(BarTimeAlign) switch
        {
            OverlayConfig.BarTimeAlignCenter => Math.Round(timeX + (timeW - timeFt.Width) / 2.0),
            OverlayConfig.BarTimeAlignRight => Math.Round(timeX + timeW - timeFt.Width),
            _ => timeX,
        };
        dc.DrawText(timeFt, new Point(timeDrawX, Math.Round(midY - timeFt.Height / 2.0)));
    }

    internal static Color QuotaBarColor(int? percentage, bool colorLevels, bool light)
    {
        if (!colorLevels)
            return light ? Color.FromRgb(0x3B, 0x82, 0xF6) : Color.FromRgb(0x6E, 0x8B, 0xFF);

        if (percentage is null or < 20)
            return light ? Color.FromRgb(0xDC, 0x26, 0x26) : Color.FromRgb(0xF8, 0x51, 0x49);
        if (percentage >= 50)
            return light ? Color.FromRgb(0x16, 0xA3, 0x4A) : Color.FromRgb(0x22, 0xC5, 0x5E);
        return light ? Color.FromRgb(0xD9, 0x77, 0x06) : Color.FromRgb(0xFA, 0xCC, 0x15);
    }

    private void DrawContextProgressBar(
        DrawingContext dc,
        double s,
        bool light,
        int w,
        int h,
        double padX,
        ActiveSessionContext ctx)
    {
        double barH = Math.Max(2.5, Math.Round(2.5 * s));
        double barX = Math.Round(padX);
        double barW = Math.Max(12, w - barX * 2);
        double barY = Math.Round(h - barH - Math.Max(2.0, 2.5 * s));
        double radius = barH / 2.0;

        var trackColor = light ? Color.FromArgb(42, 0, 0, 0) : Color.FromArgb(46, 255, 255, 255);
        dc.DrawRoundedRectangle(
            GetFrozenBrush(trackColor),
            null,
            new Rect(barX, barY, barW, barH),
            radius,
            radius);

        double pct = Math.Clamp(ctx.FillPercent, 0.0, 100.0);
        double fillW = Math.Clamp(barW * (pct / 100.0), barH, barW);
        var fillColor = ContextBarColor(pct, ColorLevels, light);
        dc.DrawRoundedRectangle(
            GetFrozenBrush(fillColor),
            null,
            new Rect(barX, barY, fillW, barH),
            radius,
            radius);
    }

    private static Color ContextBarColor(double fillPercent, bool colorLevels, bool light)
    {
        if (!colorLevels)
            return light ? Color.FromRgb(0x3B, 0x82, 0xF6) : Color.FromRgb(0x6E, 0x8B, 0xFF);

        if (fillPercent >= 80.0)
            return light ? Color.FromRgb(0xDC, 0x26, 0x26) : Color.FromRgb(0xFB, 0x71, 0x85);
        if (fillPercent >= 50.0)
            return light ? Color.FromRgb(0xB4, 0x53, 0x09) : Color.FromRgb(0xFD, 0xE0, 0x47);
        return light ? Color.FromRgb(0x02, 0x84, 0xC7) : Color.FromRgb(0x38, 0xBD, 0xF8);
    }

    private void DrawColumnBlock(
        DrawingContext dc,
        double colX,
        double colW,
        double mid1,
        double mid2,
        double pctSize,
        double timeSize,
        bool colorLevels,
        bool light,
        Color fg,
        Color secondary,
        Color muted,
        int? percentage,
        string resetText,
        bool isStale)
    {
        var pctColor = PercentColor(percentage, colorLevels, light, fg, muted);
        var timeColor = secondary;
        if (isStale)
        {
            pctColor = Color.FromArgb(190, pctColor.R, pctColor.G, pctColor.B);
            timeColor = Color.FromArgb(190, timeColor.R, timeColor.G, timeColor.B);
        }

        string pctStr = percentage is not null ? $"{percentage.Value}%" : "—";
        var pctFt = Text(pctStr, FontWeights.SemiBold, pctSize, pctColor);
        double topStartX = Math.Round(colX + (colW - pctFt.Width) / 2);
        dc.DrawText(pctFt, new Point(topStartX, Math.Round(mid1 - pctFt.Height / 2)));

        var timeFt = Text(resetText, FontWeights.Normal, timeSize, timeColor);
        double botStartX = Math.Round(colX + (colW - timeFt.Width) / 2);
        dc.DrawText(timeFt, new Point(botStartX, Math.Round(mid2 - timeFt.Height / 2)));
    }

    private void RenderOfflineVisual(
        double s,
        bool light,
        Color fg,
        int contentW,
        double padX,
        double iconBlockW,
        double iconSize,
        double titleSize,
        double subSize,
        string title,
        string subtitle,
        Color subColor,
        RenderStateKey stateKey)
    {
        var (x, y, w, h) = Bounds(contentW);
        if (w <= 0 || h <= 0) return;

        lastW = w;
        ScreenRect = new Win32.RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };

        var dv = new DrawingVisual();
        TextOptions.SetTextFormattingMode(dv, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(dv, TextRenderingMode.Grayscale);

        using (var dc = dv.RenderOpen())
        {
            DrawFrameBackground(dc, s, light, w, h);

            if (ShowIcon)
            {
                double iconY = Math.Round((h - iconSize) / 2.0);
                DrawAntigravityIcon(dc, padX, iconY, iconSize, fg);
            }

            double mid1 = h * 0.30;
            double mid2 = h * 0.72;

            double textAreaLeft = padX + iconBlockW;
            double textAreaW = Math.Max(1, w - textAreaLeft - padX);
            var t1 = Text(title, FontWeights.SemiBold, titleSize, fg, textAreaW);
            var t2 = Text(subtitle, FontWeights.Normal, subSize, subColor, textAreaW);

            dc.DrawText(t1, new Point(Math.Round(textAreaLeft + (textAreaW - t1.Width) / 2), Math.Round(mid1 - t1.Height / 2)));
            dc.DrawText(t2, new Point(Math.Round(textAreaLeft + (textAreaW - t2.Width) / 2), Math.Round(mid2 - t2.Height / 2)));
        }

        CommitVisual(dv, x, y, w, h);
        lastRenderState = stateKey;
        lastContentW = contentW;
        lastRenderedX = x;
        lastRenderedY = y;
        lastRenderedW = w;
        lastRenderedH = h;
    }

    internal static readonly Geometry AntigravityIconGeometry = CreateAntigravityIconGeometry();

    private static Geometry CreateAntigravityIconGeometry()
    {
        var g = Geometry.Parse(
            "M 12,2 C 9.2,2 6.8,7.5 3.4,19.8 C 3.0,21.2 4.1,22.2 5.4,21.5 C 7.5,20.3 9.4,16.5 12,16.5 C 14.6,16.5 16.5,20.3 18.6,21.5 C 19.9,22.2 21.0,21.2 20.6,19.8 C 17.2,7.5 14.8,2 12,2 Z");
        g.Freeze();
        return g;
    }

    private static void DrawAntigravityIcon(DrawingContext dc, double x, double y, double size, Color color)
    {
        double scale = size / 24.0;
        var matrix = new Matrix(scale, 0, 0, scale, x, y);
        dc.PushTransform(new MatrixTransform(matrix));
        dc.DrawGeometry(GetFrozenBrush(color), null, AntigravityIconGeometry);
        dc.Pop();
    }

    private void DrawFrameBackground(DrawingContext dc, double s, bool light, int w, int h)
    {
        dc.DrawRectangle(GetFrozenBrush(Color.FromArgb(1, 0, 0, 0)), null, new Rect(0, 0, w, h));
        if (hover)
        {
            var bg = light ? Color.FromArgb(28, 0, 0, 0) : Color.FromArgb(30, 255, 255, 255);
            dc.DrawRoundedRectangle(GetFrozenBrush(bg), null, new Rect(1, 3 * s, w - 2, h - 6 * s), 5 * s, 5 * s);
        }
    }

    private static (string Title, string Subtitle, Color SubColor) OfflineLines(
        OverlaySnapshot? snap,
        bool light,
        Color secondary,
        Color muted)
    {
        var warn = light ? Color.FromRgb(0xB4, 0x53, 0x09) : Color.FromRgb(0xFD, 0xE0, 0x47);
        var err = light ? Color.FromRgb(0xDC, 0x26, 0x26) : Color.FromRgb(0xFB, 0x71, 0x85);

        if (snap is null)
            return ("Antigravity", "starting…", warn);

        return snap.State switch
        {
            ConnectionState.Connecting => ("Antigravity", "connecting…", warn),
            ConnectionState.IncompatibleVersion => ("Antigravity", "update req.", err),
            ConnectionState.Unauthorized => ("Antigravity", "auth error", err),
            ConnectionState.Error => ("Antigravity", "API error", err),
            ConnectionState.Connected when snap.ActiveAccount is null => ("Antigravity", "no accounts", secondary),
            _ => ("Antigravity", "offline", muted),
        };
    }

    private void CommitVisual(DrawingVisual dv, int x, int y, int w, int h)
    {
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);

        var screen = Win32.GetDC(IntPtr.Zero);
        var mem = Win32.CreateCompatibleDC(screen);
        var bi = new Win32.BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<Win32.BITMAPINFOHEADER>(),
            biWidth = w,
            biHeight = -h,
            biPlanes = 1,
            biBitCount = 32,
        };
        var hbmp = Win32.CreateDIBSection(mem, ref bi, 0, out var bits, IntPtr.Zero, 0);
        var old = Win32.SelectObject(mem, hbmp);
        try
        {
            rtb.CopyPixels(new Int32Rect(0, 0, w, h), bits, w * h * 4, w * 4);
            var pos = new Win32.POINT(x, y);
            if (child)
                Win32.ScreenToClient(taskbar, ref pos);

            var size = new Win32.SIZE(w, h);
            var src = new Win32.POINT(0, 0);
            var blend = new Win32.BLENDFUNCTION
            {
                BlendOp = Win32.AC_SRC_OVER,
                SourceConstantAlpha = 255,
                AlphaFormat = Win32.AC_SRC_ALPHA,
            };

            // IntPtr.Zero == HWND_TOP inside Shell_TrayWnd so sibling taskbar bridges don't bury the widget
            Win32.SetWindowPos(
                hwnd,
                child ? IntPtr.Zero : Win32.HWND_TOPMOST,
                pos.X, pos.Y, w, h,
                Win32.SWP_NOACTIVATE);
            Win32.UpdateLayeredWindow(hwnd, screen, ref pos, ref size, mem, ref src, 0, ref blend, Win32.ULW_ALPHA);
        }
        finally
        {
            Win32.SelectObject(mem, old);
            Win32.DeleteObject(hbmp);
            Win32.DeleteDC(mem);
            Win32.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    internal const string DefaultFontFamilyName = "Segoe UI Variable Text, Segoe UI";
    private static readonly ConcurrentDictionary<(string FontKey, FontWeight Weight), Typeface> TypefaceCache = new();
    private static readonly ConcurrentDictionary<Color, SolidColorBrush> BrushCache = new();

    internal static SolidColorBrush GetFrozenBrush(Color color) =>
        BrushCache.GetOrAdd(color, static c =>
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        });

    internal static string ResolveFontFamilyKey(string? widgetFont) =>
        string.IsNullOrWhiteSpace(widgetFont) ? DefaultFontFamilyName : widgetFont.Trim();

    internal static Typeface GetTypeface(string? widgetFont, FontWeight weight)
    {
        var key = ResolveFontFamilyKey(widgetFont);
        return TypefaceCache.GetOrAdd((key, weight), static k =>
        {
            var family = string.Equals(k.FontKey, DefaultFontFamilyName, StringComparison.Ordinal)
                ? new FontFamily(DefaultFontFamilyName)
                : new FontFamily($"{k.FontKey}, Segoe UI");
            return new Typeface(family, FontStyles.Normal, k.Weight, FontStretches.Normal);
        });
    }

    private FormattedText Text(string text, FontWeight weight, double size, Color color, double maxWidth = 10000)
    {
        return new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            GetTypeface(WidgetFont, weight),
            size,
            GetFrozenBrush(color),
            1.0)
        {
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
            MaxTextWidth = Math.Max(1, Math.Min(maxWidth, 100000)),
        };
    }

    internal static void InvalidateThemeCache()
    {
        lock (ThemeSync)
        {
            cachedLightTaskbar = null;
        }
    }

    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
            InvalidateThemeCache();
    }

    private static bool LightTaskbar()
    {
        lock (ThemeSync)
        {
            if (!themeWatcherSubscribed)
            {
                SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
                themeWatcherSubscribed = true;
            }

            if (cachedLightTaskbar.HasValue)
                return cachedLightTaskbar.Value;

            bool isLight = false;
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                isLight = k?.GetValue("SystemUsesLightTheme") is int v && v == 1;
            }
            catch
            {
                isLight = false;
            }

            cachedLightTaskbar = isLight;
            return isLight;
        }
    }

    private static IntPtr WndProcImpl(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        Instances.TryGetValue(h, out var self);
        switch (msg)
        {
            case Win32.WM_MOUSEACTIVATE:
                return new IntPtr(Win32.MA_NOACTIVATE);

            case Win32.WM_LBUTTONDOWN when self is not null:
                self.Press();
                return IntPtr.Zero;

            case Win32.WM_MOUSEMOVE when self is not null && self.pressed:
                self.Drag();
                return IntPtr.Zero;

            case Win32.WM_LBUTTONUP when self is not null:
                if (self.pressed)
                    self.Release(click: true);
                return IntPtr.Zero;

            case Win32.WM_CAPTURECHANGED when self is not null && self.Dragging && l != h:
                self.Release(click: false);
                break;

            case Win32.WM_MOUSEMOVE when self is not null && !self.hover:
                self.hover = true;
                var tme = new Win32.TRACKMOUSEEVENT
                {
                    cbSize = Marshal.SizeOf<Win32.TRACKMOUSEEVENT>(),
                    dwFlags = 2, // TME_LEAVE
                    hwndTrack = h,
                };
                Win32.TrackMouseEvent(ref tme);
                self.Render();
                self.HoverEntered?.Invoke();
                break;

            case Win32.WM_MOUSELEAVE when self is not null && !self.pressed:
                self.hover = false;
                self.Render();
                self.HoverLeft?.Invoke();
                break;

            case Win32.WM_RBUTTONDOWN when self is not null:
                if (self.hover)
                {
                    self.hover = false;
                    self.Render();
                }
                self.RightMouseDown?.Invoke();
                return IntPtr.Zero;

            case Win32.WM_RBUTTONUP when self is not null:
                self.RightClicked?.Invoke();
                return IntPtr.Zero;
        }

        return Win32.DefWindowProc(h, msg, w, l);
    }

    public void Dispose()
    {
        attachTimer.Stop();
        if (hwnd != IntPtr.Zero)
        {
            Instances.Remove(hwnd);
            Win32.DestroyWindow(hwnd);
        }
        hwnd = IntPtr.Zero;
    }
}
