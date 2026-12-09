using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using CockpitOverlay.Core;
using CockpitOverlay.Native;

namespace CockpitOverlay.UI;

public partial class WidgetAppearanceWindow : Window
{
    public sealed record FontOption(string Label, string? FontName)
    {
        public override string ToString() => Label;
    }

    public const string TabWidget = "widget";
    public const string TabLayout = "layout";
    public const string TabGlass = "glass";
    public const string TabApp = "app";

    private static readonly Brush AcrylicBgBrush = Freeze(Color.FromArgb(0x01, 0x14, 0x17, 0x1E));
    private static readonly Brush FallbackBgBrush = Freeze(Color.FromArgb(0xEB, 0x14, 0x17, 0x1E));

    private bool isUpdatingControls = true;
    private Win32.RECT lastAnchorRect;
    private double lastAnchorScale = 1.0;
    private bool hasAnchor;
    private bool userDragged;

    private string activeTab = TabWidget;
    private bool? lastBarsVisible;
    private bool? lastIconVisible;
    private int tabAnimVersion;
    private int barsWidgetAnimVersion;
    private int barsLayoutAnimVersion;
    private int iconSizeAnimVersion;

    private string blurMode = OverlayConfig.PopupBlurAcrylic;
    private int opacityPct = OverlayConfig.DefaultPopupOpacity;
    private bool backdropApplied;

    public event Action? SettingsChanged;
    public event Action? ResetRequested;
    public event Action? CenterRequested;
    public event Action<bool>? AutostartToggled;

    public WidgetAppearanceWindow()
    {
        try
        {
            InitializeComponent();
            VersionInfoText.Text = $"Version v{AppVersion.DisplayVersion}";
        }
        finally
        {
            isUpdatingControls = false;
        }
        SizeChanged += (_, _) =>
        {
            if (IsVisible && hasAnchor && !userDragged)
                ApplyPosition();
        };
    }

    internal string ActiveTab => activeTab;

    internal bool AreBarsOptionsVisible => BarsStyleRadio.IsChecked == true;

    internal bool IsIconSizeVisible => ShowIconCheck.IsChecked == true;

    internal void SelectTab(string tabKey, bool animate = false)
    {
        string normalized = NormalizeTab(tabKey);
        if (string.Equals(activeTab, normalized, StringComparison.Ordinal))
            return;

        bool prevUpdating = isUpdatingControls;
        isUpdatingControls = true;
        try
        {
            WidgetTabRadio.IsChecked = normalized == TabWidget;
            LayoutTabRadio.IsChecked = normalized == TabLayout;
            GlassTabRadio.IsChecked = normalized == TabGlass;
            AppTabRadio.IsChecked = normalized == TabApp;
        }
        finally
        {
            isUpdatingControls = prevUpdating;
        }

        SwitchTab(normalized, animate);
    }

    public void SetAutostartState(bool enabled)
    {
        bool prevUpdating = isUpdatingControls;
        isUpdatingControls = true;
        try
        {
            AutostartCheck.IsChecked = enabled;
        }
        finally
        {
            isUpdatingControls = prevUpdating;
        }
    }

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

    public void LoadFromConfig(OverlayConfig config)
    {
        isUpdatingControls = true;
        try
        {
            bool isBars = string.Equals(
                OverlayConfig.NormalizeWidgetStyle(config.WidgetStyle),
                OverlayConfig.WidgetStyleBars,
                StringComparison.Ordinal);

            BarsStyleRadio.IsChecked = isBars;
            ClassicStyleRadio.IsChecked = !isBars;

            PopulateFonts(config.WidgetFont);

            ColorLevelsCheck.IsChecked = config.ColorLevels;
            ContextBarCheck.IsChecked = config.ContextBar;
            ShowIconCheck.IsChecked = config.WidgetShowIcon;
            ShowBarLabelsCheck.IsChecked = config.WidgetShowBarLabels;
            ShowBarPercentCheck.IsChecked = config.WidgetShowBarPercent;
            PinPositionCheck.IsChecked = config.WidgetPinned;
            FixedPositionCheck.IsChecked = config.WidgetFixedPosition;

            FontScaleSlider.Value = config.WidgetFontScale;
            PaddingXSlider.Value = config.WidgetPaddingX;
            GapSlider.Value = config.WidgetGap;
            IconSizeSlider.Value = config.WidgetIconSize;
            BarWidthSlider.Value = config.WidgetBarWidth;
            BarHeightSlider.Value = config.WidgetBarHeight;

            var timeAlign = OverlayConfig.NormalizeBarTimeAlign(config.WidgetBarTimeAlign);
            BarTimeAlignLeftRadio.IsChecked = timeAlign == OverlayConfig.BarTimeAlignLeft;
            BarTimeAlignCenterRadio.IsChecked = timeAlign == OverlayConfig.BarTimeAlignCenter;
            BarTimeAlignRightRadio.IsChecked = timeAlign == OverlayConfig.BarTimeAlignRight;

            var mode = OverlayConfig.NormalizePopupBlurMode(config.PopupBlurMode);
            PopupBlurAcrylicRadio.IsChecked = mode == OverlayConfig.PopupBlurAcrylic;
            PopupBlurSimpleRadio.IsChecked = mode == OverlayConfig.PopupBlurSimple;
            PopupBlurOffRadio.IsChecked = mode == OverlayConfig.PopupBlurOff;
            PopupOpacitySlider.Value = Math.Clamp(config.PopupOpacity, OverlayConfig.MinPopupOpacity, OverlayConfig.MaxPopupOpacity);

            var updateMode = OverlayConfig.NormalizeUpdateMode(config.UpdateMode);
            UpdateModeAutoRadio.IsChecked = updateMode == OverlayConfig.UpdateModeAuto;
            UpdateModeNotifyRadio.IsChecked = updateMode == OverlayConfig.UpdateModeNotify;
            UpdateModeOffRadio.IsChecked = updateMode == OverlayConfig.UpdateModeOff;

            SetBackdrop(mode, (int)Math.Round(PopupOpacitySlider.Value));
            UpdateDependentStates(animate: false);
            UpdateValueLabels();
        }
        finally
        {
            isUpdatingControls = false;
        }
    }

    public void ApplyToConfig(OverlayConfig config)
    {
        config.WidgetStyle = BarsStyleRadio.IsChecked == true
            ? OverlayConfig.WidgetStyleBars
            : OverlayConfig.WidgetStyleClassic;
        config.WidgetFont = (FontComboBox.SelectedItem as FontOption)?.FontName;
        config.ColorLevels = ColorLevelsCheck.IsChecked == true;
        config.ContextBar = ContextBarCheck.IsChecked == true;
        config.WidgetShowIcon = ShowIconCheck.IsChecked == true;
        config.WidgetShowBarLabels = ShowBarLabelsCheck.IsChecked == true;
        config.WidgetShowBarPercent = ShowBarPercentCheck.IsChecked == true;
        config.WidgetPinned = PinPositionCheck.IsChecked == true;
        config.WidgetFixedPosition = FixedPositionCheck.IsChecked == true;

        config.WidgetFontScale = Math.Round(FontScaleSlider.Value, 2);
        config.WidgetPaddingX = (int)Math.Round(PaddingXSlider.Value);
        config.WidgetGap = (int)Math.Round(GapSlider.Value);
        config.WidgetIconSize = (int)Math.Round(IconSizeSlider.Value);
        config.WidgetBarWidth = (int)Math.Round(BarWidthSlider.Value);
        config.WidgetBarHeight = Math.Round(BarHeightSlider.Value, 1);
        config.WidgetBarTimeAlign = BarTimeAlignCenterRadio.IsChecked == true
            ? OverlayConfig.BarTimeAlignCenter
            : BarTimeAlignRightRadio.IsChecked == true
                ? OverlayConfig.BarTimeAlignRight
                : OverlayConfig.BarTimeAlignLeft;
        config.PopupBlurMode = GetSelectedBlurMode();
        config.PopupOpacity = (int)Math.Round(PopupOpacitySlider.Value);
        config.UpdateMode = GetSelectedUpdateMode();
    }

    public void PositionAbove(Win32.RECT widgetScreenRect, double scale)
    {
        lastAnchorRect = widgetScreenRect;
        lastAnchorScale = scale > 0 ? scale : 1.0;
        hasAnchor = true;
        userDragged = false;
        ApplyPosition();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (IsVisible && hasAnchor && !userDragged)
            ApplyPosition();
    }

    private void ApplyPosition()
    {
        double targetScale = lastAnchorScale > 0 ? lastAnchorScale : 1.0;

        double winWPhys = (ActualWidth > 0 ? ActualWidth : 308) * targetScale;
        double winHPhys = (ActualHeight > 0 ? ActualHeight : 290) * targetScale;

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
        double leftPhys = (lastAnchorRect.Left + lastAnchorRect.Right) / 2.0 - winWPhys / 2.0;
        leftPhys = Math.Clamp(leftPhys, wa.Left + marginPhys, Math.Max(wa.Left + marginPhys, wa.Right - winWPhys - marginPhys));

        double topPhys = lastAnchorRect.Top - winHPhys - marginPhys;
        if (topPhys < wa.Top + marginPhys)
            topPhys = lastAnchorRect.Bottom + marginPhys;
        topPhys = Math.Clamp(topPhys, wa.Top + marginPhys, Math.Max(wa.Top + marginPhys, wa.Bottom - winHPhys - marginPhys));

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

    private string GetSelectedBlurMode() =>
        PopupBlurSimpleRadio.IsChecked == true
            ? OverlayConfig.PopupBlurSimple
            : PopupBlurOffRadio.IsChecked == true
                ? OverlayConfig.PopupBlurOff
                : OverlayConfig.PopupBlurAcrylic;

    private string GetSelectedUpdateMode() =>
        UpdateModeNotifyRadio.IsChecked == true
            ? OverlayConfig.UpdateModeNotify
            : UpdateModeOffRadio.IsChecked == true
                ? OverlayConfig.UpdateModeOff
                : OverlayConfig.UpdateModeAuto;

    private double GetContentWidth()
    {
        double w = RootBorder.ActualWidth > 40 ? RootBorder.ActualWidth - 24 : 284;
        return Math.Max(180, w);
    }

    private static string NormalizeTab(string? tabKey)
    {
        if (string.Equals(tabKey, TabLayout, StringComparison.OrdinalIgnoreCase))
            return TabLayout;
        if (string.Equals(tabKey, TabGlass, StringComparison.OrdinalIgnoreCase))
            return TabGlass;
        if (string.Equals(tabKey, TabApp, StringComparison.OrdinalIgnoreCase))
            return TabApp;
        return TabWidget;
    }

    private (StackPanel Panel, TranslateTransform Translate) GetTabVisual(string tabKey) => tabKey switch
    {
        TabLayout => (LayoutTabPanel, LayoutTabTranslate),
        TabGlass => (GlassTabPanel, GlassTabTranslate),
        TabApp => (AppTabPanel, AppTabTranslate),
        _ => (WidgetTabPanel, WidgetTabTranslate),
    };

    private void SwitchTab(string nextTab, bool animate)
    {
        if (string.Equals(activeTab, nextTab, StringComparison.Ordinal))
            return;

        string prevTab = activeTab;
        activeTab = nextTab;

        int version = ++tabAnimVersion;
        TabContentHost.BeginAnimation(HeightProperty, null);

        var (prevPanel, _) = GetTabVisual(prevTab);
        var (nextPanel, nextTranslate) = GetTabVisual(nextTab);

        double contentWidth = GetContentWidth();
        double fromHeight = TabContentHost.ActualHeight;
        if (fromHeight <= 0)
        {
            prevPanel.Measure(new Size(contentWidth, double.PositiveInfinity));
            fromHeight = Math.Max(1, prevPanel.DesiredSize.Height);
        }

        WidgetTabPanel.Visibility = nextTab == TabWidget ? Visibility.Visible : Visibility.Collapsed;
        LayoutTabPanel.Visibility = nextTab == TabLayout ? Visibility.Visible : Visibility.Collapsed;
        GlassTabPanel.Visibility = nextTab == TabGlass ? Visibility.Visible : Visibility.Collapsed;
        AppTabPanel.Visibility = nextTab == TabApp ? Visibility.Visible : Visibility.Collapsed;

        // Ensure collapsible sections inside the newly revealed tab reflect current state immediately.
        UpdateDependentStates(animate: false);

        if (!animate || !IsVisible)
        {
            TabContentHost.Height = double.NaN;
            nextPanel.BeginAnimation(OpacityProperty, null);
            nextPanel.Opacity = 1;
            nextTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            nextTranslate.Y = 0;
            return;
        }

        nextPanel.Measure(new Size(contentWidth, double.PositiveInfinity));
        double toHeight = Math.Max(1, nextPanel.DesiredSize.Height);

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        if (Math.Abs(fromHeight - toHeight) > 0.5)
        {
            var heightAnim = new DoubleAnimation(fromHeight, toHeight, TimeSpan.FromMilliseconds(210))
            {
                EasingFunction = ease,
            };
            heightAnim.Completed += (_, _) =>
            {
                if (tabAnimVersion == version)
                {
                    TabContentHost.BeginAnimation(HeightProperty, null);
                    TabContentHost.Height = double.NaN;
                }
            };
            TabContentHost.BeginAnimation(HeightProperty, heightAnim);
        }
        else
        {
            TabContentHost.Height = double.NaN;
        }

        nextPanel.BeginAnimation(OpacityProperty, null);
        nextPanel.Opacity = 0;
        var opacityAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = ease,
        };
        nextPanel.BeginAnimation(OpacityProperty, opacityAnim);

        nextTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        nextTranslate.Y = 6;
        var slideAnim = new DoubleAnimation(6, 0, TimeSpan.FromMilliseconds(185))
        {
            EasingFunction = ease,
        };
        nextTranslate.BeginAnimation(TranslateTransform.YProperty, slideAnim);
    }

    private void UpdateDependentStates(bool animate)
    {
        bool isBars = BarsStyleRadio.IsChecked == true;
        bool showIcon = ShowIconCheck.IsChecked == true;

        ShowBarLabelsCheck.IsEnabled = isBars;
        ShowBarPercentCheck.IsEnabled = isBars;
        BarWidthSlider.IsEnabled = isBars;
        BarHeightSlider.IsEnabled = isBars;
        BarTimeAlignLeftRadio.IsEnabled = isBars;
        BarTimeAlignCenterRadio.IsEnabled = isBars;
        BarTimeAlignRightRadio.IsEnabled = isBars;
        IconSizeSlider.IsEnabled = showIcon;

        if (!animate || lastBarsVisible != isBars)
        {
            lastBarsVisible = isBars;
            SetCollapsibleSection(
                BarsWidgetOptionsContainer,
                BarsWidgetOptionsContent,
                isBars,
                animate && IsVisible && WidgetTabPanel.IsVisible,
                ref barsWidgetAnimVersion);
            SetCollapsibleSection(
                BarsLayoutContainer,
                BarsLayoutContent,
                isBars,
                animate && IsVisible && LayoutTabPanel.IsVisible,
                ref barsLayoutAnimVersion);
        }

        if (!animate || lastIconVisible != showIcon)
        {
            lastIconVisible = showIcon;
            SetCollapsibleSection(
                IconSizeContainer,
                IconSizeContent,
                showIcon,
                animate && IsVisible && LayoutTabPanel.IsVisible,
                ref iconSizeAnimVersion);
        }
    }

    private void SetCollapsibleSection(
        Border container,
        FrameworkElement content,
        bool show,
        bool animate,
        ref int version)
    {
        int myVersion = ++version;
        container.BeginAnimation(HeightProperty, null);
        container.BeginAnimation(OpacityProperty, null);

        if (!animate)
        {
            container.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            container.Height = show ? double.NaN : 0;
            container.Opacity = show ? 1 : 0;
            return;
        }

        // Release any in-flight tab height lock so the window grows/shrinks smoothly with the section.
        ++tabAnimVersion;
        TabContentHost.BeginAnimation(HeightProperty, null);
        TabContentHost.Height = double.NaN;

        double fromHeight = container.Visibility == Visibility.Visible ? container.ActualHeight : 0;
        if (double.IsNaN(fromHeight) || fromHeight < 0)
            fromHeight = 0;

        double targetHeight = 0;
        if (show)
        {
            container.Visibility = Visibility.Visible;
            content.Measure(new Size(GetContentWidth(), double.PositiveInfinity));
            targetHeight = Math.Max(1, content.DesiredSize.Height);
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var heightAnim = new DoubleAnimation(fromHeight, targetHeight, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = ease,
        };

        int capturedVersion = myVersion;
        if (ReferenceEquals(container, BarsWidgetOptionsContainer))
        {
            heightAnim.Completed += (_, _) => FinishCollapsible(container, show, capturedVersion, barsWidgetAnimVersion);
        }
        else if (ReferenceEquals(container, BarsLayoutContainer))
        {
            heightAnim.Completed += (_, _) => FinishCollapsible(container, show, capturedVersion, barsLayoutAnimVersion);
        }
        else
        {
            heightAnim.Completed += (_, _) => FinishCollapsible(container, show, capturedVersion, iconSizeAnimVersion);
        }

        container.BeginAnimation(HeightProperty, heightAnim);

        var opacityAnim = new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = ease,
        };
        container.BeginAnimation(OpacityProperty, opacityAnim);
    }

    private static void FinishCollapsible(Border container, bool show, int startedVersion, int currentVersion)
    {
        if (startedVersion != currentVersion)
            return;

        container.BeginAnimation(HeightProperty, null);
        if (show)
        {
            container.Height = double.NaN;
            container.Visibility = Visibility.Visible;
        }
        else
        {
            container.Height = 0;
            container.Visibility = Visibility.Collapsed;
        }
    }

    private void PopulateFonts(string? currentFont)
    {
        var items = new List<FontOption>(OverlayConfig.WidgetFontPresets.Length + 2)
        {
            new("System default (Segoe UI)", null),
        };

        FontOption? selected = items[0];
        foreach (var preset in OverlayConfig.WidgetFontPresets)
        {
            var opt = new FontOption(preset, preset);
            items.Add(opt);
            if (!string.IsNullOrWhiteSpace(currentFont) &&
                string.Equals(currentFont.Trim(), preset, StringComparison.OrdinalIgnoreCase))
            {
                selected = opt;
            }
        }

        if (!string.IsNullOrWhiteSpace(currentFont) && ReferenceEquals(selected, items[0]))
        {
            var custom = new FontOption(currentFont.Trim(), currentFont.Trim());
            items.Add(custom);
            selected = custom;
        }

        FontComboBox.ItemsSource = items;
        FontComboBox.SelectedItem = selected;
    }

    private void UpdateValueLabels()
    {
        FontScaleValueText.Text = $"{Math.Round(FontScaleSlider.Value * 100)}%";
        PaddingXValueText.Text = $"{(int)Math.Round(PaddingXSlider.Value)} px";
        GapValueText.Text = $"{(int)Math.Round(GapSlider.Value)} px";
        IconSizeValueText.Text = $"{(int)Math.Round(IconSizeSlider.Value)} px";
        BarWidthValueText.Text = $"{(int)Math.Round(BarWidthSlider.Value)} px";
        BarHeightValueText.Text = $"{Math.Round(BarHeightSlider.Value, 1).ToString("0.0", CultureInfo.InvariantCulture)} px";
        PopupOpacityValueText.Text = $"{(int)Math.Round(PopupOpacitySlider.Value)}%";
    }

    private void TabRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (isUpdatingControls || sender is not RadioButton { Tag: string tabKey })
            return;

        SwitchTab(NormalizeTab(tabKey), animate: true);
    }

    private void ControlChanged(object sender, RoutedEventArgs e)
    {
        if (isUpdatingControls)
            return;

        UpdateDependentStates(animate: true);
        SetBackdrop(GetSelectedBlurMode(), (int)Math.Round(PopupOpacitySlider.Value));
        SettingsChanged?.Invoke();
    }

    private void AutostartCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (isUpdatingControls)
            return;

        AutostartToggled?.Invoke(AutostartCheck.IsChecked == true);
    }

    private void SliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (isUpdatingControls)
            return;

        UpdateValueLabels();
        if (ReferenceEquals(sender, PopupOpacitySlider))
            SetBackdrop(GetSelectedBlurMode(), (int)Math.Round(PopupOpacitySlider.Value));
        SettingsChanged?.Invoke();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            userDragged = true;
            DragMove();
        }
    }

    private void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        ResetRequested?.Invoke();
    }

    private void CenterButton_Click(object sender, RoutedEventArgs e)
    {
        CenterRequested?.Invoke();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
