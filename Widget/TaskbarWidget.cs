using System;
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
/// Two-line taskbar overlay hosted inside Shell_TrayWnd (with topmost fallback) showing 5h & Weekly quotas.
/// </summary>
public sealed class TaskbarWidget : IDisposable
{
    private const string ClassName = "CockpitOverlayTaskbarWidget";
    private static Win32.WndProc? proc;
    private static TaskbarWidget? instance;

    private IntPtr hwnd;
    private IntPtr taskbar;
    private bool child;
    private OverlaySnapshot? snapshot;
    private bool hover;
    private bool pressed;
    private int pressX;
    private int pressOffset;
    private int lastW;
    private int trayLeft;
    private int barLeft;

    private readonly DispatcherTimer attachTimer;

    public bool Dragging { get; private set; }
    public bool Pinned { get; set; }
    public int Offset { get; set; }
    public Win32.RECT ScreenRect { get; private set; }
    public double CurrentScale => Scale;

    public event Action? Moved;
    public event Action? Clicked;
    public event Action? RightClicked;
    public event Action? HoverEntered;
    public event Action? HoverLeft;

    public TaskbarWidget()
    {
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
        instance = this;
        Attach();

        attachTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        attachTimer.Tick += (_, _) =>
        {
            if (!Win32.IsWindow(taskbar))
                Attach();
            Render();
        };
        attachTimer.Start();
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

    public void Update(OverlaySnapshot next)
    {
        snapshot = next;
        Render();
    }

    private double Scale => taskbar != IntPtr.Zero ? Win32.GetDpiForWindow(taskbar) / 96.0 : 1.0;

    private void Attach()
    {
        if (hwnd != IntPtr.Zero)
            Win32.DestroyWindow(hwnd);

        taskbar = Win32.FindWindow("Shell_TrayWnd", null);
        hwnd = Win32.CreateWindowEx(
            Win32.WS_EX_LAYERED | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE,
            ClassName,
            "CockpitOverlay",
            Win32.WS_POPUP,
            0, 0, 10, 10,
            IntPtr.Zero, IntPtr.Zero, Win32.GetModuleHandle(null), IntPtr.Zero);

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

        Render();
        Win32.ShowWindow(hwnd, Win32.SW_SHOWNA);
    }

    private (int X, int Y, int W, int H) Bounds(int w)
    {
        double s = Scale;
        if (taskbar == IntPtr.Zero || !Win32.GetWindowRect(taskbar, out var tb))
            return (0, 0, w, (int)(40 * s));

        int h = Math.Min(tb.Height, (int)(48 * s));
        var tray = Win32.FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
        int right = tray != IntPtr.Zero && Win32.GetWindowRect(tray, out var tr)
            ? tr.Left
            : tb.Right - (int)(300 * s);

        trayLeft = right;
        barLeft = tb.Left;

        int x = Math.Max(tb.Left, Math.Min(right - w, right - w - (int)(Offset * s)));
        int y = tb.Top + (tb.Height - h) / 2;
        return (x, y, w, h);
    }

    private void Press()
    {
        Win32.GetCursorPos(out var p);
        pressX = p.X;
        pressOffset = Offset;
        pressed = true;
        Win32.SetCapture(hwnd);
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
            if (hover)
            {
                hover = false;
                HoverLeft?.Invoke();
            }
        }

        Win32.SetCursor(Win32.LoadCursor(IntPtr.Zero, Win32.IDC_SIZEWE));
        double s = Scale;
        int max = Math.Max(0, (int)((trayLeft - lastW - barLeft) / s));
        Offset = Math.Clamp((int)Math.Round(pressOffset - dx / s), 0, max);
        Render();
    }

    private void Release(bool click)
    {
        bool moved = Dragging;
        pressed = false;
        Dragging = false;
        if (Win32.GetCapture() == hwnd)
            Win32.ReleaseCapture();

        hover = false;
        Render();
        if (moved)
            Moved?.Invoke();
        else if (click)
            Clicked?.Invoke();
    }

    private static Color QuotaColor(int? percentage, bool light, Color muted)
    {
        if (percentage is null)
            return muted;

        return percentage.Value switch
        {
            >= 50 => light ? Color.FromRgb(0x15, 0x80, 0x3D) : Color.FromRgb(0x4A, 0xDE, 0x80),
            >= 20 => light ? Color.FromRgb(0xA1, 0x62, 0x07) : Color.FromRgb(0xFA, 0xCC, 0x15),
            _ => light ? Color.FromRgb(0xC5, 0x22, 0x22) : Color.FromRgb(0xF8, 0x71, 0x71),
        };
    }

    public void Render()
    {
        if (hwnd == IntPtr.Zero) return;

        double s = Scale;
        bool light = LightTaskbar();
        var fg = light ? Color.FromRgb(0x1A, 0x1C, 0x22) : Color.FromRgb(0xF2, 0xF4, 0xF8);
        var dim = light ? Color.FromRgb(0x55, 0x5B, 0x6A) : Color.FromRgb(0xA8, 0xB0, 0xC0);

        var snap = snapshot;
        bool showQuota = snap is not null && snap.State == ConnectionState.Connected && snap.ActiveAccount is not null;

        double padX = 8 * s;
        double dotR = 3.2 * s;
        double dotGap = 5 * s;
        double dotW = 2 * dotR + dotGap;
        double colGap = 5 * s;
        double timeGap = 6 * s;
        double labelFontSize = 11.5 * s;
        double pctFontSize = 12 * s;
        double timeFontSize = 11 * s;

        int contentW;
        if (showQuota)
        {
            var active = snap!.ActiveAccount!;
            var now = DateTimeOffset.UtcNow;

            var t5 = active.FiveHour is not null
                ? ResetTimeFormatter.FormatCompact(active.FiveHour.ResetAt, now)
                : "—";
            var tW = active.Weekly is not null
                ? ResetTimeFormatter.FormatCompact(active.Weekly.ResetAt, now)
                : "—";

            double labelColW = Math.Max(
                Text("5ч", FontWeights.Medium, labelFontSize, dim).Width,
                Text("Нед", FontWeights.Medium, labelFontSize, dim).Width);
            double pctColW = Text("100%", FontWeights.SemiBold, pctFontSize, fg).Width;
            double timeReserve = Text("7д23ч", FontWeights.Normal, timeFontSize, dim).Width;
            double timeActual = Math.Max(
                Text(t5, FontWeights.Normal, timeFontSize, dim).Width,
                Text(tW, FontWeights.Normal, timeFontSize, dim).Width);
            double timeColW = Math.Max(timeReserve, timeActual);

            contentW = (int)Math.Ceiling(padX * 2 + dotW + labelColW + colGap + pctColW + timeGap + timeColW);
            RenderQuotaVisual(
                s, light, fg, dim, contentW, padX, dotR, dotW, colGap, timeGap,
                labelFontSize, pctFontSize, timeFontSize,
                labelColW, pctColW, timeColW,
                active, t5, tW);
        }
        else
        {
            var (title, subtitle, dotColor) = OfflineLines(snap, light, dim);
            double w1 = dotW + Text(title, FontWeights.SemiBold, 12 * s, fg).Width;
            double w2 = dotW + Text(subtitle, FontWeights.Normal, 11 * s, dim).Width;
            contentW = Math.Max((int)Math.Ceiling(padX * 2 + Math.Max(w1, w2)), (int)Math.Ceiling(96 * s));
            RenderOfflineVisual(s, light, fg, dim, contentW, padX, dotR, dotW, title, subtitle, dotColor);
        }
    }

    private void RenderQuotaVisual(
        double s, bool light, Color fg, Color dim,
        int contentW, double padX, double dotR, double dotW, double colGap, double timeGap,
        double labelSize, double pctSize, double timeSize,
        double labelColW, double pctColW, double timeColW,
        AccountQuotaState active, string t5, string tW)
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

            double mid1 = h * 0.31;
            double mid2 = h * 0.70;

            DrawQuotaRow(
                dc, mid1, padX, dotR, dotW, colGap, timeGap,
                labelSize, pctSize, timeSize, labelColW, pctColW, timeColW,
                light, fg, dim,
                "5ч", active.FiveHour?.Percentage, t5, active.IsStale);

            DrawQuotaRow(
                dc, mid2, padX, dotR, dotW, colGap, timeGap,
                labelSize, pctSize, timeSize, labelColW, pctColW, timeColW,
                light, fg, dim,
                "Нед", active.Weekly?.Percentage, tW, active.IsStale);
        }

        CommitVisual(dv, x, y, w, h);
    }

    private static void DrawQuotaRow(
        DrawingContext dc, double midY,
        double padX, double dotR, double dotW, double colGap, double timeGap,
        double labelSize, double pctSize, double timeSize,
        double labelColW, double pctColW, double timeColW,
        bool light, Color fg, Color dim,
        string labelText, int? percentage, string resetText, bool isStale)
    {
        var color = QuotaColor(percentage, light, dim);
        if (isStale && percentage is not null)
            color = Color.FromArgb(185, color.R, color.G, color.B);

        dc.DrawEllipse(new SolidColorBrush(color), null, new Point(padX + dotR, midY), dotR, dotR);

        double cx = padX + dotW;
        var labelFt = Text(labelText, FontWeights.Medium, labelSize, dim);
        dc.DrawText(labelFt, new Point(cx, Math.Round(midY - labelFt.Height / 2)));

        cx += labelColW + colGap;
        string pctStr = percentage is not null ? $"{percentage.Value}%" : "—";
        var pctFt = Text(pctStr, FontWeights.SemiBold, pctSize, percentage is not null ? color : dim);
        dc.DrawText(pctFt, new Point(cx + pctColW - pctFt.Width, Math.Round(midY - pctFt.Height / 2)));

        cx += pctColW + timeGap;
        var timeFt = Text(resetText, FontWeights.Normal, timeSize, dim);
        dc.DrawText(timeFt, new Point(cx + timeColW - timeFt.Width, Math.Round(midY - timeFt.Height / 2)));
    }

    private void RenderOfflineVisual(
        double s, bool light, Color fg, Color dim,
        int contentW, double padX, double dotR, double dotW,
        string title, string subtitle, Color dotColor)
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

            double mid1 = h * 0.31;
            double mid2 = h * 0.70;

            var t1 = Text(title, FontWeights.SemiBold, 12 * s, fg, Math.Max(1, w - padX * 2 - dotW));
            var t2 = Text(subtitle, FontWeights.Normal, 11 * s, dim, Math.Max(1, w - padX * 2 - dotW));

            dc.DrawEllipse(new SolidColorBrush(dotColor), null, new Point(padX + dotR, mid1), dotR, dotR);
            dc.DrawText(t1, new Point(padX + dotW, Math.Round(mid1 - t1.Height / 2)));
            dc.DrawText(t2, new Point(padX + dotW, Math.Round(mid2 - t2.Height / 2)));
        }

        CommitVisual(dv, x, y, w, h);
    }

    private void DrawFrameBackground(DrawingContext dc, double s, bool light, int w, int h)
    {
        // Alpha = 1 keeps the layered window hit-testable across its whole surface while appearing transparent.
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), null, new Rect(0, 0, w, h));
        if (hover)
        {
            var bg = light ? Color.FromArgb(28, 0, 0, 0) : Color.FromArgb(30, 255, 255, 255);
            dc.DrawRoundedRectangle(new SolidColorBrush(bg), null, new Rect(1, 3 * s, w - 2, h - 6 * s), 5 * s, 5 * s);
        }
    }

    private static (string Title, string Subtitle, Color DotColor) OfflineLines(
        OverlaySnapshot? snap,
        bool light,
        Color dim)
    {
        if (snap is null)
            return ("Antigravity", "запуск…", Color.FromRgb(0xFA, 0xCC, 0x15));

        return snap.State switch
        {
            ConnectionState.Connecting => ("Antigravity", "подключение…", Color.FromRgb(0xFA, 0xCC, 0x15)),
            ConnectionState.IncompatibleVersion => ("Antigravity", "нужен апдейт", Color.FromRgb(0xF8, 0x71, 0x71)),
            ConnectionState.Unauthorized => ("Antigravity", "нет доступа", Color.FromRgb(0xF8, 0x71, 0x71)),
            ConnectionState.Error => ("Antigravity", "ошибка API", Color.FromRgb(0xF8, 0x71, 0x71)),
            ConnectionState.Connected when snap.ActiveAccount is null => ("Antigravity", "нет аккаунтов", dim),
            _ => ("Antigravity", "нет связи", light ? Color.FromRgb(0x71, 0x71, 0x7A) : Color.FromRgb(0x94, 0xA3, 0xB8)),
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
            Win32.SetWindowPos(
                hwnd,
                child ? IntPtr.Zero : Win32.HWND_TOPMOST,
                pos.X, pos.Y, w, h,
                Win32.SWP_NOACTIVATE | (child ? Win32.SWP_NOZORDER : 0));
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

    private static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");

    private static FormattedText Text(string text, FontWeight weight, double size, Color color, double maxWidth = 10000)
    {
        return new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(UiFont, FontStyles.Normal, weight, FontStretches.Normal),
            size,
            new SolidColorBrush(color),
            1.0)
        {
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
            MaxTextWidth = Math.Max(1, Math.Min(maxWidth, 100000)),
        };
    }

    private static bool LightTaskbar()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("SystemUsesLightTheme") is int v && v == 1;
        }
        catch
        {
            return false;
        }
    }

    private static IntPtr WndProcImpl(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        var self = instance;
        switch (msg)
        {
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

            case Win32.WM_CAPTURECHANGED when self is not null && self.pressed && l != h:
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

            case Win32.WM_RBUTTONUP when self is not null:
                if (self.hover)
                {
                    self.hover = false;
                    self.Render();
                }
                self.HoverLeft?.Invoke();
                self.RightClicked?.Invoke();
                return IntPtr.Zero;
        }

        return Win32.DefWindowProc(h, msg, w, l);
    }

    public void Dispose()
    {
        attachTimer.Stop();
        if (hwnd != IntPtr.Zero)
            Win32.DestroyWindow(hwnd);
        hwnd = IntPtr.Zero;
        instance = null;
    }
}
