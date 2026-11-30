using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using CockpitOverlay.Core;

namespace CockpitOverlay.Widget;

public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon icon;
    private readonly ToolStripMenuItem accountItem;
    private readonly ToolStripMenuItem quotaItem;
    private readonly ToolStripMenuItem tokenUsageItem;
    private readonly ToolStripMenuItem refreshItem;
    private readonly ToolStripMenuItem widgetItem;
    private readonly ToolStripMenuItem displaysItem;
    private readonly ToolStripMenuItem pinItem;
    private readonly ToolStripMenuItem contextBarItem;
    private readonly ToolStripMenuItem colorItem;
    private readonly ToolStripMenuItem autostartItem;
    private readonly NativeWindow anchor = new();

    public bool IsMenuOpen { get; private set; }

    public event Action? TogglePopup;
    public event Action? OpenTokenUsage;
    public event Action? ForceRefresh;
    public event Action? ToggleWidget;
    public event Action<string, bool>? DisplayToggled;
    public event Action? TogglePin;
    public event Action? ToggleContextBar;
    public event Action? ToggleColorLevels;
    public event Action? ToggleAutostart;
    public event Action? Exit;
    public event Action? MenuOpened;
    public event Action? MenuClosed;

    public TrayIcon()
    {
        var menu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = true,
            RenderMode = ToolStripRenderMode.System,
        };

        var versionItem = new ToolStripMenuItem($"CockpitOverlay v{AppVersion.DisplayVersion}") { Enabled = false };
        accountItem = new ToolStripMenuItem("Antigravity: —") { Enabled = false };
        quotaItem = new ToolStripMenuItem("Quotas: —") { Enabled = false };
        tokenUsageItem = new ToolStripMenuItem("Token usage…", null, (_, _) => OpenTokenUsage?.Invoke());
        refreshItem = new ToolStripMenuItem("Refresh quotas", null, (_, _) => ForceRefresh?.Invoke());
        widgetItem = new ToolStripMenuItem("Taskbar widget", null, (_, _) => ToggleWidget?.Invoke())
        {
            CheckOnClick = false,
        };
        displaysItem = new ToolStripMenuItem("Displays");
        if (displaysItem.DropDown is ToolStripDropDownMenu dd)
        {
            dd.ShowImageMargin = false;
            dd.ShowCheckMargin = true;
            dd.RenderMode = ToolStripRenderMode.System;
        }
        pinItem = new ToolStripMenuItem("Pin position", null, (_, _) => TogglePin?.Invoke())
        {
            CheckOnClick = false,
        };
        contextBarItem = new ToolStripMenuItem("Context bar", null, (_, _) => ToggleContextBar?.Invoke())
        {
            CheckOnClick = false,
        };
        colorItem = new ToolStripMenuItem("Color levels", null, (_, _) => ToggleColorLevels?.Invoke())
        {
            CheckOnClick = false,
        };
        autostartItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleAutostart?.Invoke())
        {
            CheckOnClick = false,
        };

        menu.Items.Add(versionItem);
        menu.Items.Add(accountItem);
        menu.Items.Add(quotaItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(tokenUsageItem);
        menu.Items.Add(refreshItem);
        menu.Items.Add(widgetItem);
        menu.Items.Add(displaysItem);
        menu.Items.Add(pinItem);
        menu.Items.Add(contextBarItem);
        menu.Items.Add(colorItem);
        menu.Items.Add(autostartItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Exit?.Invoke());

        menu.Opening += (_, _) =>
        {
            IsMenuOpen = true;
            MenuOpened?.Invoke();
        };

        menu.Closed += (_, _) =>
        {
            IsMenuOpen = false;
            MenuClosed?.Invoke();
            if (anchor.Handle != IntPtr.Zero)
                PostMessage(anchor.Handle, 0, IntPtr.Zero, IntPtr.Zero);
        };

        icon = new NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = $"CockpitOverlay v{AppVersion.DisplayVersion}",
            Visible = true,
            ContextMenuStrip = menu,
        };
        icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                TogglePopup?.Invoke();
        };
    }

    public void UpdateDisplays(IReadOnlyList<TaskbarTarget> taskbars, Func<TaskbarTarget, bool> isEnabled)
    {
        displaysItem.DropDownItems.Clear();

        if (taskbars.Count == 0)
        {
            displaysItem.DropDownItems.Add(new ToolStripMenuItem("No taskbars found") { Enabled = false });
            return;
        }

        foreach (var tb in taskbars)
        {
            bool enabled = isEnabled(tb);
            string device = tb.DeviceName;
            var item = new ToolStripMenuItem(tb.DisplayLabel.Replace("&", "&&"), null, (_, _) =>
            {
                DisplayToggled?.Invoke(device, !enabled);
            })
            {
                Checked = enabled,
                CheckOnClick = false,
            };
            displaysItem.DropDownItems.Add(item);
        }
    }

    public void UpdateState(
        OverlaySnapshot snapshot,
        bool isRefreshing,
        bool widgetOn,
        bool pinned,
        bool contextBar,
        bool colorLevels,
        bool autostart)
    {
        widgetItem.Checked = widgetOn;
        pinItem.Checked = pinned;
        pinItem.Enabled = widgetOn;
        contextBarItem.Checked = contextBar;
        colorItem.Checked = colorLevels;
        autostartItem.Checked = autostart;
        refreshItem.Enabled = snapshot.State == ConnectionState.Connected && !isRefreshing;

        if (snapshot.State != ConnectionState.Connected)
        {
            accountItem.Text = "Antigravity: offline";
            quotaItem.Text = (snapshot.StatusMessage ?? "Waiting for Cockpit Tools").Replace("&", "&&");
            icon.Text = TruncateTooltip($"CockpitOverlay v{AppVersion.DisplayVersion} — {snapshot.StatusMessage ?? "offline"}");
            return;
        }

        if (snapshot.ActiveAccount is { } active)
        {
            var tier = string.IsNullOrWhiteSpace(active.SubscriptionTier) ? "" : $" [{active.SubscriptionTier}]";
            accountItem.Text = $"{active.Email}{tier}".Replace("&", "&&");

            var now = DateTimeOffset.UtcNow;
            var s5 = active.FiveHour is { } fh
                ? $"5h: {fh.Percentage}% ({ResetTimeFormatter.FormatCompact(fh.ResetAt, now)})"
                : "5h: —";
            var sW = active.Weekly is { } wk
                ? $"Week: {wk.Percentage}% ({ResetTimeFormatter.FormatCompact(wk.ResetAt, now)})"
                : "Week: —";

            quotaItem.Text = $"{s5}  •  {sW}".Replace("&", "&&");
            icon.Text = TruncateTooltip($"{active.Email}\n{s5} | {sW}");
        }
        else
        {
            accountItem.Text = "Antigravity: no accounts";
            quotaItem.Text = "Quotas: —";
            icon.Text = "CockpitOverlay — no accounts";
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

    [DllImport("user32")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

    public static Icon LoadAppIcon()
    {
        try
        {
            var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (res?.Stream is { } stream)
            {
                using (stream)
                {
                    return new Icon(stream, SystemInformation.SmallIconSize);
                }
            }
        }
        catch { }

        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe))
            {
                var associated = Icon.ExtractAssociatedIcon(exe);
                if (associated is not null)
                    return associated;
            }
        }
        catch { }

        return (Icon)SystemIcons.Application.Clone();
    }

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
        anchor.DestroyHandle();
    }
}
