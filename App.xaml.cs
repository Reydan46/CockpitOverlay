using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CockpitOverlay.Core;
using CockpitOverlay.Native;
using CockpitOverlay.UI;
using CockpitOverlay.Widget;
using Microsoft.Win32;

namespace CockpitOverlay;

public partial class App : Application
{
    private const string InstanceName = "CockpitOverlay.SingleInstance";

    private Mutex? mutex;
    private EventWaitHandle? wakeEvent;
    private OverlayConfig config = new();
    private string configPath = string.Empty;
    private QuotaMonitorService? monitor;
    private ActiveSessionContextMonitor? contextMonitor;
    private readonly Dictionary<string, TaskbarWidget> widgets = new(StringComparer.OrdinalIgnoreCase);
    private TaskbarWidget? hoverWidget;
    private QuotaPopupWindow? popup;
    private TokenUsageWindow? tokenWindow;
    private readonly TokenUsageScanner tokenScanner = new();
    private TrayIcon? tray;

    private DispatcherTimer? openHoverTimer;
    private DispatcherTimer? closeHoverTimer;
    private DispatcherTimer? uiTickTimer;
    private DispatcherTimer? displaySyncTimer;
    private bool autostartEnabled;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        mutex = new Mutex(true, InstanceName, out bool isFirst);
        if (!isFirst)
        {
            try { EventWaitHandle.OpenExisting(InstanceName + ".Wake").Set(); } catch { }
            Shutdown();
            return;
        }

        wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + ".Wake");
        new Thread(() =>
        {
            while (wakeEvent.WaitOne())
                Dispatcher.BeginInvoke(() => TogglePopupFromTrayOrWidget());
        })
        { IsBackground = true }.Start();

        DispatcherUnhandledException += (_, ex) =>
        {
            try
            {
                File.AppendAllText(
                    Path.Combine(AppContext.BaseDirectory, "cockpit-overlay-error.log"),
                    $"{DateTime.Now:s} {ex.Exception}\n\n");
            }
            catch { }

            MessageBox.Show(ex.Exception.Message, "CockpitOverlay: Error", MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };

        configPath = Path.Combine(AppContext.BaseDirectory, "cockpit-overlay.json");
        config = OverlayConfig.Load(configPath);
        autostartEnabled = OverlayConfig.IsAutostartEnabled();

        monitor = new QuotaMonitorService(
            () => config.CockpitDataDir,
            () => config.PollIntervalSeconds,
            () => config.SwitchPlatform);
        monitor.SnapshotChanged += _ => Dispatcher.BeginInvoke(RefreshViews);
        monitor.RefreshingChanged += _ => Dispatcher.BeginInvoke(RefreshViews);
        monitor.SwitchingChanged += () => Dispatcher.BeginInvoke(RefreshViews);

        contextMonitor = new ActiveSessionContextMonitor(
            () => config.AntigravityDataDir,
            () => config.AntigravityCliDataDir);
        contextMonitor.ContextChanged += _ => Dispatcher.BeginInvoke(RefreshViews);

        openHoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        openHoverTimer.Tick += (_, _) =>
        {
            openHoverTimer.Stop();
            if (tray?.IsMenuOpen == true) return;
            ShowPopup(hoverWidget);
        };

        closeHoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        closeHoverTimer.Tick += (_, _) =>
        {
            closeHoverTimer.Stop();
            if (!IsCursorOverWidgetOrPopup())
                HidePopup();
        };

        uiTickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        uiTickTimer.Tick += (_, _) => RefreshViews();
        uiTickTimer.Start();

        displaySyncTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        displaySyncTimer.Tick += (_, _) => SyncWidgets();
        displaySyncTimer.Start();

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        tray = new TrayIcon();
        tray.TogglePopup += TogglePopupFromTrayOrWidget;
        tray.OpenTokenUsage += OpenTokenUsageDashboard;
        tray.ForceRefresh += () => _ = monitor.RefreshAsync(forceRefresh: true);
        tray.ToggleWidget += () =>
        {
            config.WidgetEnabled = !config.WidgetEnabled;
            if (config.WidgetEnabled && config.WidgetDisplays is { Count: 0 })
                config.WidgetDisplays = null;
            config.Save(configPath);
            SyncWidgets();
            RefreshViews();
        };
        tray.DisplayToggled += (deviceName, enabled) =>
        {
            var taskbars = TaskbarDiscovery.GetTaskbars();
            config.SetDisplayEnabled(
                deviceName,
                enabled,
                taskbars.Select(t => (t.DeviceName, t.IsPrimary)));
            if (enabled && !config.WidgetEnabled)
                config.WidgetEnabled = true;
            config.Save(configPath);
            SyncWidgets();
            RefreshViews();
        };
        tray.TogglePin += () =>
        {
            config.WidgetPinned = !config.WidgetPinned;
            config.Save(configPath);
            foreach (var w in widgets.Values)
                w.Pinned = config.WidgetPinned;
            RefreshViews();
        };
        tray.ToggleContextBar += () =>
        {
            config.ContextBar = !config.ContextBar;
            config.Save(configPath);
            foreach (var w in widgets.Values)
                w.ShowContextBar = config.ContextBar;
            RefreshViews();
        };
        tray.ToggleColorLevels += () =>
        {
            config.ColorLevels = !config.ColorLevels;
            config.Save(configPath);
            foreach (var w in widgets.Values)
                w.ColorLevels = config.ColorLevels;
            RefreshViews();
        };
        tray.WidgetStyleSelected += style =>
        {
            var normalized = OverlayConfig.NormalizeWidgetStyle(style);
            if (string.Equals(config.WidgetStyle, normalized, StringComparison.Ordinal))
                return;
            config.WidgetStyle = normalized;
            config.Save(configPath);
            foreach (var w in widgets.Values)
                w.WidgetStyle = config.WidgetStyle;
            RefreshViews();
        };
        tray.ToggleShowIcon += () =>
        {
            config.WidgetShowIcon = !config.WidgetShowIcon;
            config.Save(configPath);
            foreach (var w in widgets.Values)
                w.ShowIcon = config.WidgetShowIcon;
            RefreshViews();
        };
        tray.ToggleShowBarLabels += () =>
        {
            config.WidgetShowBarLabels = !config.WidgetShowBarLabels;
            config.Save(configPath);
            foreach (var w in widgets.Values)
                w.ShowBarLabels = config.WidgetShowBarLabels;
            RefreshViews();
        };
        tray.WidgetFontSelected += font =>
        {
            config.WidgetFont = string.IsNullOrWhiteSpace(font) ? null : font.Trim();
            config.Save(configPath);
            foreach (var w in widgets.Values)
                w.WidgetFont = config.WidgetFont;
            RefreshViews();
        };
        tray.ToggleAutostart += () =>
        {
            var next = !autostartEnabled;
            if (OverlayConfig.SetAutostart(next))
                autostartEnabled = next;
            RefreshViews();
        };
        tray.MenuOpened += () =>
        {
            openHoverTimer?.Stop();
            HidePopup();
            RefreshTrayDisplays();
        };
        tray.Exit += Quit;

        SyncWidgets();
        RefreshViews();
        monitor.Start();
        contextMonitor.Start();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            SyncWidgets();
            RefreshViews();
        });
    }

    private void RefreshTrayDisplays()
    {
        if (tray is null) return;
        var taskbars = TaskbarDiscovery.GetTaskbars();
        tray.UpdateDisplays(
            taskbars,
            t => config.WidgetEnabled && config.IsDisplayEnabled(t.DeviceName, t.IsPrimary));
    }

    private void SyncWidgets()
    {
        if (!config.WidgetEnabled)
        {
            if (widgets.Count > 0)
            {
                openHoverTimer?.Stop();
                HidePopup();
                foreach (var w in widgets.Values)
                    w.Dispose();
                widgets.Clear();
                hoverWidget = null;
            }
            return;
        }

        var taskbars = TaskbarDiscovery.GetTaskbars();
        var activeDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var target in taskbars)
        {
            if (!config.IsDisplayEnabled(target.DeviceName, target.IsPrimary))
                continue;

            activeDevices.Add(target.DeviceName);
            if (widgets.TryGetValue(target.DeviceName, out var existing))
            {
                existing.UpdateTarget(target);
            }
            else
            {
                var created = CreateWidget(target);
                widgets[target.DeviceName] = created;
                if (monitor is not null)
                    created.Update(monitor.Current, contextMonitor?.Current);
            }
        }

        var toRemove = widgets.Keys.Where(k => !activeDevices.Contains(k)).ToList();
        foreach (var key in toRemove)
        {
            var w = widgets[key];
            if (ReferenceEquals(hoverWidget, w))
            {
                hoverWidget = null;
                openHoverTimer?.Stop();
                HidePopup();
            }
            w.Dispose();
            widgets.Remove(key);
        }
    }

    private TaskbarWidget CreateWidget(TaskbarTarget target)
    {
        var w = new TaskbarWidget(target)
        {
            Offset = config.GetDisplayOffset(target.DeviceName, target.IsPrimary),
            Pinned = config.WidgetPinned,
            ColorLevels = config.ColorLevels,
            ShowContextBar = config.ContextBar,
            WidgetStyle = config.WidgetStyle,
            ShowIcon = config.WidgetShowIcon,
            ShowBarLabels = config.WidgetShowBarLabels,
            WidgetFont = config.WidgetFont,
        };
        w.Moved += () =>
        {
            config.SetDisplayOffset(w.DeviceName, w.IsPrimary, w.Offset);
            config.Save(configPath);
        };
        w.Clicked += OpenTokenUsageDashboard;
        w.RightMouseDown += () =>
        {
            openHoverTimer?.Stop();
            HidePopup();
        };
        w.RightClicked += () =>
        {
            openHoverTimer?.Stop();
            HidePopup();
            tray?.ShowMenu();
        };
        w.HoverEntered += () =>
        {
            if (tray?.IsMenuOpen == true) return;
            hoverWidget = w;
            closeHoverTimer?.Stop();
            if (popup is { IsVisible: true })
                ShowPopup(w);
            else
                openHoverTimer?.Start();
        };
        w.HoverLeft += () =>
        {
            if (ReferenceEquals(hoverWidget, w))
                hoverWidget = null;
            openHoverTimer?.Stop();
            ScheduleClosePopup();
        };
        return w;
    }

    private QuotaPopupWindow EnsurePopup()
    {
        if (popup is not null)
            return popup;

        var created = new QuotaPopupWindow();
        created.RefreshRequested += () =>
        {
            if (monitor is not null)
                _ = monitor.RefreshAsync(forceRefresh: true);
        };
        created.OpenTokenUsageRequested += OpenTokenUsageDashboard;
        created.SwitchAccountRequested += id =>
        {
            if (monitor is not null)
                _ = monitor.SwitchAccountAsync(id);
        };
        created.MouseEnter += (_, _) => closeHoverTimer?.Stop();
        created.MouseLeave += (_, _) => ScheduleClosePopup();
        popup = created;
        return created;
    }

    private void TogglePopupFromTrayOrWidget()
    {
        if (popup is { IsVisible: true })
            HidePopup();
        else
            ShowPopup();
    }

    private void OpenTokenUsageDashboard()
    {
        openHoverTimer?.Stop();
        HidePopup();

        if (tokenWindow is not null)
        {
            if (tokenWindow.WindowState == WindowState.Minimized)
                tokenWindow.WindowState = WindowState.Normal;
            BringWindowToFront(tokenWindow);
            _ = tokenWindow.RunScanAsync(forceRescan: false);
            return;
        }

        tokenWindow = new TokenUsageWindow(
            tokenScanner,
            () => config.AntigravityDataDir,
            () => config.AntigravityCliDataDir,
            config.DashboardZoom);
        tokenWindow.ZoomChanged += z =>
        {
            config.DashboardZoom = z;
            config.Save(configPath);
        };
        tokenWindow.Closed += (_, _) =>
        {
            tokenWindow = null;
            ReclaimDashboardMemory();
        };
        tokenWindow.Show();
        BringWindowToFront(tokenWindow);
    }

    private void ReclaimDashboardMemory()
    {
        tokenScanner.ReleaseMemoryCache();
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            if (tokenWindow is not null)
                return;

            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            Win32.TrimWorkingSet();
        });
    }

    private static void BringWindowToFront(Window win)
    {
        win.Topmost = true;
        win.Activate();
        win.Topmost = false;
        win.Focus();
    }

    private void ShowPopup(TaskbarWidget? anchor = null)
    {
        if (monitor is null) return;
        if (tray?.IsMenuOpen == true) return;

        var p = EnsurePopup();
        p.UpdateView(
            monitor.Current,
            monitor.IsRefreshing,
            monitor.SwitchingAccountId,
            monitor.LastErrorMessage,
            config.ColorLevels,
            contextMonitor?.Current,
            config.ContextBar);

        var targetWidget = anchor ?? hoverWidget ?? FindWidgetForCursorOrPrimary();
        Win32.RECT anchorRect;
        double anchorScale;

        if (targetWidget is not null && targetWidget.Visible)
        {
            anchorRect = targetWidget.ScreenRect;
            anchorScale = targetWidget.CurrentScale;
        }
        else
        {
            Win32.GetCursorPos(out var pt);
            anchorRect = new Win32.RECT { Left = pt.X - 10, Top = pt.Y - 10, Right = pt.X + 10, Bottom = pt.Y + 10 };
            anchorScale = 1.0;
        }

        p.PositionAbove(anchorRect, anchorScale);

        if (!p.IsVisible)
        {
            p.Show();
            p.PositionAbove(anchorRect, anchorScale);
        }
    }

    private TaskbarWidget? FindWidgetForCursorOrPrimary()
    {
        if (widgets.Count == 0) return null;

        if (Win32.GetCursorPos(out var pt))
        {
            var underCursor = widgets.Values.FirstOrDefault(w => w.Visible && w.ScreenRect.Contains(pt.X, pt.Y));
            if (underCursor is not null)
                return underCursor;

            if (Win32.TryGetMonitorDeviceName(pt, out var cursorDevice))
            {
                var onSameScreen = widgets.Values.FirstOrDefault(w =>
                    w.Visible && string.Equals(w.DeviceName, cursorDevice, StringComparison.OrdinalIgnoreCase));
                if (onSameScreen is not null)
                    return onSameScreen;
            }
        }

        return widgets.Values.FirstOrDefault(w => w.Visible && w.IsPrimary)
            ?? widgets.Values.FirstOrDefault(w => w.Visible);
    }

    private void HidePopup()
    {
        closeHoverTimer?.Stop();
        if (popup is not null && popup.IsVisible)
            popup.Hide();
    }

    private void ScheduleClosePopup()
    {
        if (popup is null || !popup.IsVisible) return;
        closeHoverTimer?.Stop();
        closeHoverTimer?.Start();
    }

    private bool IsCursorOverWidgetOrPopup()
    {
        if (!Win32.GetCursorPos(out var pt))
            return false;

        foreach (var w in widgets.Values)
        {
            if (w.Visible && w.ScreenRect.Contains(pt.X, pt.Y))
                return true;
        }

        return popup is not null && popup.IsScreenPointInside(pt.X, pt.Y);
    }

    private void RefreshViews()
    {
        if (monitor is null) return;
        var snap = monitor.Current;
        var ctx = contextMonitor?.Current;

        foreach (var w in widgets.Values)
            w.Update(snap, ctx);

        if (popup is not null && popup.IsVisible)
            popup.UpdateView(
                snap,
                monitor.IsRefreshing,
                monitor.SwitchingAccountId,
                monitor.LastErrorMessage,
                config.ColorLevels,
                ctx,
                config.ContextBar);

        tray?.UpdateState(
            snap,
            monitor.IsRefreshing,
            config.WidgetEnabled && widgets.Count > 0,
            config.WidgetPinned,
            config.ContextBar,
            config.ColorLevels,
            autostartEnabled,
            config.WidgetStyle,
            config.WidgetShowIcon,
            config.WidgetShowBarLabels,
            config.WidgetFont);
    }

    private void Quit()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        openHoverTimer?.Stop();
        closeHoverTimer?.Stop();
        uiTickTimer?.Stop();
        displaySyncTimer?.Stop();

        foreach (var w in widgets.Values)
            w.Dispose();
        widgets.Clear();
        hoverWidget = null;
        tray?.Dispose();
        tray = null;
        tokenWindow?.Close();
        tokenWindow = null;
        popup?.Close();
        popup = null;
        contextMonitor?.Dispose();
        contextMonitor = null;
        monitor?.Dispose();
        monitor = null;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        foreach (var w in widgets.Values)
            w.Dispose();
        widgets.Clear();
        tray?.Dispose();
        contextMonitor?.Dispose();
        monitor?.Dispose();
        wakeEvent?.Dispose();
        mutex?.Dispose();
        base.OnExit(e);
    }
}
