using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using CockpitOverlay.Core;
using CockpitOverlay.Native;

namespace CockpitOverlay.UI;

public partial class WidgetAppearanceWindow : Window
{
    public sealed record FontOption(string Label, string? FontName)
    {
        public override string ToString() => Label;
    }

    private bool isUpdatingControls = true;
    private Win32.RECT lastAnchorRect;
    private double lastAnchorScale = 1.0;
    private bool hasAnchor;

    public event Action? SettingsChanged;
    public event Action? ResetRequested;
    public event Action? CenterRequested;

    public WidgetAppearanceWindow()
    {
        try
        {
            InitializeComponent();
        }
        finally
        {
            isUpdatingControls = false;
        }
        SizeChanged += (_, _) =>
        {
            if (IsVisible && hasAnchor)
                ApplyPosition();
        };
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

            var blurMode = OverlayConfig.NormalizePopupBlurMode(config.PopupBlurMode);
            PopupBlurAcrylicRadio.IsChecked = blurMode == OverlayConfig.PopupBlurAcrylic;
            PopupBlurSimpleRadio.IsChecked = blurMode == OverlayConfig.PopupBlurSimple;
            PopupBlurOffRadio.IsChecked = blurMode == OverlayConfig.PopupBlurOff;
            PopupOpacitySlider.Value = Math.Clamp(config.PopupOpacity, OverlayConfig.MinPopupOpacity, OverlayConfig.MaxPopupOpacity);

            UpdateDependentStates();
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
        config.PopupBlurMode = PopupBlurSimpleRadio.IsChecked == true
            ? OverlayConfig.PopupBlurSimple
            : PopupBlurOffRadio.IsChecked == true
                ? OverlayConfig.PopupBlurOff
                : OverlayConfig.PopupBlurAcrylic;
        config.PopupOpacity = (int)Math.Round(PopupOpacitySlider.Value);
    }

    public void PositionAbove(Win32.RECT widgetScreenRect, double scale)
    {
        lastAnchorRect = widgetScreenRect;
        lastAnchorScale = scale > 0 ? scale : 1.0;
        hasAnchor = true;
        ApplyPosition();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (IsVisible && hasAnchor)
            ApplyPosition();
    }

    private void ApplyPosition()
    {
        double targetScale = lastAnchorScale > 0 ? lastAnchorScale : 1.0;

        double winWPhys = (ActualWidth > 0 ? ActualWidth : Width) * targetScale;
        double winHPhys = (ActualHeight > 0 ? ActualHeight : 420) * targetScale;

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

    private void UpdateDependentStates()
    {
        bool isBars = BarsStyleRadio.IsChecked == true;
        bool showIcon = ShowIconCheck.IsChecked == true;

        ShowBarLabelsCheck.IsEnabled = isBars;
        ShowBarPercentCheck.IsEnabled = isBars;
        BarsControlsPanel.IsEnabled = isBars;
        BarsControlsPanel.Opacity = isBars ? 1.0 : 0.45;

        IconSizePanel.IsEnabled = showIcon;
        IconSizePanel.Opacity = showIcon ? 1.0 : 0.45;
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

    private void ControlChanged(object sender, RoutedEventArgs e)
    {
        if (isUpdatingControls)
            return;

        UpdateDependentStates();
        SettingsChanged?.Invoke();
    }

    private void SliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (isUpdatingControls)
            return;

        UpdateValueLabels();
        SettingsChanged?.Invoke();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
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
}
