using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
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
        string Email,
        string? BadgeText,
        Visibility BadgeVisibility,
        Brush BadgeBackground,
        Brush BadgeForeground,
        IReadOnlyList<QuotaRowVM> Rows);

    private static readonly Brush GoodBrush = Freeze(Color.FromRgb(0x4A, 0xDE, 0x80));
    private static readonly Brush WarnBrush = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly Brush BadBrush = Freeze(Color.FromRgb(0xF8, 0x71, 0x71));
    private static readonly Brush MutedBrush = Freeze(Color.FromRgb(0x8A, 0x92, 0xA6));
    private static readonly Brush TextBrush = Freeze(Color.FromRgb(0xE7, 0xE9, 0xEE));
    private static readonly Brush AccentBrush = Freeze(Color.FromRgb(0x6E, 0x8B, 0xFF));
    private static readonly Brush AccentSoftBrush = Freeze(Color.FromArgb(0x33, 0x6E, 0x8B, 0xFF));
    private static readonly Brush WarnSoftBrush = Freeze(Color.FromArgb(0x33, 0xFB, 0xBF, 0x24));
    private static readonly Brush BadSoftBrush = Freeze(Color.FromArgb(0x33, 0xF8, 0x71, 0x71));

    private Win32.RECT lastAnchorRect;
    private double lastAnchorScale = 1.0;
    private bool hasAnchor;

    public event Action? RefreshRequested;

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
        var source = PresentationSource.FromVisual(this);
        double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? lastAnchorScale;
        double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? lastAnchorScale;
        if (scaleX <= 0) scaleX = 1.0;
        if (scaleY <= 0) scaleY = 1.0;

        double widgetLeft = lastAnchorRect.Left / scaleX;
        double widgetRight = lastAnchorRect.Right / scaleX;
        double widgetTop = lastAnchorRect.Top / scaleY;
        double widgetBottom = lastAnchorRect.Bottom / scaleY;

        double popupW = ActualWidth > 0 ? ActualWidth : 344;
        double popupH = ActualHeight > 0 ? ActualHeight : 220;

        var screen = System.Windows.Forms.Screen.FromPoint(
            new System.Drawing.Point(
                (lastAnchorRect.Left + lastAnchorRect.Right) / 2,
                (lastAnchorRect.Top + lastAnchorRect.Bottom) / 2));
        var wa = screen.WorkingArea;
        double waLeft = wa.Left / scaleX;
        double waTop = wa.Top / scaleY;
        double waRight = wa.Right / scaleX;
        double waBottom = wa.Bottom / scaleY;

        const double margin = 8;
        double left = (widgetLeft + widgetRight) / 2 - popupW / 2;
        left = Math.Clamp(left, waLeft + margin, Math.Max(waLeft + margin, waRight - popupW - margin));

        double top = widgetTop - popupH - margin;
        if (top < waTop + margin)
        {
            // Taskbar is likely docked at the top of the monitor: place popup below widget.
            top = widgetBottom + margin;
        }
        top = Math.Clamp(top, waTop + margin, Math.Max(waTop + margin, waBottom - popupH - margin));

        Left = Math.Round(left);
        Top = Math.Round(top);
    }

    public void UpdateView(OverlaySnapshot snapshot, bool isRefreshing)
    {
        var now = DateTimeOffset.UtcNow;

        RefreshButton.IsEnabled = snapshot.State == ConnectionState.Connected && !isRefreshing;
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
            ConnectionState.Connecting => "подключение…",
            ConnectionState.IncompatibleVersion => "несовместимая версия",
            ConnectionState.Unauthorized => "ошибка токена",
            ConnectionState.Error => "ошибка",
            _ => "не подключено",
        };

        if (snapshot.State != ConnectionState.Connected || snapshot.ActiveAccount is null)
        {
            ActiveCard.Visibility = Visibility.Collapsed;
            OthersSection.Visibility = Visibility.Collapsed;
            EmptyStateBox.Visibility = Visibility.Visible;

            if (snapshot.State == ConnectionState.Connected)
            {
                EmptyTitleText.Text = "Нет аккаунтов Antigravity";
                EmptyBodyText.Text = "Добавьте аккаунт в Cockpit Tools — виджет отобразит квоты автоматически.";
            }
            else
            {
                EmptyTitleText.Text = snapshot.StatusMessage ?? "Нет связи с Cockpit Tools";
                EmptyBodyText.Text = "Запустите Cockpit Tools и убедитесь, что локальный WebSocket-сервер включён.";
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

            ActiveRowsControl.ItemsSource = BuildRows(active, now);

            if (snapshot.OtherAccounts.Count > 0)
            {
                OthersSection.Visibility = Visibility.Visible;
                OthersHeaderText.Text = $"Другие аккаунты ({snapshot.OtherAccounts.Count})";
                OtherAccountsControl.ItemsSource = snapshot.OtherAccounts
                    .Select(acc => ToOtherVm(acc, now))
                    .ToList();
            }
            else
            {
                OthersSection.Visibility = Visibility.Collapsed;
                OtherAccountsControl.ItemsSource = null;
            }
        }

        if (isRefreshing)
            FooterText.Text = "Обновление квот…";
        else if (snapshot.LastSyncedAt is { } synced)
            FooterText.Text = $"Обновлено: {synced.ToLocalTime():HH:mm:ss}";
        else
            FooterText.Text = "Ожидание данных…";
    }

    private static OtherAccountVM ToOtherVm(AccountQuotaState acc, DateTimeOffset now)
    {
        string? badge = null;
        Brush badgeBg = AccentSoftBrush;
        Brush badgeFg = AccentBrush;

        if (acc.Disabled)
        {
            badge = "отключён";
            badgeBg = BadSoftBrush;
            badgeFg = BadBrush;
        }
        else if (acc.IsForbidden)
        {
            badge = "ограничен";
            badgeBg = BadSoftBrush;
            badgeFg = BadBrush;
        }
        else if (acc.IsStale)
        {
            badge = "устарело";
            badgeBg = WarnSoftBrush;
            badgeFg = WarnBrush;
        }
        else if (!string.IsNullOrWhiteSpace(acc.SubscriptionTier))
        {
            badge = acc.SubscriptionTier;
        }

        return new OtherAccountVM(
            Email: acc.Email,
            BadgeText: badge,
            BadgeVisibility: badge is not null ? Visibility.Visible : Visibility.Collapsed,
            BadgeBackground: badgeBg,
            BadgeForeground: badgeFg,
            Rows: BuildRows(acc, now));
    }

    private static IReadOnlyList<QuotaRowVM> BuildRows(AccountQuotaState acc, DateTimeOffset now)
    {
        var list = new List<QuotaRowVM>(2 + acc.ExtraWindows.Count)
        {
            ToRow("5ч", acc.FiveHour, now),
            ToRow("Неделя", acc.Weekly, now),
        };

        foreach (var extra in acc.ExtraWindows)
            list.Add(ToRow(extra.Label, extra, now));

        return list;
    }

    private static QuotaRowVM ToRow(string fallbackLabel, QuotaWindow? window, DateTimeOffset now)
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
                Tooltip: "Данные отсутствуют");
        }

        var pct = Math.Clamp(window.Percentage, 0, 100);
        var color = pct switch
        {
            >= 50 => GoodBrush,
            >= 20 => WarnBrush,
            _ => BadBrush,
        };

        return new QuotaRowVM(
            Label: window.Label,
            BarValue: pct,
            BarBrush: color,
            PercentText: $"{pct}%",
            TextBrush: pct < 20 ? BadBrush : TextBrush,
            CountdownText: ResetTimeFormatter.FormatCompact(window.ResetAt, now),
            Tooltip: ResetTimeFormatter.FormatLocalTimeTooltip(window.ResetAt));
    }

    private static string? FormatAccountNote(AccountQuotaState acc)
    {
        if (acc.Disabled) return "Аккаунт отключён в Cockpit Tools";
        if (acc.IsForbidden) return "Доступ к квотам ограничен (403)";
        if (acc.IsStale) return "Показаны кэшированные данные (ошибка обновления)";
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
}
