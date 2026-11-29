using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using CockpitOverlay.Core;

namespace CockpitOverlay.Widget;

public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon icon;
    private readonly ToolStripMenuItem accountItem;
    private readonly ToolStripMenuItem quotaItem;
    private readonly ToolStripMenuItem refreshItem;
    private readonly ToolStripMenuItem widgetItem;
    private readonly ToolStripMenuItem pinItem;
    private readonly ToolStripMenuItem autostartItem;
    private readonly NativeWindow anchor = new();

    public event Action? TogglePopup;
    public event Action? ForceRefresh;
    public event Action? ToggleWidget;
    public event Action? TogglePin;
    public event Action? ToggleAutostart;
    public event Action? Exit;

    public TrayIcon()
    {
        var menu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            RenderMode = ToolStripRenderMode.System,
        };

        accountItem = new ToolStripMenuItem("Antigravity: —") { Enabled = false };
        quotaItem = new ToolStripMenuItem("Квоты: —") { Enabled = false };
        refreshItem = new ToolStripMenuItem("Обновить квоты", null, (_, _) => ForceRefresh?.Invoke());
        widgetItem = new ToolStripMenuItem("Виджет на панели задач", null, (_, _) => ToggleWidget?.Invoke())
        {
            CheckOnClick = false,
        };
        pinItem = new ToolStripMenuItem("Закрепить на месте", null, (_, _) => TogglePin?.Invoke())
        {
            CheckOnClick = false,
        };
        autostartItem = new ToolStripMenuItem("Автозапуск с Windows", null, (_, _) => ToggleAutostart?.Invoke())
        {
            CheckOnClick = false,
        };

        menu.Items.Add(accountItem);
        menu.Items.Add(quotaItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(refreshItem);
        menu.Items.Add(widgetItem);
        menu.Items.Add(pinItem);
        menu.Items.Add(autostartItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => Exit?.Invoke());

        menu.Closed += (_, _) =>
        {
            if (anchor.Handle != IntPtr.Zero)
                PostMessage(anchor.Handle, 0, IntPtr.Zero, IntPtr.Zero);
        };

        icon = new NotifyIcon
        {
            Icon = MakeIcon(),
            Text = "CockpitOverlay",
            Visible = true,
            ContextMenuStrip = menu,
        };
        icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                TogglePopup?.Invoke();
        };
    }

    public void UpdateState(
        OverlaySnapshot snapshot,
        bool isRefreshing,
        bool widgetOn,
        bool pinned,
        bool autostart)
    {
        widgetItem.Checked = widgetOn;
        pinItem.Checked = pinned;
        pinItem.Enabled = widgetOn;
        autostartItem.Checked = autostart;
        refreshItem.Enabled = snapshot.State == ConnectionState.Connected && !isRefreshing;

        if (snapshot.State != ConnectionState.Connected)
        {
            accountItem.Text = "Antigravity: нет связи";
            quotaItem.Text = (snapshot.StatusMessage ?? "Ожидание Cockpit Tools").Replace("&", "&&");
            icon.Text = TruncateTooltip($"CockpitOverlay — {snapshot.StatusMessage ?? "нет связи"}");
            return;
        }

        if (snapshot.ActiveAccount is { } active)
        {
            var tier = string.IsNullOrWhiteSpace(active.SubscriptionTier) ? "" : $" [{active.SubscriptionTier}]";
            accountItem.Text = $"{active.Email}{tier}".Replace("&", "&&");

            var now = DateTimeOffset.UtcNow;
            var s5 = active.FiveHour is { } fh
                ? $"5ч: {fh.Percentage}% ({ResetTimeFormatter.FormatCompact(fh.ResetAt, now)})"
                : "5ч: —";
            var sW = active.Weekly is { } wk
                ? $"Нед: {wk.Percentage}% ({ResetTimeFormatter.FormatCompact(wk.ResetAt, now)})"
                : "Нед: —";

            quotaItem.Text = $"{s5}  •  {sW}".Replace("&", "&&");
            icon.Text = TruncateTooltip($"{active.Email}\n{s5} | {sW}");
        }
        else
        {
            accountItem.Text = "Antigravity: нет аккаунтов";
            quotaItem.Text = "Квоты: —";
            icon.Text = "CockpitOverlay — нет аккаунтов";
        }
    }

    public void ShowMenu()
    {
        if (anchor.Handle == IntPtr.Zero)
            anchor.CreateHandle(new CreateParams());
        SetForegroundWindow(anchor.Handle);
        icon.ContextMenuStrip?.Show(Cursor.Position);
    }

    private static string TruncateTooltip(string text) =>
        text.Length > 127 ? text[..127] : text;

    [DllImport("user32")] private static extern bool DestroyIcon(IntPtr h);
    [DllImport("user32")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

    public static Icon MakeIcon(int size = 32)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = size / 32f;
            using var bg = new LinearGradientBrush(
                new RectangleF(0, 0, size, size),
                Color.FromArgb(0x5B, 0x7C, 0xFA),
                Color.FromArgb(0x2D, 0xD4, 0xBF),
                45f);

            using (var p = new GraphicsPath())
            {
                float r = 8 * s;
                float w = size - 1;
                p.AddArc(0, 0, r, r, 180, 90);
                p.AddArc(w - r, 0, r, r, 270, 90);
                p.AddArc(w - r, w - r, r, r, 0, 90);
                p.AddArc(0, w - r, r, r, 90, 90);
                p.CloseFigure();
                g.FillPath(bg, p);
            }

            // Two horizontal quota bars representing 5h and Weekly windows.
            using var track = new SolidBrush(Color.FromArgb(90, 255, 255, 255));
            using var white = new SolidBrush(Color.White);
            float x0 = 6.5f * s;
            float barW = 19f * s;
            float barH = 4.5f * s;
            float rBar = 2.2f * s;

            DrawRoundBar(g, track, x0, 9.5f * s, barW, barH, rBar);
            DrawRoundBar(g, white, x0, 9.5f * s, barW * 0.80f, barH, rBar);

            DrawRoundBar(g, track, x0, 18f * s, barW, barH, rBar);
            DrawRoundBar(g, white, x0, 18f * s, barW * 0.52f, barH, rBar);
        }

        var h = bmp.GetHicon();
        var ico = (Icon)Icon.FromHandle(h).Clone();
        DestroyIcon(h);
        return ico;
    }

    private static void DrawRoundBar(Graphics g, Brush brush, float x, float y, float w, float h, float r)
    {
        if (w <= 0) return;
        float d = Math.Min(r * 2, Math.Min(w, h));
        using var p = new GraphicsPath();
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        g.FillPath(brush, p);
    }

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
        anchor.DestroyHandle();
    }
}
