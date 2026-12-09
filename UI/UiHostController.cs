using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CockpitOverlay.Core;
using CockpitOverlay.Native;

namespace CockpitOverlay.UI;

/// <summary>
/// Coordinates on-demand WPF UI windows (<c>--ui-host</c>) driven by the resident Rust host
/// over a local Named Pipe, exiting when windows close or the popup idles out.
/// </summary>
public sealed class UiHostController : IDisposable
{
    private readonly Application app;
    private readonly UiHostOptions options;
    private readonly TokenUsageScanner tokenScanner = new(ResolveStableTokenCachePath("token-usage-cache.json"));
    private readonly CodexTokenUsageScanner codexTokenScanner = new(ResolveStableTokenCachePath("token-usage-cache-codex.json"));
    private readonly ClaudeTokenUsageScanner claudeTokenScanner = new(ResolveStableTokenCachePath("token-usage-cache-claude.json"));
    private readonly PiTokenUsageScanner piTokenScanner = new(ResolveStableTokenCachePath("token-usage-cache-pi.json"));
    private readonly DispatcherTimer idleExitTimer;
    private readonly DispatcherTimer configSaveTimer;
    private readonly CancellationTokenSource cts = new();

    private OverlayConfig config = new();
    private UiHostPipeClient? pipeClient;

    private QuotaPopupWindow? popup;
    private WidgetAppearanceWindow? appearanceWindow;
    private TokenUsageWindow? tokenWindow;

    private OverlaySnapshot cachedSnapshot = new(
        ConnectionState.Disconnected,
        null,
        null,
        null,
        null,
        Array.Empty<AccountQuotaState>());
    private bool cachedRefreshing;
    private string? cachedSwitchingAccountId;
    private string? cachedErrorMessage;
    private bool cachedColorLevels = true;
    private bool cachedShowContextBar = true;
    private ActiveSessionContext? cachedSessionContext;
    private bool? cachedAutostartEnabled;

    private bool configDirty;
    private long lastDashboardOpenedTick;
    private int shutdownStarted;
    private int disposed;

    public UiHostController(Application app, UiHostOptions options)
    {
        this.app = app;
        this.options = options;

        configSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        configSaveTimer.Tick += (_, _) => FlushConfigSave();

        idleExitTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(Math.Max(1, options.IdleExitSeconds)),
        };
        idleExitTimer.Tick += (_, _) =>
        {
            idleExitTimer.Stop();
            if (!HasVisibleWindow())
                Shutdown();
        };
    }

    public void Start()
    {
        config = OverlayConfig.Load(options.ConfigPath);
        cachedColorLevels = config.ColorLevels;
        cachedShowContextBar = config.ContextBar;

        app.DispatcherUnhandledException += (_, ex) =>
        {
            ex.Handled = true;
            Shutdown();
        };

        pipeClient = new UiHostPipeClient(options.PipeName);
        pipeClient.MessageReceived += msg => app.Dispatcher.BeginInvoke(() => HandleHostMessage(msg));
        pipeClient.Disconnected += () => app.Dispatcher.BeginInvoke(Shutdown);

        _ = ConnectPipeAsync();

        switch (options.Mode)
        {
            case "dashboard":
                OpenDashboard(reloadConfig: false);
                break;
            case "appearance":
                OpenAppearance(options.InitialAnchor);
                break;
            default:
                ShowPopup(options.InitialAnchor);
                break;
        }
    }

    private async Task ConnectPipeAsync()
    {
        var client = pipeClient;
        if (client is null)
            return;

        if (await client.ConnectAsync(3000, cts.Token).ConfigureAwait(false))
        {
            await client.SendAsync(new UiToHostMessage
            {
                Type = "hello",
                Mode = options.Mode,
            }, cts.Token).ConfigureAwait(false);
        }
        else if (Volatile.Read(ref disposed) == 0)
        {
            _ = app.Dispatcher.BeginInvoke(Shutdown);
        }
    }

    private void SendToHost(UiToHostMessage message)
    {
        var client = pipeClient;
        if (client is null || Volatile.Read(ref disposed) != 0)
            return;

        _ = client.SendAsync(message, cts.Token);
    }

    private void HandleHostMessage(HostToUiMessage msg)
    {
        if (Volatile.Read(ref shutdownStarted) != 0)
            return;

        switch (msg.Type)
        {
            case "state":
                ApplyStateFromMessage(msg);
                RefreshVisiblePopup();
                if (msg.Snapshot is not null)
                    tokenWindow?.UpdateQuotaSnapshot(cachedSnapshot);
                break;
            case "show_popup":
                ApplyStateFromMessage(msg);
                ShowPopup(msg.Anchor);
                break;
            case "hide_popup":
                HidePopup();
                break;
            case "show_dashboard":
                OpenDashboard();
                break;
            case "show_appearance":
                if (msg.AutostartEnabled.HasValue)
                    cachedAutostartEnabled = msg.AutostartEnabled.Value;
                OpenAppearance(msg.Anchor);
                break;
            case "shutdown":
                Shutdown();
                break;
        }
    }

    private void ApplyStateFromMessage(HostToUiMessage msg)
    {
        if (msg.Snapshot is not null)
            cachedSnapshot = msg.Snapshot;
        if (msg.IsRefreshing.HasValue)
            cachedRefreshing = msg.IsRefreshing.Value;
        if (msg.SwitchingAccountId is not null || msg.Snapshot is not null)
            cachedSwitchingAccountId = msg.SwitchingAccountId;
        if (msg.LastErrorMessage is not null || msg.Snapshot is not null)
            cachedErrorMessage = msg.LastErrorMessage;
        if (msg.ColorLevels.HasValue)
            cachedColorLevels = msg.ColorLevels.Value;
        if (msg.ShowContextBar.HasValue)
            cachedShowContextBar = msg.ShowContextBar.Value;
        if (msg.SessionContext is not null || msg.Snapshot is not null)
            cachedSessionContext = msg.SessionContext;
        if (msg.AutostartEnabled.HasValue)
        {
            cachedAutostartEnabled = msg.AutostartEnabled.Value;
            appearanceWindow?.SetAutostartState(cachedAutostartEnabled.Value);
        }
    }

    private void RefreshVisiblePopup()
    {
        if (popup is { IsVisible: true })
        {
            popup.UpdateView(
                cachedSnapshot,
                cachedRefreshing,
                cachedSwitchingAccountId,
                cachedErrorMessage,
                cachedColorLevels,
                cachedSessionContext,
                cachedShowContextBar);
        }
    }

    private void ShowPopup(AnchorRectDto? anchor)
    {
        idleExitTimer.Stop();

        var p = EnsurePopup();
        p.SetBackdrop(config.PopupBlurMode, config.PopupOpacity);
        p.UpdateView(
            cachedSnapshot,
            cachedRefreshing,
            cachedSwitchingAccountId,
            cachedErrorMessage,
            cachedColorLevels,
            cachedSessionContext,
            cachedShowContextBar);

        var (anchorRect, anchorScale) = ResolveAnchor(anchor ?? options.InitialAnchor);
        p.PositionAbove(anchorRect, anchorScale);

        if (!p.IsVisible)
        {
            p.Show();
            p.PositionAbove(anchorRect, anchorScale);
        }

        SendToHost(new UiToHostMessage { Type = "popup_visibility", Visible = true });
    }

    private QuotaPopupWindow EnsurePopup()
    {
        if (popup is not null)
            return popup;

        var created = new QuotaPopupWindow();
        created.SetBackdrop(config.PopupBlurMode, config.PopupOpacity);
        created.RefreshRequested += () => SendToHost(new UiToHostMessage { Type = "refresh" });
        created.SwitchAccountRequested += id => SendToHost(new UiToHostMessage { Type = "switch_account", AccountId = id });
        created.MouseEnter += (_, _) => SendToHost(new UiToHostMessage { Type = "popup_hover", Inside = true });
        created.MouseLeave += (_, _) => SendToHost(new UiToHostMessage { Type = "popup_hover", Inside = false });
        popup = created;
        return created;
    }

    private void HidePopup()
    {
        if (popup is { IsVisible: true })
        {
            popup.Hide();
            SendToHost(new UiToHostMessage { Type = "popup_visibility", Visible = false });
        }
        CheckExitOrIdle();
    }

    private static string? ResolveStableTokenCachePath(string fileName)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
            return null;

        return Path.Combine(localAppData, "CockpitOverlay", fileName);
    }

    private void OpenDashboard(bool reloadConfig = true)
    {
        idleExitTimer.Stop();

        if (tokenWindow is not null)
        {
            if (tokenWindow.WindowState == WindowState.Minimized)
                tokenWindow.WindowState = WindowState.Normal;
            BringWindowToFront(tokenWindow);
            if (Environment.TickCount64 - lastDashboardOpenedTick >= 1500)
            {
                lastDashboardOpenedTick = Environment.TickCount64;
                _ = tokenWindow.RunScanAsync(forceRescan: false);
            }
            return;
        }

        if (reloadConfig)
            config = OverlayConfig.Load(options.ConfigPath);

        lastDashboardOpenedTick = Environment.TickCount64;
        var dashboardProviders = TokenUsageProviderCatalog.CreateDefaultProviders(
            tokenScanner,
            () => config.AntigravityDataDir,
            () => config.AntigravityCliDataDir,
            codexTokenScanner,
            () => config.CodexDataDir,
            claudeTokenScanner,
            () => config.ClaudeDataDir,
            piTokenScanner,
            () => config.PiDataDir);

        tokenWindow = new TokenUsageWindow(
            dashboardProviders,
            config.DashboardZoom,
            config.DashboardProvider,
            config.Dashboard,
            getCockpitDataDir: () => config.CockpitDataDir,
            getOverlaySnapshot: () => cachedSnapshot);
        tokenWindow.ZoomChanged += z =>
        {
            var latest = OverlayConfig.Load(options.ConfigPath);
            latest.DashboardZoom = z;
            latest.Save(options.ConfigPath);
            config = latest;
            SendToHost(new UiToHostMessage { Type = "config_changed" });
        };
        tokenWindow.ProviderChanged += p =>
        {
            var latest = OverlayConfig.Load(options.ConfigPath);
            latest.DashboardProvider = OverlayConfig.FormatDashboardProvider(p);
            latest.Save(options.ConfigPath);
            config = latest;
            SendToHost(new UiToHostMessage { Type = "config_changed" });
        };
        tokenWindow.PreferencesChanged += prefs =>
        {
            var latest = OverlayConfig.Load(options.ConfigPath);
            latest.Dashboard = prefs.Clone();
            latest.Save(options.ConfigPath);
            config = latest;
            SendToHost(new UiToHostMessage { Type = "config_changed" });
        };
        tokenWindow.Closed += (_, _) =>
        {
            tokenWindow = null;
            ReleaseAllTokenScannerCaches();
            CheckExitOrIdle();
        };
        tokenWindow.Show();
        BringWindowToFront(tokenWindow);
    }

    private void ReleaseAllTokenScannerCaches()
    {
        tokenScanner.ReleaseMemoryCache();
        codexTokenScanner.ReleaseMemoryCache();
        claudeTokenScanner.ReleaseMemoryCache();
        piTokenScanner.ReleaseMemoryCache();
    }

    private void OpenAppearance(AnchorRectDto? anchor)
    {
        idleExitTimer.Stop();
        config = OverlayConfig.Load(options.ConfigPath);

        if (appearanceWindow is not null)
        {
            appearanceWindow.LoadFromConfig(config);
            if (cachedAutostartEnabled.HasValue)
                appearanceWindow.SetAutostartState(cachedAutostartEnabled.Value);
            if (appearanceWindow.WindowState == WindowState.Minimized)
                appearanceWindow.WindowState = WindowState.Normal;
            appearanceWindow.Topmost = true;
            appearanceWindow.Activate();
            appearanceWindow.Focus();
            return;
        }

        var win = new WidgetAppearanceWindow();
        win.LoadFromConfig(config);
        if (cachedAutostartEnabled.HasValue)
            win.SetAutostartState(cachedAutostartEnabled.Value);
        win.SettingsChanged += () =>
        {
            win.ApplyToConfig(config);
            config.Normalize();
            ScheduleConfigSave();
        };
        win.ResetRequested += () =>
        {
            config.ResetWidgetAppearance();
            win.LoadFromConfig(config);
            configDirty = true;
            FlushConfigSave();
        };
        win.CenterRequested += () =>
        {
            FlushConfigSave();
            SendToHost(new UiToHostMessage { Type = "center_widget" });
        };
        win.AutostartToggled += enabled =>
        {
            cachedAutostartEnabled = enabled;
            SendToHost(new UiToHostMessage { Type = "set_autostart", Enabled = enabled });
        };
        win.Closed += (_, _) =>
        {
            FlushConfigSave();
            appearanceWindow = null;
            CheckExitOrIdle();
        };

        var (anchorRect, anchorScale) = ResolveAnchor(anchor ?? options.InitialAnchor);
        appearanceWindow = win;
        win.PositionAbove(anchorRect, anchorScale);
        win.Show();
        win.PositionAbove(anchorRect, anchorScale);
        win.Topmost = true;
        win.Activate();
        win.Focus();
    }

    private void ScheduleConfigSave()
    {
        configDirty = true;
        configSaveTimer.Stop();
        configSaveTimer.Start();
    }

    private void FlushConfigSave()
    {
        configSaveTimer.Stop();
        if (!configDirty)
            return;

        configDirty = false;
        if (appearanceWindow is not null)
        {
            var latest = OverlayConfig.Load(options.ConfigPath);
            appearanceWindow.ApplyToConfig(latest);
            latest.Normalize();
            config = latest;
        }
        config.Save(options.ConfigPath);
        popup?.SetBackdrop(config.PopupBlurMode, config.PopupOpacity);
        SendToHost(new UiToHostMessage { Type = "config_changed" });
    }

    private bool HasVisibleWindow() =>
        tokenWindow is not null
        || appearanceWindow is not null
        || popup is { IsVisible: true };

    private void CheckExitOrIdle()
    {
        if (HasVisibleWindow())
        {
            idleExitTimer.Stop();
            return;
        }

        if (popup is null || options.IdleExitSeconds <= 0)
        {
            Shutdown();
            return;
        }

        idleExitTimer.Stop();
        idleExitTimer.Start();
    }

    private static (Win32.RECT Rect, double Scale) ResolveAnchor(AnchorRectDto? anchor)
    {
        if (anchor is not null)
            return (anchor.ToWin32Rect(), anchor.Scale > 0 ? anchor.Scale : 1.0);

        Win32.GetCursorPos(out var pt);
        return (
            new Win32.RECT { Left = pt.X - 10, Top = pt.Y - 10, Right = pt.X + 10, Bottom = pt.Y + 10 },
            1.0);
    }

    private static void BringWindowToFront(Window win)
    {
        win.Topmost = true;
        win.Activate();
        win.Topmost = false;
        win.Focus();
    }

    private void Shutdown()
    {
        if (Interlocked.Exchange(ref shutdownStarted, 1) != 0)
            return;

        idleExitTimer.Stop();
        FlushConfigSave();
        Dispose();
        app.Shutdown();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        configSaveTimer.Stop();
        idleExitTimer.Stop();

        try { tokenWindow?.Close(); } catch { }
        tokenWindow = null;
        try { appearanceWindow?.Close(); } catch { }
        appearanceWindow = null;
        try { popup?.Close(); } catch { }
        popup = null;

        ReleaseAllTokenScannerCaches();

        try { cts.Cancel(); } catch { }
        pipeClient?.Dispose();
        pipeClient = null;
        try { cts.Dispose(); } catch { }
    }
}
