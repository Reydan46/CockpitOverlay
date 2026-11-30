using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using CockpitOverlay.Core;
using CockpitOverlay.Native;
using CockpitOverlay.UI;
using CockpitOverlay.Widget;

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
    private TaskbarWidget? widget;
    private QuotaPopupWindow? popup;
    private TokenUsageWindow? tokenWindow;
    private readonly TokenUsageScanner tokenScanner = new();
    private TrayIcon? tray;

    private DispatcherTimer? openHoverTimer;
    private DispatcherTimer? closeHoverTimer;
    private DispatcherTimer? uiTickTimer;
    private bool autostartEnabled;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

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

        popup = new QuotaPopupWindow();
        popup.RefreshRequested += () => _ = monitor.RefreshAsync(forceRefresh: true);
        popup.OpenTokenUsageRequested += OpenTokenUsageDashboard;
        popup.SwitchAccountRequested += id => _ = monitor.SwitchAccountAsync(id);
        popup.MouseEnter += (_, _) => closeHoverTimer?.Stop();
        popup.MouseLeave += (_, _) => ScheduleClosePopup();

        openHoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        openHoverTimer.Tick += (_, _) =>
        {
            openHoverTimer.Stop();
            if (tray?.IsMenuOpen == true) return;
            ShowPopup();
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

        tray = new TrayIcon();
        tray.TogglePopup += TogglePopupFromTrayOrWidget;
        tray.OpenTokenUsage += OpenTokenUsageDashboard;
        tray.ForceRefresh += () => _ = monitor.RefreshAsync(forceRefresh: true);
        tray.ToggleWidget += () =>
        {
            config.WidgetEnabled = widget is null;
            config.Save(configPath);
            SetWidget(config.WidgetEnabled);
        };
        tray.TogglePin += () =>
        {
            config.WidgetPinned = !config.WidgetPinned;
            config.Save(configPath);
            if (widget is not null)
                widget.Pinned = config.WidgetPinned;
            RefreshViews();
        };
        tray.ToggleContextBar += () =>
        {
            config.ContextBar = !config.ContextBar;
            config.Save(configPath);
            if (widget is not null)
                widget.ShowContextBar = config.ContextBar;
            RefreshViews();
        };
        tray.ToggleColorLevels += () =>
        {
            config.ColorLevels = !config.ColorLevels;
            config.Save(configPath);
            if (widget is not null)
                widget.ColorLevels = config.ColorLevels;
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
        };
        tray.Exit += Quit;

        SetWidget(config.WidgetEnabled);
        RefreshViews();
        monitor.Start();
        contextMonitor.Start();
    }

    private void SetWidget(bool enabled)
    {
        if (enabled && widget is null)
        {
            widget = new TaskbarWidget
            {
                Offset = config.WidgetOffset,
                Pinned = config.WidgetPinned,
                ColorLevels = config.ColorLevels,
                ShowContextBar = config.ContextBar,
            };
            widget.Moved += () =>
            {
                if (widget is null) return;
                config.WidgetOffset = widget.Offset;
                config.Save(configPath);
            };
            widget.Clicked += OpenTokenUsageDashboard;
            widget.RightMouseDown += () =>
            {
                openHoverTimer?.Stop();
                HidePopup();
            };
            widget.RightClicked += () =>
            {
                openHoverTimer?.Stop();
                HidePopup();
                tray?.ShowMenu();
            };
            widget.HoverEntered += () =>
            {
                if (tray?.IsMenuOpen == true) return;
                closeHoverTimer?.Stop();
                if (popup is not null && !popup.IsVisible)
                    openHoverTimer?.Start();
            };
            widget.HoverLeft += () =>
            {
                openHoverTimer?.Stop();
                ScheduleClosePopup();
            };
        }
        else if (!enabled && widget is not null)
        {
            openHoverTimer?.Stop();
            HidePopup();
            widget.Dispose();
            widget = null;
        }

        RefreshViews();
    }

    private void TogglePopupFromTrayOrWidget()
    {
        if (popup is null) return;
        if (popup.IsVisible)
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
        tokenWindow.Closed += (_, _) => tokenWindow = null;
        tokenWindow.Show();
        BringWindowToFront(tokenWindow);
    }

    private static void BringWindowToFront(Window win)
    {
        win.Topmost = true;
        win.Activate();
        win.Topmost = false;
        win.Focus();
    }

    private void ShowPopup()
    {
        if (popup is null || monitor is null) return;
        if (tray?.IsMenuOpen == true) return;

        popup.UpdateView(
            monitor.Current,
            monitor.IsRefreshing,
            monitor.SwitchingAccountId,
            monitor.LastErrorMessage,
            config.ColorLevels,
            contextMonitor?.Current,
            config.ContextBar);

        if (widget is not null && widget.Visible)
        {
            popup.PositionAbove(widget.ScreenRect, widget.CurrentScale);
        }
        else
        {
            Win32.GetCursorPos(out var pt);
            var rect = new Win32.RECT { Left = pt.X - 10, Top = pt.Y - 10, Right = pt.X + 10, Bottom = pt.Y + 10 };
            popup.PositionAbove(rect, 1.0);
        }

        if (!popup.IsVisible)
            popup.Show();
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

        if (widget is not null && widget.Visible && widget.ScreenRect.Contains(pt.X, pt.Y))
            return true;

        return popup is not null && popup.IsScreenPointInside(pt.X, pt.Y);
    }

    private void RefreshViews()
    {
        if (monitor is null) return;
        var snap = monitor.Current;
        var ctx = contextMonitor?.Current;

        widget?.Update(snap, ctx);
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
            widget is not null,
            config.WidgetPinned,
            config.ContextBar,
            config.ColorLevels,
            autostartEnabled);
    }

    private void Quit()
    {
        openHoverTimer?.Stop();
        closeHoverTimer?.Stop();
        uiTickTimer?.Stop();

        widget?.Dispose();
        widget = null;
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
        widget?.Dispose();
        tray?.Dispose();
        contextMonitor?.Dispose();
        monitor?.Dispose();
        wakeEvent?.Dispose();
        mutex?.Dispose();
        base.OnExit(e);
    }
}
