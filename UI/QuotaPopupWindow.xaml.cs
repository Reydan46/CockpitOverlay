using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using CockpitOverlay.Core;
using CockpitOverlay.Native;

namespace CockpitOverlay.UI;

public partial class QuotaPopupWindow : Window
{
    public sealed record QuotaRowVM(
        string Label,
        double BarValue,
        Brush BarBrush,
        string PercentText,
        Brush TextBrush,
        string CountdownText,
        string Tooltip);

    public sealed record OtherAccountVM(
        string AccountId,
        string Email,
        string? BadgeText,
        Visibility BadgeVisibility,
        Brush BadgeBackground,
        Brush BadgeForeground,
        Visibility SwitchVisibility,
        bool CanSwitch,
        string SwitchText,
        IReadOnlyList<QuotaRowVM> Rows);

    private static readonly Brush GoodBrush = Freeze(Color.FromRgb(0x4A, 0xDE, 0x80));
    private static readonly Brush SkyBrush = Freeze(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly Brush WarnBrush = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly Brush BadBrush = Freeze(Color.FromRgb(0xF8, 0x71, 0x71));
    private static readonly Brush MutedBrush = Freeze(Color.FromRgb(0x9A, 0xA3, 0xB8));
    private static readonly Brush TextBrush = Freeze(Color.FromRgb(0xE7, 0xE9, 0xEE));
    private static readonly Brush AccentBrush = Freeze(Color.FromRgb(0x6E, 0x8B, 0xFF));
    private static readonly Brush AccentSoftBrush = Freeze(Color.FromArgb(0x33, 0x6E, 0x8B, 0xFF));
    private static readonly Brush WarnSoftBrush = Freeze(Color.FromArgb(0x33, 0xFB, 0xBF, 0x24));
    private static readonly Brush BadSoftBrush = Freeze(Color.FromArgb(0x33, 0xF8, 0x71, 0x71));

    private Win32.RECT lastAnchorRect;
    private double lastAnchorScale = 1.0;
    private bool hasAnchor;

    public event Action? RefreshRequested;
    public event Action? OpenTokenUsageRequested;
    public event Action<string>? SwitchAccountRequested;

    public QuotaPopupWindow()
    {
        InitializeComponent();
        SizeChanged += (_, _) =>
        {
            if (IsVisible && hasAnchor)
                ApplyPosition();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32.MakeNoActivateToolWindow(hwnd);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (IsVisible && hasAnchor)
            ApplyPosition();
    }

    public bool IsScreenPointInside(int physicalX, int physicalY)
    {
        if (!IsVisible) return false;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !Win32.GetWindowRect(hwnd, out var rect))
            return false;
        return rect.Contains(physicalX, physicalY);
    }

    public void PositionAbove(Win32.RECT widgetScreenRect, double scale)
    {
        lastAnchorRect = widgetScreenRect;
        lastAnchorScale = scale > 0 ? scale : 1.0;
        hasAnchor = true;
        ApplyPosition();
    }

    private void ApplyPosition()
    {
        double targetScale = lastAnchorScale > 0 ? lastAnchorScale : 1.0;

        double popupWPhys = (ActualWidth > 0 ? ActualWidth : 356) * targetScale;
        double popupHPhys = (ActualHeight > 0 ? ActualHeight : 220) * targetScale;

        var anchorCenter = new Win32.POINT(
            (lastAnchorRect.Left + lastAnchorRect.Right) / 2,
            (lastAnchorRect.Top + lastAnchorRect.Bottom) / 2);
        if (!Win32.TryGetMonitorWorkArea(anchorCenter, out var wa))
        {
            wa = new Win32.RECT
            {
                Left = 0,
                Top = 0,
                Right = Math.Max(1, (int)Math.Round(SystemParameters.PrimaryScreenWidth * targetScale)),
                Bottom = Math.Max(1, (int)Math.Round(SystemParameters.PrimaryScreenHeight * targetScale)),
            };
        }

        double marginPhys = 8 * targetScale;
        double leftPhys = (lastAnchorRect.Left + lastAnchorRect.Right) / 2.0 - popupWPhys / 2.0;
        leftPhys = Math.Clamp(leftPhys, wa.Left + marginPhys, Math.Max(wa.Left + marginPhys, wa.Right - popupWPhys - marginPhys));

        double topPhys = lastAnchorRect.Top - popupHPhys - marginPhys;
        if (topPhys < wa.Top + marginPhys)
        {
            // Taskbar is likely docked at the top of the monitor: place popup below widget.
            topPhys = lastAnchorRect.Bottom + marginPhys;
        }
        topPhys = Math.Clamp(topPhys, wa.Top + marginPhys, Math.Max(wa.Top + marginPhys, wa.Bottom - popupHPhys - marginPhys));

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            Win32.SetWindowPos(
                hwnd,
                IntPtr.Zero,
                (int)Math.Round(leftPhys),
                (int)Math.Round(topPhys),
                0,
                0,
                Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
            return;
        }

        var source = PresentationSource.FromVisual(this);
        double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? targetScale;
        double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? targetScale;
        if (scaleX <= 0) scaleX = targetScale;
        if (scaleY <= 0) scaleY = targetScale;

        Left = Math.Round(leftPhys / scaleX);
        Top = Math.Round(topPhys / scaleY);
    }

    public void UpdateView(
        OverlaySnapshot snapshot,
        bool isRefreshing,
        string? switchingAccountId = null,
        string? switchError = null,
        bool colorLevels = true,
        ActiveSessionContext? sessionContext = null,
        bool showContextBar = true)
    {
        var now = DateTimeOffset.UtcNow;

        RefreshButton.IsEnabled = snapshot.State == ConnectionState.Connected
            && !isRefreshing
            && switchingAccountId is null;
        StatusDot.Fill = snapshot.State switch
        {
            ConnectionState.Connected => GoodBrush,
            ConnectionState.Connecting => WarnBrush,
            ConnectionState.Disconnected => MutedBrush,
            _ => BadBrush,
        };

        ServerInfoText.Text = snapshot.State switch
        {
            ConnectionState.Connected => string.IsNullOrWhiteSpace(snapshot.ServerVersion)
                ? "Cockpit Tools"
                : $"v{snapshot.ServerVersion}",
            ConnectionState.Connecting => "connecting…",
            ConnectionState.IncompatibleVersion => "incompatible",
            ConnectionState.Unauthorized => "auth error",
            ConnectionState.Error => "error",
            _ => "offline",
        };

        if (snapshot.State != ConnectionState.Connected || snapshot.ActiveAccount is null)
        {
            ActiveCard.Visibility = Visibility.Collapsed;
            OthersSection.Visibility = Visibility.Collapsed;
            EmptyStateBox.Visibility = Visibility.Visible;

            if (snapshot.State == ConnectionState.Connected)
            {
                EmptyTitleText.Text = "No Antigravity accounts";
                EmptyBodyText.Text = "Add an account in Cockpit Tools to see quotas here.";
            }
            else
            {
                EmptyTitleText.Text = snapshot.StatusMessage ?? "Cockpit Tools is not running";
                EmptyBodyText.Text = "Start Cockpit Tools and ensure its local WebSocket server is enabled.";
            }
        }
        else
        {
            EmptyStateBox.Visibility = Visibility.Collapsed;
            ActiveCard.Visibility = Visibility.Visible;

            var active = snapshot.ActiveAccount;
            ActiveEmailText.Text = active.Email;
            ActiveEmailText.ToolTip = string.IsNullOrWhiteSpace(active.Name)
                ? active.Email
                : $"{active.Name} ({active.Email})";

            if (!string.IsNullOrWhiteSpace(active.SubscriptionTier))
            {
                ActiveTierText.Text = active.SubscriptionTier;
                ActiveTierBadge.Visibility = Visibility.Visible;
            }
            else
            {
                ActiveTierBadge.Visibility = Visibility.Collapsed;
            }

            var note = FormatAccountNote(active);
            if (note is not null)
            {
                ActiveNoteText.Text = note;
                ActiveNoteText.Visibility = Visibility.Visible;
            }
            else
            {
                ActiveNoteText.Visibility = Visibility.Collapsed;
            }

            ActiveRowsControl.ItemsSource = BuildRows(active, now, colorLevels);

            if (snapshot.OtherAccounts.Count > 0)
            {
                OthersSection.Visibility = Visibility.Visible;
                OthersHeaderText.Text = $"Other accounts ({snapshot.OtherAccounts.Count})";
                OtherAccountsControl.ItemsSource = snapshot.OtherAccounts
                    .Select(acc => ToOtherVm(acc, now, switchingAccountId, colorLevels))
                    .ToList();
            }
            else
            {
                OthersSection.Visibility = Visibility.Collapsed;
                OtherAccountsControl.ItemsSource = null;
            }
        }

        UpdateContextSection(sessionContext, showContextBar, colorLevels);

        if (!string.IsNullOrWhiteSpace(switchError))
        {
            FooterText.Foreground = BadBrush;
            FooterText.Text = switchError;
            FooterText.ToolTip = switchError;
        }
        else
        {
            FooterText.Foreground = MutedBrush;
            FooterText.ToolTip = null;
            if (switchingAccountId is not null)
                FooterText.Text = "Switching account…";
            else if (isRefreshing)
                FooterText.Text = "Refreshing quotas…";
            else if (snapshot.LastSyncedAt is { } synced)
                FooterText.Text = $"Updated: {synced.ToLocalTime():HH:mm:ss}";
            else
                FooterText.Text = "Waiting for data…";
        }
    }

    private void UpdateContextSection(ActiveSessionContext? ctx, bool showContextBar, bool colorLevels)
    {
        if (!showContextBar || ctx is null || ctx.ContextTokens <= 0)
        {
            ContextCard.Visibility = Visibility.Collapsed;
            return;
        }

        ContextCard.Visibility = Visibility.Visible;
        ContextTitleText.Text = ctx.Title;
        ContextSurfaceText.Text = ctx.Surface switch
        {
            SessionSurfaceKind.Cli => "CLI",
            SessionSurfaceKind.T3 => "T3",
            _ => "IDE",
        };

        double pct = Math.Clamp(ctx.FillPercent, 0.0, 100.0);
        ContextProgressBar.Value = pct;
        ContextProgressBar.Foreground = !colorLevels
            ? AccentBrush
            : pct >= 80.0
                ? BadBrush
                : pct >= 50.0
                    ? WarnBrush
                    : SkyBrush;

        string usedStr = TokenPricing.FormatCompactTokens(ctx.ContextTokens);
        string maxStr = TokenPricing.FormatCompactTokens(ctx.MaxContextTokens);
        int pctRounded = (int)Math.Round(pct);
        ContextValueText.Text = $"{usedStr} / {maxStr} ({pctRounded}%)";
        ContextValueText.Foreground = colorLevels && pct >= 80.0 ? BadBrush : TextBrush;

        ContextCard.ToolTip =
            $"{ctx.Title}\n" +
            $"Модель: {ctx.ModelDisplayName}\n" +
            $"Контекст: {TokenPricing.FormatGroupedInt(ctx.ContextTokens)} / {TokenPricing.FormatGroupedInt(ctx.MaxContextTokens)} ({pct:F1}%)\n" +
            $"Обновлено: {ctx.UpdatedAt.ToLocalTime():HH:mm:ss}";
    }

    private static OtherAccountVM ToOtherVm(AccountQuotaState acc, DateTimeOffset now, string? switchingAccountId, bool colorLevels)
    {
        string? badge = null;
        Brush badgeBg = AccentSoftBrush;
        Brush badgeFg = AccentBrush;

        if (acc.Disabled)
        {
            badge = "Disabled";
            badgeBg = BadSoftBrush;
            badgeFg = BadBrush;
        }
        else if (acc.IsForbidden)
        {
            badge = "Restricted";
            badgeBg = BadSoftBrush;
            badgeFg = BadBrush;
        }
        else if (acc.IsStale)
        {
            badge = "Stale";
            badgeBg = WarnSoftBrush;
            badgeFg = WarnBrush;
        }
        else if (!string.IsNullOrWhiteSpace(acc.SubscriptionTier))
        {
            badge = acc.SubscriptionTier;
        }

        bool isSwitchingThis = string.Equals(switchingAccountId, acc.Id, StringComparison.Ordinal);
        bool canSwitch = !acc.Disabled && switchingAccountId is null;

        return new OtherAccountVM(
            AccountId: acc.Id,
            Email: acc.Email,
            BadgeText: badge,
            BadgeVisibility: badge is not null ? Visibility.Visible : Visibility.Collapsed,
            BadgeBackground: badgeBg,
            BadgeForeground: badgeFg,
            SwitchVisibility: acc.Disabled ? Visibility.Collapsed : Visibility.Visible,
            CanSwitch: canSwitch,
            SwitchText: isSwitchingThis ? "Switching…" : "Switch",
            Rows: BuildRows(acc, now, colorLevels));
    }

    private static IReadOnlyList<QuotaRowVM> BuildRows(AccountQuotaState acc, DateTimeOffset now, bool colorLevels)
    {
        var list = new List<QuotaRowVM>(2 + acc.ExtraWindows.Count)
        {
            ToRow("5h", acc.FiveHour, now, colorLevels),
            ToRow("Week", acc.Weekly, now, colorLevels),
        };

        foreach (var extra in acc.ExtraWindows)
            list.Add(ToRow(extra.Label, extra, now, colorLevels));

        return list;
    }

    private static QuotaRowVM ToRow(string fallbackLabel, QuotaWindow? window, DateTimeOffset now, bool colorLevels)
    {
        if (window is null)
        {
            return new QuotaRowVM(
                Label: fallbackLabel,
                BarValue: 0,
                BarBrush: MutedBrush,
                PercentText: "—",
                TextBrush: MutedBrush,
                CountdownText: "—",
                Tooltip: "No data");
        }

        var pct = Math.Clamp(window.Percentage, 0, 100);
        var barColor = !colorLevels
            ? AccentBrush
            : pct switch
            {
                >= 50 => GoodBrush,
                >= 20 => WarnBrush,
                _ => BadBrush,
            };
        var textColor = colorLevels && pct < 20 ? BadBrush : TextBrush;

        return new QuotaRowVM(
            Label: window.Label,
            BarValue: pct,
            BarBrush: barColor,
            PercentText: $"{pct}%",
            TextBrush: textColor,
            CountdownText: ResetTimeFormatter.FormatCompact(window.ResetAt, now),
            Tooltip: ResetTimeFormatter.FormatLocalTimeTooltip(window.ResetAt));
    }

    private static string? FormatAccountNote(AccountQuotaState acc)
    {
        if (acc.Disabled) return "Account disabled in Cockpit Tools";
        if (acc.IsForbidden) return "Quota access restricted (403)";
        if (acc.IsStale) return "Showing cached data (refresh failed)";
        return null;
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshRequested?.Invoke();
    }

    private void TokensButton_Click(object sender, RoutedEventArgs e)
    {
        OpenTokenUsageRequested?.Invoke();
    }

    private void SwitchAccountButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string accountId } && !string.IsNullOrWhiteSpace(accountId))
            SwitchAccountRequested?.Invoke(accountId);
    }
}
