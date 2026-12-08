using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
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

    public sealed record HealthDotVM(
        Brush DotBrush,
        string Tooltip);

    public sealed record OtherAccountVM(
        string AccountId,
        string Email,
        string EmailShort,
        string? BadgeText,
        string? BadgeTooltip,
        Visibility BadgeVisibility,
        Brush BadgeDotBrush,
        Visibility SwitchVisibility,
        bool CanSwitch,
        string SwitchText,
        double FiveHourValue,
        Brush FiveHourBarBrush,
        string FiveHourPercent,
        Brush FiveHourTextBrush,
        string FiveHourTooltip,
        double WeeklyValue,
        Brush WeeklyBarBrush,
        string WeeklyPercent,
        Brush WeeklyTextBrush,
        string WeeklyTooltip);

    internal readonly record struct TierBadgeInfo(string Label, Color DotColor, string Tooltip);

    private static readonly Brush GoodBrush = Freeze(Color.FromRgb(0x4A, 0xDE, 0x80));
    private static readonly Brush SkyBrush = Freeze(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly Brush WarnBrush = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly Brush BadBrush = Freeze(Color.FromRgb(0xF8, 0x71, 0x71));
    private static readonly Brush MutedBrush = Freeze(Color.FromRgb(0x9A, 0xA3, 0xB8));
    private static readonly Brush TextBrush = Freeze(Color.FromRgb(0xE7, 0xE9, 0xEE));
    private static readonly Brush AccentBrush = Freeze(Color.FromRgb(0x6E, 0x8B, 0xFF));
    private static readonly Brush UltraDotBrush = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly Brush ProDotBrush = Freeze(Color.FromRgb(0x60, 0xA5, 0xFA));
    private static readonly Brush FreeDotBrush = Freeze(Color.FromRgb(0x94, 0xA3, 0xB8));
    private static readonly Brush AcrylicBgBrush = Freeze(Color.FromArgb(0x01, 0x14, 0x17, 0x1E));
    private static readonly Brush FallbackBgBrush = Freeze(Color.FromArgb(0xEB, 0x14, 0x17, 0x1E));

    private Win32.RECT lastAnchorRect;
    private double lastAnchorScale = 1.0;
    private bool hasAnchor;
    private bool isOthersExpanded;
    private string blurMode = OverlayConfig.PopupBlurAcrylic;
    private int opacityPct = OverlayConfig.DefaultPopupOpacity;
    private bool backdropApplied;

    public event Action? RefreshRequested;
    public event Action<string>? SwitchAccountRequested;

    public QuotaPopupWindow()
    {
        InitializeComponent();
        SizeChanged += (_, _) =>
        {
            if (IsVisible && hasAnchor)
                ApplyPosition();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible && isOthersExpanded)
                SetOthersExpanded(false, animate: false);
        };
    }

    internal bool IsOthersExpanded => isOthersExpanded;

    public void SetBackdrop(string mode, int opacity)
    {
        blurMode = OverlayConfig.NormalizePopupBlurMode(mode);
        opacityPct = Math.Clamp(opacity, OverlayConfig.MinPopupOpacity, OverlayConfig.MaxPopupOpacity);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            ApplyBackdrop(hwnd);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
            target.BackgroundColor = Colors.Transparent;

        Win32.MakeNoActivateToolWindow(hwnd);
        ApplyBackdrop(hwnd);
    }

    private void ApplyBackdrop(IntPtr hwnd)
    {
        backdropApplied = Win32.TryEnablePopupAcrylic(hwnd, blurMode, opacityPct);
        if (backdropApplied && blurMode == OverlayConfig.PopupBlurAcrylic)
        {
            RootBorder.Background = AcrylicBgBrush;
        }
        else if (backdropApplied)
        {
            byte alpha = (byte)Math.Round(Math.Clamp(opacityPct, 20, 100) / 100.0 * 255.0);
            RootBorder.Background = Freeze(Color.FromArgb(alpha, 0x14, 0x17, 0x1E));
        }
        else
        {
            RootBorder.Background = FallbackBgBrush;
        }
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

        double popupWPhys = (ActualWidth > 0 ? ActualWidth : 296) * targetScale;
        double popupHPhys = (ActualHeight > 0 ? ActualHeight : 168) * targetScale;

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

        var dotColor = snapshot.State switch
        {
            ConnectionState.Connected => Color.FromRgb(0x4A, 0xDE, 0x80),
            ConnectionState.Connecting => Color.FromRgb(0xFB, 0xBF, 0x24),
            ConnectionState.Disconnected => Color.FromRgb(0x9A, 0xA3, 0xB8),
            _ => Color.FromRgb(0xF8, 0x71, 0x71),
        };
        StatusDot.Fill = Freeze(dotColor);
        if (StatusDot.Effect is DropShadowEffect dotGlow)
            dotGlow.Color = dotColor;

        string statusLabel = snapshot.State switch
        {
            ConnectionState.Connected => string.IsNullOrWhiteSpace(snapshot.ServerVersion)
                ? "Cockpit Tools (connected)"
                : $"Cockpit Tools v{snapshot.ServerVersion}",
            ConnectionState.Connecting => "Connecting to Cockpit Tools…",
            ConnectionState.IncompatibleVersion => "Incompatible Cockpit Tools version",
            ConnectionState.Unauthorized => "Authorization error",
            ConnectionState.Error => "Connection error",
            _ => "Offline",
        };
        HeaderTitlePanel.ToolTip = statusLabel;

        if (snapshot.State != ConnectionState.Connected || snapshot.ActiveAccount is null)
        {
            ActiveSection.Visibility = Visibility.Collapsed;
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
            ActiveSection.Visibility = Visibility.Visible;

            var active = snapshot.ActiveAccount;
            var (local, domain) = SplitEmailForDisplay(active.Email);
            ActiveEmailLocalText.Text = local;
            ActiveEmailDomainText.Text = domain;
            ActiveEmailPanel.ToolTip = string.IsNullOrWhiteSpace(active.Name)
                ? active.Email
                : $"{active.Name} ({active.Email})";

            var tierBadge = FormatTierBadge(active.SubscriptionTier);
            if (tierBadge is { } tb)
            {
                ActiveTierText.Text = tb.Label;
                ActiveTierDot.Fill = Freeze(tb.DotColor);
                ActiveTierBadge.ToolTip = tb.Tooltip;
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
                OthersHealthDots.ItemsSource = snapshot.OtherAccounts
                    .Select(acc => ToHealthDot(acc, colorLevels))
                    .ToList();
                OtherAccountsControl.ItemsSource = snapshot.OtherAccounts
                    .Select(acc => ToOtherVm(acc, now, switchingAccountId, colorLevels))
                    .ToList();

                if (isOthersExpanded && double.IsNaN(OthersExpandContainer.Height))
                {
                    OthersExpandContainer.Opacity = 1;
                    OthersHealthDots.Opacity = 0;
                    OthersChevronRotate.Angle = 0;
                }
            }
            else
            {
                OthersSection.Visibility = Visibility.Collapsed;
                OthersHealthDots.ItemsSource = null;
                OtherAccountsControl.ItemsSource = null;
                if (isOthersExpanded)
                    SetOthersExpanded(false, animate: false);
            }
        }

        UpdateContextSection(sessionContext, showContextBar, colorLevels);

        if (!string.IsNullOrWhiteSpace(switchError))
        {
            StatusBanner.Foreground = BadBrush;
            StatusBanner.Text = switchError;
            StatusBanner.ToolTip = switchError;
            StatusBanner.Visibility = Visibility.Visible;
        }
        else if (switchingAccountId is not null)
        {
            StatusBanner.Foreground = MutedBrush;
            StatusBanner.Text = "Switching account…";
            StatusBanner.ToolTip = null;
            StatusBanner.Visibility = Visibility.Visible;
        }
        else
        {
            StatusBanner.Visibility = Visibility.Collapsed;
            StatusBanner.Text = string.Empty;
            StatusBanner.ToolTip = null;
        }
    }

    internal static TierBadgeInfo? FormatTierBadge(string? rawTier)
    {
        if (string.IsNullOrWhiteSpace(rawTier))
            return null;

        string trimmed = rawTier.Trim();
        string lower = trimmed.ToLowerInvariant();
        if (lower.Contains("ultra", StringComparison.Ordinal))
            return new TierBadgeInfo("ULTRA", Color.FromRgb(0xFB, 0xBF, 0x24), trimmed);
        if (lower.Contains("pro", StringComparison.Ordinal))
            return new TierBadgeInfo("PRO", Color.FromRgb(0x60, 0xA5, 0xFA), trimmed);
        if (lower.Contains("free", StringComparison.Ordinal))
            return new TierBadgeInfo("FREE", Color.FromRgb(0x94, 0xA3, 0xB8), trimmed);

        string clean = trimmed;
        if (clean.StartsWith("g1-", StringComparison.OrdinalIgnoreCase))
            clean = clean[3..];
        if (clean.EndsWith("-tier", StringComparison.OrdinalIgnoreCase))
            clean = clean[..^5];
        clean = clean.Trim('-', '_', ' ').ToUpperInvariant();
        if (string.IsNullOrEmpty(clean))
            clean = trimmed.ToUpperInvariant();
        if (clean.Length > 6)
            clean = clean[..6];

        return new TierBadgeInfo(clean, Color.FromRgb(0x6E, 0x8B, 0xFF), trimmed);
    }

    internal static (string Local, string Domain) SplitEmailForDisplay(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
            return (string.Empty, string.Empty);

        string trimmed = email.Trim();
        int at = trimmed.IndexOf('@');
        if (at <= 0 || at == trimmed.Length - 1)
            return (trimmed, string.Empty);

        string local = trimmed[..at];
        string host = trimmed[(at + 1)..];
        int dot = host.IndexOf('.');
        string shortDomain = dot > 0 ? "@" + host[..dot] : "@" + host;
        return (local, shortDomain);
    }

    private void SetOthersExpanded(bool expand, bool animate)
    {
        isOthersExpanded = expand;
        OthersExpandContainer.BeginAnimation(HeightProperty, null);
        OthersExpandContainer.BeginAnimation(OpacityProperty, null);
        OthersChevronRotate.BeginAnimation(RotateTransform.AngleProperty, null);
        OthersHealthDots.BeginAnimation(OpacityProperty, null);

        if (!animate)
        {
            OthersExpandContainer.Height = expand ? double.NaN : 0;
            OthersExpandContainer.Opacity = expand ? 1 : 0;
            OthersChevronRotate.Angle = expand ? 0 : -90;
            OthersHealthDots.Opacity = expand ? 0 : 1;
            return;
        }

        double currentHeight = OthersExpandContainer.ActualHeight;
        if (double.IsNaN(currentHeight) || currentHeight < 0)
            currentHeight = 0;

        double targetHeight = 0;
        if (expand)
        {
            double measureWidth = OthersExpandContainer.ActualWidth > 10
                ? OthersExpandContainer.ActualWidth
                : 270;
            OthersScrollViewer.Measure(new Size(measureWidth, 240));
            targetHeight = Math.Clamp(OthersScrollViewer.DesiredSize.Height, 1, 240);
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var heightAnim = new DoubleAnimation(currentHeight, targetHeight, TimeSpan.FromMilliseconds(230))
        {
            EasingFunction = ease,
        };
        heightAnim.Completed += (_, _) =>
        {
            if (isOthersExpanded)
            {
                OthersExpandContainer.BeginAnimation(HeightProperty, null);
                OthersExpandContainer.Height = double.NaN;
            }
        };
        OthersExpandContainer.BeginAnimation(HeightProperty, heightAnim);

        var opacityAnim = new DoubleAnimation(expand ? 1 : 0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = ease,
        };
        OthersExpandContainer.BeginAnimation(OpacityProperty, opacityAnim);

        var chevAnim = new DoubleAnimation(expand ? 0 : -90, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = ease,
        };
        OthersChevronRotate.BeginAnimation(RotateTransform.AngleProperty, chevAnim);

        var dotsAnim = new DoubleAnimation(expand ? 0 : 1, TimeSpan.FromMilliseconds(160));
        OthersHealthDots.BeginAnimation(OpacityProperty, dotsAnim);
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

    private static HealthDotVM ToHealthDot(AccountQuotaState acc, bool colorLevels)
    {
        if (acc.Disabled || acc.IsForbidden)
            return new HealthDotVM(BadBrush, $"{acc.Email}: restricted");

        int? five = acc.FiveHour?.Percentage;
        int? week = acc.Weekly?.Percentage;
        int minPct = Math.Min(five ?? 100, week ?? 100);

        Brush dotBrush = !colorLevels
            ? AccentBrush
            : minPct switch
            {
                >= 50 => GoodBrush,
                >= 20 => WarnBrush,
                _ => BadBrush,
            };

        string fiveStr = five.HasValue ? $"{five.Value}%" : "—";
        string weekStr = week.HasValue ? $"{week.Value}%" : "—";
        return new HealthDotVM(dotBrush, $"{acc.Email}: 5h {fiveStr} · W {weekStr}");
    }

    private static OtherAccountVM ToOtherVm(AccountQuotaState acc, DateTimeOffset now, string? switchingAccountId, bool colorLevels)
    {
        string? badgeText = null;
        string? badgeTooltip = null;
        Brush badgeDotBrush = FreeDotBrush;

        if (acc.Disabled)
        {
            badgeText = "OFF";
            badgeTooltip = "Disabled";
            badgeDotBrush = BadBrush;
        }
        else if (acc.IsForbidden)
        {
            badgeText = "403";
            badgeTooltip = "Restricted";
            badgeDotBrush = BadBrush;
        }
        else if (acc.IsStale)
        {
            badgeText = "STALE";
            badgeTooltip = "Cached (stale)";
            badgeDotBrush = WarnBrush;
        }
        else if (FormatTierBadge(acc.SubscriptionTier) is { } tb)
        {
            badgeText = tb.Label;
            badgeTooltip = tb.Tooltip;
            badgeDotBrush = tb.Label switch
            {
                "ULTRA" => UltraDotBrush,
                "PRO" => ProDotBrush,
                "FREE" => FreeDotBrush,
                _ => AccentBrush,
            };
        }

        bool isSwitchingThis = string.Equals(switchingAccountId, acc.Id, StringComparison.Ordinal);
        bool canSwitch = !acc.Disabled && switchingAccountId is null;

        var fiveRow = ToRow("5h", acc.FiveHour, now, colorLevels);
        var weekRow = ToRow("Week", acc.Weekly, now, colorLevels);
        var (local, _) = SplitEmailForDisplay(acc.Email);

        return new OtherAccountVM(
            AccountId: acc.Id,
            Email: acc.Email,
            EmailShort: string.IsNullOrEmpty(local) ? acc.Email : local,
            BadgeText: badgeText,
            BadgeTooltip: badgeTooltip,
            BadgeVisibility: badgeText is not null ? Visibility.Visible : Visibility.Collapsed,
            BadgeDotBrush: badgeDotBrush,
            SwitchVisibility: acc.Disabled ? Visibility.Collapsed : Visibility.Visible,
            CanSwitch: canSwitch,
            SwitchText: isSwitchingThis ? "…" : "Switch",
            FiveHourValue: fiveRow.BarValue,
            FiveHourBarBrush: fiveRow.BarBrush,
            FiveHourPercent: fiveRow.PercentText,
            FiveHourTextBrush: fiveRow.TextBrush,
            FiveHourTooltip: $"5h: {fiveRow.PercentText} ({fiveRow.CountdownText}) · {fiveRow.Tooltip}",
            WeeklyValue: weekRow.BarValue,
            WeeklyBarBrush: weekRow.BarBrush,
            WeeklyPercent: weekRow.PercentText,
            WeeklyTextBrush: weekRow.TextBrush,
            WeeklyTooltip: $"Week: {weekRow.PercentText} ({weekRow.CountdownText}) · {weekRow.Tooltip}");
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

    private void OthersToggleButton_Click(object sender, RoutedEventArgs e)
    {
        SetOthersExpanded(!isOthersExpanded, animate: true);
    }

    private void SwitchAccountButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: string accountId } && !string.IsNullOrWhiteSpace(accountId))
            SwitchAccountRequested?.Invoke(accountId);
    }

    private void OtherAccountRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: OtherAccountVM { CanSwitch: true } vm }
            && !string.IsNullOrWhiteSpace(vm.AccountId))
        {
            SwitchAccountRequested?.Invoke(vm.AccountId);
        }
    }
}
