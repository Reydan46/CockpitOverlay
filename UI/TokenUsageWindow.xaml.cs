using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using CockpitOverlay.Core;
using CockpitOverlay.Native;

namespace CockpitOverlay.UI;

public partial class TokenUsageWindow : Window
{
    private const int TablePageSize = 10;

    private static readonly SolidColorBrush GoodDotBrush = Freeze(Color.FromRgb(0x4A, 0xDE, 0x80));
    private static readonly SolidColorBrush WarnDotBrush = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly SolidColorBrush TextPrimaryBrush = Freeze(Color.FromRgb(0xEC, 0xF0, 0xF6));
    private static readonly SolidColorBrush TextSubtleBrush = Freeze(Color.FromRgb(0xA6, 0xB0, 0xC3));
    private static readonly SolidColorBrush TextDimBrush = Freeze(Color.FromRgb(0x78, 0x83, 0x9B));
    private static readonly SolidColorBrush HighCacheHitBrush = Freeze(Color.FromRgb(0x34, 0xD3, 0x99));
    private static readonly SolidColorBrush FastSpeedBrush = Freeze(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly SolidColorBrush SlowSpeedBrush = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly SolidColorBrush AccentTextBrush = Freeze(Color.FromRgb(0x8E, 0xA6, 0xFF));
    private static readonly SolidColorBrush GridLineBrush = Freeze(Color.FromArgb(0x55, 0x2A, 0x34, 0x48));
    private static readonly SolidColorBrush AxisLabelBrush = Freeze(Color.FromRgb(0x8A, 0x96, 0xB0));
    private static readonly SolidColorBrush SelectedRowBrush = Freeze(Color.FromArgb(0x32, 0x6E, 0x8B, 0xFF));
    private static readonly SolidColorBrush TransparentRowBrush = Brushes.Transparent;

    // Stacked bar brushes
    private static readonly SolidColorBrush StackCacheBrush = Freeze(Color.FromRgb(0x4A, 0xDE, 0x80));
    private static readonly SolidColorBrush StackInputBrush = Freeze(Color.FromRgb(0x60, 0xA5, 0xFA));
    private static readonly SolidColorBrush StackOutputBrush = Freeze(Color.FromRgb(0xA7, 0x8B, 0xFA));
    private static readonly SolidColorBrush StackThinkBrush = Freeze(Color.FromRgb(0x2D, 0xD4, 0xBF));

    // Heatmap intensity brushes (0..4)
    private static readonly SolidColorBrush[] HeatmapFillBrushes =
    {
        Freeze(Color.FromRgb(0x1C, 0x23, 0x31)),
        Freeze(Color.FromRgb(0x21, 0x36, 0x5E)),
        Freeze(Color.FromRgb(0x2E, 0x52, 0x96)),
        Freeze(Color.FromRgb(0x49, 0x76, 0xD6)),
        Freeze(Color.FromRgb(0x6E, 0x8B, 0xFF)),
    };

    private static readonly SolidColorBrush[] HeatmapBorderBrushes =
    {
        Freeze(Color.FromRgb(0x28, 0x32, 0x45)),
        Freeze(Color.FromRgb(0x2E, 0x4B, 0x82)),
        Freeze(Color.FromRgb(0x3F, 0x6C, 0xC2)),
        Freeze(Color.FromRgb(0x62, 0x8F, 0xF0)),
        Freeze(Color.FromRgb(0x95, 0xAB, 0xFF)),
    };

    private static readonly SolidColorBrush SelectedHeatmapStroke = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));

    // Surface badge brushes
    private static readonly SolidColorBrush VsCodeBg = Freeze(Color.FromArgb(0x28, 0x6E, 0x8B, 0xFF));
    private static readonly SolidColorBrush VsCodeBorder = Freeze(Color.FromArgb(0x55, 0x6E, 0x8B, 0xFF));
    private static readonly SolidColorBrush VsCodeFg = Freeze(Color.FromRgb(0x8E, 0xA6, 0xFF));

    private static readonly SolidColorBrush CliBg = Freeze(Color.FromArgb(0x28, 0x38, 0xBD, 0xF8));
    private static readonly SolidColorBrush CliBorder = Freeze(Color.FromArgb(0x55, 0x38, 0xBD, 0xF8));
    private static readonly SolidColorBrush CliFg = Freeze(Color.FromRgb(0x56, 0xCC, 0xFC));

    private static readonly SolidColorBrush T3Bg = Freeze(Color.FromArgb(0x28, 0xF5, 0x9E, 0x0B));
    private static readonly SolidColorBrush T3Border = Freeze(Color.FromArgb(0x55, 0xF5, 0x9E, 0x0B));
    private static readonly SolidColorBrush T3Fg = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));

    private static readonly SolidColorBrush SubagentBg = Freeze(Color.FromArgb(0x28, 0xA7, 0x8B, 0xFA));
    private static readonly SolidColorBrush SubagentBorder = Freeze(Color.FromArgb(0x55, 0xA7, 0x8B, 0xFA));
    private static readonly SolidColorBrush SubagentFg = Freeze(Color.FromRgb(0xC0, 0xAA, 0xFF));

    private static readonly SolidColorBrush SwarmBg = Freeze(Color.FromArgb(0x28, 0x34, 0xD3, 0x99));
    private static readonly SolidColorBrush SwarmBorder = Freeze(Color.FromArgb(0x55, 0x34, 0xD3, 0x99));
    private static readonly SolidColorBrush SwarmFg = Freeze(Color.FromRgb(0x5E, 0xEA, 0xB5));

    private static readonly string[] RuMonthsShort =
    {
        "Янв", "Фев", "Мар", "Апр", "Май", "Июн", "Июл", "Авг", "Сен", "Окт", "Ноя", "Дек",
    };

    private static readonly string[] RuDayNamesShort =
    {
        "Вс", "Пн", "Вт", "Ср", "Чт", "Пт", "Сб",
    };

    private readonly TokenUsageScanner scanner;
    private readonly Func<string?> getCustomIdeDir;
    private readonly Func<string?> getCustomCliDir;
    private double currentZoom = 1.0;

    public event Action<double>? ZoomChanged;

    private TokenScanReport? currentScan;
    private TokenDashboardSnapshot? currentSnapshot;
    private ChartMetricKind selectedChartMetric = ChartMetricKind.TotalTokens;
    private bool isStackedChartMode;
    private DateTime? selectedSpecificDay;
    private string? expandedSessionId;
    private bool suppressFilterEvents;
    private bool isScanning;

    // Smooth inertial scrolling state
    private double smoothTargetOffset;
    private bool isSmoothScrolling;
    private readonly Stopwatch smoothClock = new();
    private double lastFrameSeconds;

    // Sort & Pagination states (10 items per page)
    private string modelsSortCol = "Total";
    private bool modelsSortDesc = true;
    private int modelsPageIndex;

    private string workspacesSortCol = "Total";
    private bool workspacesSortDesc = true;
    private int workspacesPageIndex;

    private string surfacesSortCol = "Default";
    private bool surfacesSortDesc = true;

    private string sessionsSortCol = "Updated";
    private bool sessionsSortDesc = true;
    private int sessionsPageIndex;

    // Cached geometry for chart & heatmap hit-testing
    private readonly List<Point> chartPixelPoints = new();
    private readonly List<(Rect Bounds, HeatmapDayCell Cell)> heatmapHitRects = new();

    public sealed record ComboChoice<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }

    public sealed record ModelRowVM(
        string RawKey,
        Brush RowBackground,
        string Name,
        string Subtitle,
        string RowTooltip,
        string Turns,
        string Input,
        string GenOut,
        string Speed,
        Brush SpeedForeground,
        string Total,
        string Cost,
        string ShareText);

    public sealed record WorkspaceRowVM(
        string RawKey,
        Brush RowBackground,
        string Name,
        string FullPath,
        string RowTooltip,
        string Sessions,
        string Turns,
        string Input,
        string Total,
        string Cost,
        string ShareText);

    public sealed record SurfaceRowVM(
        SessionSurfaceKind RawSurface,
        Brush RowBackground,
        string Label,
        string RowTooltip,
        Brush BadgeBackground,
        Brush BadgeBorder,
        Brush BadgeForeground,
        string Sessions,
        string Turns,
        string Total,
        string Cost,
        string ShareText);

    public sealed record SessionModelDetailVM(
        string ModelName,
        string TurnsText,
        string InputText,
        string ThinkingText,
        string OutputText,
        string CacheText,
        string SpeedText,
        string SpeedTooltip,
        string TotalText,
        string CostText,
        string ShareText);

    public sealed record SessionChildDetailVM(
        string ConversationId,
        string Title,
        string Subtitle,
        string FullTooltip,
        string SurfaceLabel,
        Brush BadgeBackground,
        Brush BadgeBorder,
        Brush BadgeForeground,
        string ModelLabel,
        string TurnsText,
        string TotalText,
        string CostText);

    public sealed record SessionRowVM(
        string ConversationId,
        string WorkspacePath,
        Brush RowBackground,
        string ExpandChevron,
        Visibility DetailVisibility,
        string Title,
        string Subtitle,
        Visibility ChildBadgeVisibility,
        string ChildBadgeText,
        string ChildBadgeTooltip,
        string SurfaceLabel,
        Brush BadgeBackground,
        Brush BadgeBorder,
        Brush BadgeForeground,
        string ModelLabel,
        Brush ModelForeground,
        string ModelTooltip,
        string Turns,
        string Input,
        string Thinking,
        string Output,
        string Cache,
        string CacheHit,
        Brush CacheHitForeground,
        string Speed,
        Brush SpeedForeground,
        string SpeedTooltip,
        string Total,
        string Cost,
        string UpdatedText,
        string DetailMetaLine1,
        string DetailMetaLine2,
        Visibility WorkspaceActionsVisibility,
        Visibility OpenFolderVisibility,
        IReadOnlyList<SessionModelDetailVM> ModelBreakdowns,
        Visibility ChildrenSectionVisibility,
        string ChildrenHeaderText,
        IReadOnlyList<SessionChildDetailVM> ChildDetails);

    public TokenUsageWindow(
        TokenUsageScanner scanner,
        Func<string?> getCustomIdeDir,
        Func<string?> getCustomCliDir,
        double initialZoom = 1.0)
    {
        this.scanner = scanner;
        this.getCustomIdeDir = getCustomIdeDir;
        this.getCustomCliDir = getCustomCliDir;

        InitializeComponent();
        Title = $"Antigravity — Расход токенов · CockpitOverlay v{AppVersion.DisplayVersion}";
        ApplyZoom(initialZoom, notify: false);
        InitStaticFilterCombos();
        Closed += (_, _) => StopSmoothScroll();
        Loaded += async (_, _) => await RunScanAsync(forceRescan: false);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32.EnableDarkTitleBar(hwnd);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
            return;

        if (e.Key is Key.OemPlus or Key.Add)
        {
            ApplyZoom(currentZoom + 0.10, notify: true);
            e.Handled = true;
        }
        else if (e.Key is Key.OemMinus or Key.Subtract)
        {
            ApplyZoom(currentZoom - 0.10, notify: true);
            e.Handled = true;
        }
        else if (e.Key is Key.D0 or Key.NumPad0)
        {
            ApplyZoom(1.0, notify: true);
            e.Handled = true;
        }
    }

    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
            return;

        double delta = e.Delta > 0 ? 0.05 : -0.05;
        ApplyZoom(currentZoom + delta, notify: true);
        e.Handled = true;
    }

    private void ZoomResetBtn_Click(object sender, RoutedEventArgs e) =>
        ApplyZoom(1.0, notify: true);

    private void ApplyZoom(double zoom, bool notify)
    {
        double clamped = Math.Round(Math.Clamp(zoom, OverlayConfig.MinDashboardZoom, OverlayConfig.MaxDashboardZoom), 2);
        currentZoom = clamped;

        if (RootScaleTransform is not null)
        {
            RootScaleTransform.ScaleX = clamped;
            RootScaleTransform.ScaleY = clamped;
        }

        if (ZoomResetBtn is not null && ZoomPercentText is not null)
        {
            int pct = (int)Math.Round(clamped * 100);
            ZoomPercentText.Text = $"{pct}%";
            ZoomResetBtn.Visibility = Math.Abs(clamped - 1.0) >= 0.01
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        if (notify)
            ZoomChanged?.Invoke(clamped);
    }

    #region Smooth Inertial Scrolling

    private void MainScroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None)
            return;

        if (PeriodCombo.IsDropDownOpen || GranularityCombo.IsDropDownOpen ||
            SurfaceCombo.IsDropDownOpen || ModelCombo.IsDropDownOpen || WorkspaceCombo.IsDropDownOpen)
        {
            return;
        }

        e.Handled = true;

        if (!isSmoothScrolling)
            smoothTargetOffset = MainScroller.VerticalOffset;

        double maxOffset = Math.Max(0, MainScroller.ScrollableHeight);
        smoothTargetOffset = Math.Clamp(smoothTargetOffset - e.Delta * 0.95, 0, maxOffset);

        if (!isSmoothScrolling)
        {
            isSmoothScrolling = true;
            smoothClock.Restart();
            lastFrameSeconds = 0;
            CompositionTarget.Rendering += OnSmoothScrollFrame;
        }
    }

    private void OnSmoothScrollFrame(object? sender, EventArgs e)
    {
        double nowSec = smoothClock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(nowSec - lastFrameSeconds, 0.001, 0.05);
        lastFrameSeconds = nowSec;

        double maxOffset = Math.Max(0, MainScroller.ScrollableHeight);
        smoothTargetOffset = Math.Clamp(smoothTargetOffset, 0, maxOffset);

        double current = MainScroller.VerticalOffset;
        double diff = smoothTargetOffset - current;

        if (Math.Abs(diff) < 0.45)
        {
            MainScroller.ScrollToVerticalOffset(smoothTargetOffset);
            StopSmoothScroll();
            return;
        }

        // Frame-rate independent exponential smoothing (~150ms ease-out glide on 60/120/144/165Hz)
        double blend = 1.0 - Math.Pow(0.00025, dt);
        MainScroller.ScrollToVerticalOffset(current + diff * blend);
    }

    private void StopSmoothScroll()
    {
        if (isSmoothScrolling)
        {
            CompositionTarget.Rendering -= OnSmoothScrollFrame;
            smoothClock.Stop();
            isSmoothScrolling = false;
        }
    }

    #endregion

    private void InitStaticFilterCombos()
    {
        suppressFilterEvents = true;

        PeriodCombo.ItemsSource = new[]
        {
            new ComboChoice<int?>(7, "За 7 дней"),
            new ComboChoice<int?>(14, "За 14 дней"),
            new ComboChoice<int?>(30, "За 30 дней"),
            new ComboChoice<int?>(90, "За 90 дней"),
            new ComboChoice<int?>(365, "За 365 дней"),
            new ComboChoice<int?>(null, "За всё время"),
        };
        PeriodCombo.SelectedIndex = 2;

        GranularityCombo.ItemsSource = new[]
        {
            new ComboChoice<ChartGranularity>(ChartGranularity.ByDay, "По дням"),
            new ComboChoice<ChartGranularity>(ChartGranularity.ByHour, "По часам"),
        };
        GranularityCombo.SelectedIndex = 0;

        SurfaceCombo.ItemsSource = new[]
        {
            new ComboChoice<SessionSurfaceKind?>(null, "Все источники"),
            new ComboChoice<SessionSurfaceKind?>(SessionSurfaceKind.VsCode, "VS Code / IDE"),
            new ComboChoice<SessionSurfaceKind?>(SessionSurfaceKind.Cli, "CLI (agy)"),
            new ComboChoice<SessionSurfaceKind?>(SessionSurfaceKind.T3, "T3 Code"),
            new ComboChoice<SessionSurfaceKind?>(SessionSurfaceKind.Subagent, "Субагенты"),
            new ComboChoice<SessionSurfaceKind?>(SessionSurfaceKind.Swarm, "Рой (Swarm)"),
        };
        SurfaceCombo.SelectedIndex = 0;

        ModelCombo.ItemsSource = new[] { new ComboChoice<string?>(null, "Все модели") };
        ModelCombo.SelectedIndex = 0;

        WorkspaceCombo.ItemsSource = new[] { new ComboChoice<string?>(null, "Все папки") };
        WorkspaceCombo.SelectedIndex = 0;

        suppressFilterEvents = false;
    }

    public async Task RunScanAsync(bool forceRescan)
    {
        if (isScanning) return;
        isScanning = true;
        RefreshBtn.IsEnabled = false;
        RescanBtn.IsEnabled = false;
        ScanStatsText.Text = forceRescan ? "Перескан…" : "Чтение…";

        try
        {
            var ideDir = getCustomIdeDir();
            var cliDir = getCustomCliDir();
            var report = await Task.Run(() => scanner.Scan(ideDir, cliDir, forceRescan));
            currentScan = report;
            RebuildDashboard(resetPages: false);
        }
        finally
        {
            isScanning = false;
            RefreshBtn.IsEnabled = true;
            RescanBtn.IsEnabled = true;
        }
    }

    private TokenDashboardFilter CaptureCurrentFilter()
    {
        int? periodDays = (PeriodCombo.SelectedItem as ComboChoice<int?>)?.Value;
        var granularity = (GranularityCombo.SelectedItem as ComboChoice<ChartGranularity>)?.Value ?? ChartGranularity.ByDay;
        var surface = (SurfaceCombo.SelectedItem as ComboChoice<SessionSurfaceKind?>)?.Value;
        var model = (ModelCombo.SelectedItem as ComboChoice<string?>)?.Value;
        var workspace = (WorkspaceCombo.SelectedItem as ComboChoice<string?>)?.Value;
        bool hideEmpty = HideEmptyCheck.IsChecked == true;
        bool groupSubagents = GroupSubagentsCheck?.IsChecked != false;
        var query = SearchBox.Text;

        return new TokenDashboardFilter
        {
            PeriodDays = periodDays,
            SpecificDayLocal = selectedSpecificDay,
            Granularity = granularity,
            Surface = surface,
            ModelDisplayName = model,
            WorkspaceKey = workspace,
            HideEmptySessions = hideEmpty,
            GroupSubagents = groupSubagents,
            SearchQuery = query,
        };
    }

    private void RebuildDashboard(bool resetPages)
    {
        if (currentScan is null)
            return;

        if (resetPages)
        {
            modelsPageIndex = 0;
            workspacesPageIndex = 0;
            sessionsPageIndex = 0;
        }

        var filter = CaptureCurrentFilter();
        var snap = TokenUsageAggregator.Build(currentScan, filter);
        currentSnapshot = snap;

        RefreshDynamicDropdowns(snap);

        var updatedFilter = CaptureCurrentFilter();
        if (!string.Equals(updatedFilter.ModelDisplayName, filter.ModelDisplayName, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(updatedFilter.WorkspaceKey, filter.WorkspaceKey, StringComparison.OrdinalIgnoreCase))
        {
            snap = TokenUsageAggregator.Build(currentScan, updatedFilter);
            currentSnapshot = snap;
        }

        // Compact header status badge
        var storeParts = new List<string>(3);
        if (currentScan.IdeDirExists) storeParts.Add("IDE");
        if (currentScan.CliDirExists) storeParts.Add("CLI");
        if (currentScan.T3DirExists) storeParts.Add("T3");
        bool anyOk = storeParts.Count > 0;
        StoresStatusDot.Fill = anyOk ? GoodDotBrush : WarnDotBrush;
        var storesLabel = anyOk ? string.Join("+", storeParts) : "Нет БД";
        var t3Summary = currentScan.T3DirExists && currentScan.T3DataDirs is { Count: > 0 }
            ? $"{string.Join(", ", currentScan.T3DataDirs)} (найдена)"
            : "~/.t3/userdata/providers/antigravity (нет)";
        ScanStatsText.Text = $"{storesLabel} · {currentScan.DbFilesChecked} БД · {currentScan.DurationMs} мс";
        StoresStatusBadge.ToolTip =
            $"IDE / VS Code: {currentScan.IdeDataDir} ({(currentScan.IdeDirExists ? "найдена" : "нет")})\n" +
            $"CLI (agy): {currentScan.CliDataDir} ({(currentScan.CliDirExists ? "найдена" : "нет")})\n" +
            $"T3 Code (ACP): {t3Summary}\n" +
            $"Проверено БД: {currentScan.DbFilesChecked} (кэш: {currentScan.CacheHits}, новых: {currentScan.CacheMisses})\n" +
            $"Синхронизировано: {currentScan.SyncedAt.ToLocalTime():dd.MM.yyyy HH:mm:ss}";

        RenderActiveFilterChips(snap.AppliedFilter);

        // Compact 6-Card KPI Strip
        HeroTotalCompactText.Text = TokenPricing.FormatCompactTokens(snap.TotalTokens);
        HeroTotalExactText.Text = TokenPricing.FormatGroupedInt(snap.TotalTokens);

        double totalD = snap.TotalTokens > 0 ? snap.TotalTokens : 1.0;
        CardInputCompactText.Text = TokenPricing.FormatCompactTokens(snap.InputTokens);
        CardInputSubText.Text = $"{TokenPricing.FormatPercent(snap.InputTokens * 100.0 / totalD)} · {TokenPricing.FormatGroupedInt(snap.InputTokens)}";

        CardThinkCompactText.Text = TokenPricing.FormatCompactTokens(snap.ThinkingTokens);
        CardThinkSubText.Text = $"{TokenPricing.FormatPercent(snap.ThinkingTokens * 100.0 / totalD)} · {TokenPricing.FormatGroupedInt(snap.ThinkingTokens)}";

        CardOutputCompactText.Text = TokenPricing.FormatCompactTokens(snap.OutputTokens);
        CardOutputSubText.Text = $"{TokenPricing.FormatPercent(snap.OutputTokens * 100.0 / totalD)} · {TokenPricing.FormatGroupedInt(snap.OutputTokens)}";

        long totalCache = snap.CacheReadTokens + snap.CacheWriteTokens;
        CardCacheCompactText.Text = TokenPricing.FormatCompactTokens(totalCache);
        CardCacheSubText.Text = $"R: {TokenPricing.FormatCompactTokens(snap.CacheReadTokens)} · W: {TokenPricing.FormatCompactTokens(snap.CacheWriteTokens)}";

        long promptTotal = snap.CacheReadTokens + snap.InputTokens + snap.CacheWriteTokens;
        CardCacheHitValueText.Text = TokenPricing.FormatPercent(snap.CacheHitPercent);
        CardCacheHitSubText.Text = $"из {TokenPricing.FormatCompactTokens(promptTotal)} промпта";

        bool hasGlobalSpeed = snap.AvgTokensPerSecond > 0;
        KpiSpeedValueText.Text = hasGlobalSpeed ? FormatSpeedCompact(snap.AvgTokensPerSecond) : "—";
        KpiSpeedValueText.Foreground = hasGlobalSpeed ? GetSpeedBrush(snap.AvgTokensPerSecond) : TextDimBrush;
        KpiSpeedSubText.Text = hasGlobalSpeed
            ? $"TTFT {FormatTtftCompact(snap.AvgTtftSeconds)} · E2E {FormatSpeedCompact(snap.AvgE2ETokensPerSecond)}"
            : "нет данных тайминга";
        KpiSpeedCardBorder.ToolTip = hasGlobalSpeed
            ? FormatSpeedTooltip(snap.AvgTokensPerSecond, snap.AvgE2ETokensPerSecond, snap.AvgTtftSeconds, snap.TotalStreamDurationMs, snap.TotalTtftMs)
            : "В выбранных сессиях нет данных о времени генерации";

        KpiCostText.Text = TokenPricing.FormatApproxUsd(snap.TotalCostUsd);
        KpiAvgTurnCostText.Text = $"{TokenPricing.FormatPerTurnUsd(snap.AvgCostPerTurnUsd)}/х";
        KpiSummarySubText.Text = $"{TokenPricing.FormatGroupedInt(snap.MatchingSessionCount)} сесс. · {TokenPricing.FormatGroupedInt(snap.TotalTurnCount)} ход.";

        // Heatmap subtitle
        if (snap.Heatmap.PeakDateLocal.HasValue && snap.Heatmap.PeakDayTokens > 0)
        {
            HeatmapSubtitleText.Text =
                $"{snap.Heatmap.ActiveDaysCount} дн. · Пик {snap.Heatmap.PeakDateLocal.Value:dd.MM} ({TokenPricing.FormatCompactTokens(snap.Heatmap.PeakDayTokens)})";
        }
        else
        {
            HeatmapSubtitleText.Text = "0 акт. дн.";
        }

        ChartTitleText.Text = selectedSpecificDay.HasValue
            ? $"Динамика {selectedSpecificDay.Value:dd.MM}"
            : "Динамика";

        BindModelsTable(snap);
        BindWorkspacesTable(snap);
        BindSurfacesTable(snap);
        BindSessionsTable(snap);

        RenderChart();
        RenderHeatmap();
    }

    private void SectionMode_Checked(object sender, RoutedEventArgs e)
    {
        if (BreakdownsRowGrid is null || SessionsCardBorder is null)
            return;

        if (sender is RadioButton { Tag: string mode })
        {
            BreakdownsRowGrid.Visibility = mode == "SessionsOnly" ? Visibility.Collapsed : Visibility.Visible;
            SessionsCardBorder.Visibility = mode == "BreakdownsOnly" ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void RenderActiveFilterChips(TokenDashboardFilter f)
    {
        ActiveFilterChipsPanel.Children.Clear();

        void AddChip(string text, Action onClear)
        {
            var btn = new Button
            {
                Style = (Style)FindResource("SmallBtnStyle"),
                Background = Freeze(Color.FromArgb(0x2E, 0x6E, 0x8B, 0xFF)),
                BorderBrush = Freeze(Color.FromArgb(0x66, 0x6E, 0x8B, 0xFF)),
                Foreground = TextPrimaryBrush,
                Margin = new Thickness(0, 2, 8, 2),
                Padding = new Thickness(10, 3, 10, 3),
                Content = $"{text}  ✕",
            };
            btn.Click += (_, _) => onClear();
            ActiveFilterChipsPanel.Children.Add(btn);
        }

        if (f.SpecificDayLocal.HasValue)
        {
            AddChip($"📅 День: {f.SpecificDayLocal.Value:dd.MM.yyyy}", () =>
            {
                selectedSpecificDay = null;
                RebuildDashboard(resetPages: true);
            });
        }

        if (f.Surface.HasValue)
        {
            AddChip($"Источник: {TokenUsageAggregator.GetSurfaceLabel(f.Surface.Value)}", () =>
            {
                suppressFilterEvents = true;
                SurfaceCombo.SelectedIndex = 0;
                suppressFilterEvents = false;
                RebuildDashboard(resetPages: true);
            });
        }

        if (!string.IsNullOrWhiteSpace(f.ModelDisplayName))
        {
            AddChip($"Модель: {f.ModelDisplayName}", () =>
            {
                suppressFilterEvents = true;
                ModelCombo.SelectedIndex = 0;
                suppressFilterEvents = false;
                RebuildDashboard(resetPages: true);
            });
        }

        if (!string.IsNullOrWhiteSpace(f.WorkspaceKey))
        {
            var wsLabel = System.IO.Path.GetFileName(f.WorkspaceKey.TrimEnd('\\'));
            if (string.IsNullOrWhiteSpace(wsLabel)) wsLabel = f.WorkspaceKey;
            AddChip($"Папка: {wsLabel}", () =>
            {
                suppressFilterEvents = true;
                WorkspaceCombo.SelectedIndex = 0;
                suppressFilterEvents = false;
                RebuildDashboard(resetPages: true);
            });
        }

        if (!string.IsNullOrWhiteSpace(f.SearchQuery))
        {
            AddChip($"Поиск: «{f.SearchQuery.Trim()}»", () => SearchBox.Text = string.Empty);
        }

        if (ActiveFilterChipsPanel.Children.Count > 1)
        {
            var resetAll = new Button
            {
                Style = (Style)FindResource("SmallBtnStyle"),
                Content = "Сбросить все",
                Margin = new Thickness(2, 2, 0, 2),
                Padding = new Thickness(10, 3, 10, 3),
            };
            resetAll.Click += (_, _) =>
            {
                suppressFilterEvents = true;
                selectedSpecificDay = null;
                SurfaceCombo.SelectedIndex = 0;
                ModelCombo.SelectedIndex = 0;
                WorkspaceCombo.SelectedIndex = 0;
                SearchBox.Text = string.Empty;
                suppressFilterEvents = false;
                RebuildDashboard(resetPages: true);
            };
            ActiveFilterChipsPanel.Children.Add(resetAll);
        }

        ActiveFilterChipsPanel.Visibility = ActiveFilterChipsPanel.Children.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    #region Models Table (Sorting + 10-Row Pagination + Cross-Filter)

    private void BindModelsTable(TokenDashboardSnapshot snap)
    {
        UpdateSortHeaderButtons(ModelsCardBorder, modelsSortCol, modelsSortDesc, new Dictionary<string, string>
        {
            ["Name"] = "Модель",
            ["Turns"] = "Ходы",
            ["Input"] = "Input",
            ["GenOut"] = "Out+Thk",
            ["Speed"] = "tok/s",
            ["Total"] = "Всего",
            ["Cost"] = "API $",
            ["Share"] = "%",
        });

        IEnumerable<ModelUsageRow> sorted = modelsSortCol switch
        {
            "Name" => Order(snap.Models, x => x.ModelDisplayName, modelsSortDesc),
            "Turns" => Order(snap.Models, x => x.TurnCount, modelsSortDesc),
            "Input" => Order(snap.Models, x => x.InputTokens, modelsSortDesc),
            "GenOut" => Order(snap.Models, x => x.OutputTokens + x.ThinkingTokens, modelsSortDesc),
            "Speed" => Order(snap.Models, x => x.TokensPerSecond, modelsSortDesc),
            "Cost" => Order(snap.Models, x => x.CostUsd, modelsSortDesc),
            "Share" => Order(snap.Models, x => x.SharePercent, modelsSortDesc),
            _ => Order(snap.Models, x => x.TotalTokens, modelsSortDesc),
        };

        var list = sorted.ToList();
        ModelsHeaderText.Text = $"По моделям ({list.Count})";

        var pageSlice = Paginate(
            list,
            ref modelsPageIndex,
            ModelsPagerBar,
            ModelsPagerInfoText,
            ModelsPageLabelText,
            ModelsPrevBtn,
            ModelsNextBtn);

        var activeModel = snap.AppliedFilter.ModelDisplayName;
        ModelsItemsControl.ItemsSource = pageSlice.Select(m =>
        {
            bool hasSpd = m.TokensPerSecond > 0;
            string sub = hasSpd
                ? $"{m.ProviderName} · {m.SessionCount} сесс. · TTFT {FormatTtftCompact(m.AvgTtftSeconds)}"
                : $"{m.ProviderName} · {m.SessionCount} сесс.";
            string speedTip = hasSpd
                ? "\n" + FormatSpeedTooltip(m.TokensPerSecond, m.E2ETokensPerSecond, m.AvgTtftSeconds, m.StreamDurationMs, m.TtftMs)
                : string.Empty;
            return new ModelRowVM(
                RawKey: m.ModelDisplayName,
                RowBackground: string.Equals(activeModel, m.ModelDisplayName, StringComparison.OrdinalIgnoreCase)
                    ? SelectedRowBrush
                    : TransparentRowBrush,
                Name: m.ModelDisplayName,
                Subtitle: sub,
                RowTooltip: $"{m.ModelDisplayName}\nInput: {TokenPricing.FormatCompactTokens(m.InputTokens)} · Thinking: {TokenPricing.FormatCompactTokens(m.ThinkingTokens)} · Output: {TokenPricing.FormatCompactTokens(m.OutputTokens)} · Cache: {TokenPricing.FormatCompactTokens(m.CacheTokens)}{speedTip}\nНажмите для фильтра по модели",
                Turns: TokenPricing.FormatGroupedInt(m.TurnCount),
                Input: TokenPricing.FormatCompactTokens(m.InputTokens),
                GenOut: TokenPricing.FormatCompactTokens(m.OutputTokens + m.ThinkingTokens),
                Speed: hasSpd ? FormatSpeedCompact(m.TokensPerSecond) : "—",
                SpeedForeground: hasSpd ? GetSpeedBrush(m.TokensPerSecond) : TextDimBrush,
                Total: TokenPricing.FormatCompactTokens(m.TotalTokens),
                Cost: TokenPricing.FormatApproxUsd(m.CostUsd),
                ShareText: TokenPricing.FormatPercent(m.SharePercent));
        }).ToList();
    }

    private void ModelsSort_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string col } && currentSnapshot is not null)
        {
            ToggleSort(ref modelsSortCol, ref modelsSortDesc, col, defaultDesc: col != "Name");
            modelsPageIndex = 0;
            BindModelsTable(currentSnapshot);
        }
    }

    private void ModelsPrev_Click(object sender, RoutedEventArgs e)
    {
        if (currentSnapshot is null || modelsPageIndex <= 0) return;
        modelsPageIndex--;
        BindModelsTable(currentSnapshot);
    }

    private void ModelsNext_Click(object sender, RoutedEventArgs e)
    {
        if (currentSnapshot is null) return;
        modelsPageIndex++;
        BindModelsTable(currentSnapshot);
    }

    private void ModelRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string modelName } || string.IsNullOrWhiteSpace(modelName))
            return;

        suppressFilterEvents = true;
        var current = (ModelCombo.SelectedItem as ComboChoice<string?>)?.Value;
        if (string.Equals(current, modelName, StringComparison.OrdinalIgnoreCase))
        {
            ModelCombo.SelectedIndex = 0;
        }
        else if (ModelCombo.ItemsSource is IList<ComboChoice<string?>> items)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (string.Equals(items[i].Value, modelName, StringComparison.OrdinalIgnoreCase))
                {
                    ModelCombo.SelectedIndex = i;
                    break;
                }
            }
        }
        suppressFilterEvents = false;
        RebuildDashboard(resetPages: true);
    }

    #endregion

    #region Workspaces Table (Sorting + 10-Row Pagination + Cross-Filter)

    private void BindWorkspacesTable(TokenDashboardSnapshot snap)
    {
        UpdateSortHeaderButtons(WorkspacesCardBorder, workspacesSortCol, workspacesSortDesc, new Dictionary<string, string>
        {
            ["Name"] = "Рабочая папка",
            ["Sessions"] = "Сесс.",
            ["Turns"] = "Ходы",
            ["Input"] = "Input",
            ["Total"] = "Всего",
            ["Cost"] = "API $",
            ["Share"] = "%",
        });

        IEnumerable<WorkspaceUsageRow> sorted = workspacesSortCol switch
        {
            "Name" => Order(snap.Workspaces, x => x.Name, workspacesSortDesc),
            "Sessions" => Order(snap.Workspaces, x => x.SessionCount, workspacesSortDesc),
            "Turns" => Order(snap.Workspaces, x => x.TurnCount, workspacesSortDesc),
            "Input" => Order(snap.Workspaces, x => x.InputTokens, workspacesSortDesc),
            "Cost" => Order(snap.Workspaces, x => x.CostUsd, workspacesSortDesc),
            "Share" => Order(snap.Workspaces, x => x.SharePercent, workspacesSortDesc),
            _ => Order(snap.Workspaces, x => x.TotalTokens, workspacesSortDesc),
        };

        var list = sorted.ToList();
        WorkspacesHeaderText.Text = $"По рабочим папкам ({list.Count})";

        var pageSlice = Paginate(
            list,
            ref workspacesPageIndex,
            WorkspacesPagerBar,
            WorkspacesPagerInfoText,
            WorkspacesPageLabelText,
            WorkspacesPrevBtn,
            WorkspacesNextBtn);

        var activeWs = snap.AppliedFilter.WorkspaceKey;
        WorkspacesItemsControl.ItemsSource = pageSlice.Select(w => new WorkspaceRowVM(
            RawKey: w.Key,
            RowBackground: string.Equals(activeWs, w.Key, StringComparison.OrdinalIgnoreCase)
                ? SelectedRowBrush
                : TransparentRowBrush,
            Name: w.Name,
            FullPath: string.IsNullOrWhiteSpace(w.FullPath) ? "—" : w.FullPath,
            RowTooltip: $"{(string.IsNullOrWhiteSpace(w.FullPath) ? w.Name : w.FullPath)}\nInput: {TokenPricing.FormatCompactTokens(w.InputTokens)} · Thinking: {TokenPricing.FormatCompactTokens(w.ThinkingTokens)} · Output: {TokenPricing.FormatCompactTokens(w.OutputTokens)} · Cache: {TokenPricing.FormatCompactTokens(w.CacheTokens)}\nНажмите для фильтра по папке",
            Sessions: TokenPricing.FormatGroupedInt(w.SessionCount),
            Turns: TokenPricing.FormatGroupedInt(w.TurnCount),
            Input: TokenPricing.FormatCompactTokens(w.InputTokens),
            Total: TokenPricing.FormatCompactTokens(w.TotalTokens),
            Cost: TokenPricing.FormatApproxUsd(w.CostUsd),
            ShareText: TokenPricing.FormatPercent(w.SharePercent))).ToList();
    }

    private void WorkspacesSort_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string col } && currentSnapshot is not null)
        {
            ToggleSort(ref workspacesSortCol, ref workspacesSortDesc, col, defaultDesc: col != "Name");
            workspacesPageIndex = 0;
            BindWorkspacesTable(currentSnapshot);
        }
    }

    private void WorkspacesPrev_Click(object sender, RoutedEventArgs e)
    {
        if (currentSnapshot is null || workspacesPageIndex <= 0) return;
        workspacesPageIndex--;
        BindWorkspacesTable(currentSnapshot);
    }

    private void WorkspacesNext_Click(object sender, RoutedEventArgs e)
    {
        if (currentSnapshot is null) return;
        workspacesPageIndex++;
        BindWorkspacesTable(currentSnapshot);
    }

    private void WorkspaceRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string wsKey } || string.IsNullOrWhiteSpace(wsKey))
            return;

        suppressFilterEvents = true;
        var current = (WorkspaceCombo.SelectedItem as ComboChoice<string?>)?.Value;
        if (string.Equals(current, wsKey, StringComparison.OrdinalIgnoreCase))
        {
            WorkspaceCombo.SelectedIndex = 0;
        }
        else if (WorkspaceCombo.ItemsSource is IList<ComboChoice<string?>> items)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (string.Equals(items[i].Value, wsKey, StringComparison.OrdinalIgnoreCase))
                {
                    WorkspaceCombo.SelectedIndex = i;
                    break;
                }
            }
        }
        suppressFilterEvents = false;
        RebuildDashboard(resetPages: true);
    }

    #endregion

    #region Surfaces Table (Sorting + Cross-Filter)

    private void BindSurfacesTable(TokenDashboardSnapshot snap)
    {
        UpdateSortHeaderButtons(SurfacesCardBorder, surfacesSortCol, surfacesSortDesc, new Dictionary<string, string>
        {
            ["Label"] = "Источник",
            ["Sessions"] = "Сесс.",
            ["Turns"] = "Ходы",
            ["Total"] = "Всего",
            ["Cost"] = "API $",
            ["Share"] = "%",
        });

        IEnumerable<SurfaceUsageRow> sorted = surfacesSortCol switch
        {
            "Label" => Order(snap.Surfaces, x => x.Label, surfacesSortDesc),
            "Sessions" => Order(snap.Surfaces, x => x.SessionCount, surfacesSortDesc),
            "Turns" => Order(snap.Surfaces, x => x.TurnCount, surfacesSortDesc),
            "Total" => Order(snap.Surfaces, x => x.TotalTokens, surfacesSortDesc),
            "Cost" => Order(snap.Surfaces, x => x.CostUsd, surfacesSortDesc),
            "Share" => Order(snap.Surfaces, x => x.SharePercent, surfacesSortDesc),
            _ => snap.Surfaces,
        };

        var activeSurf = snap.AppliedFilter.Surface;
        SurfacesItemsControl.ItemsSource = sorted.Select(s =>
        {
            var (bg, bd, fg) = GetSurfaceBrushes(s.Surface);
            return new SurfaceRowVM(
                RawSurface: s.Surface,
                RowBackground: activeSurf == s.Surface ? SelectedRowBrush : TransparentRowBrush,
                Label: s.Label,
                RowTooltip: $"{s.Label}: Input {TokenPricing.FormatCompactTokens(s.InputTokens)} · Thinking {TokenPricing.FormatCompactTokens(s.ThinkingTokens)} · Output {TokenPricing.FormatCompactTokens(s.OutputTokens)} · Cache {TokenPricing.FormatCompactTokens(s.CacheTokens)}\nНажмите для фильтра по источнику",
                BadgeBackground: bg,
                BadgeBorder: bd,
                BadgeForeground: fg,
                Sessions: TokenPricing.FormatGroupedInt(s.SessionCount),
                Turns: TokenPricing.FormatGroupedInt(s.TurnCount),
                Total: TokenPricing.FormatCompactTokens(s.TotalTokens),
                Cost: TokenPricing.FormatApproxUsd(s.CostUsd),
                ShareText: TokenPricing.FormatPercent(s.SharePercent));
        }).ToList();
    }

    private void SurfacesSort_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string col } && currentSnapshot is not null)
        {
            ToggleSort(ref surfacesSortCol, ref surfacesSortDesc, col, defaultDesc: col != "Label");
            BindSurfacesTable(currentSnapshot);
        }
    }

    private void SurfaceRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: SessionSurfaceKind sk })
            return;

        suppressFilterEvents = true;
        var current = (SurfaceCombo.SelectedItem as ComboChoice<SessionSurfaceKind?>)?.Value;
        if (current == sk)
        {
            SurfaceCombo.SelectedIndex = 0;
        }
        else if (SurfaceCombo.ItemsSource is IList<ComboChoice<SessionSurfaceKind?>> items)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Value == sk)
                {
                    SurfaceCombo.SelectedIndex = i;
                    break;
                }
            }
        }
        suppressFilterEvents = false;
        RebuildDashboard(resetPages: true);
    }

    #endregion

    #region Sessions Table (Sorting + 10-Row Pagination + Expandable Drill-Down)

    private void BindSessionsTable(TokenDashboardSnapshot snap)
    {
        UpdateSortHeaderButtons(SessionsCardBorder, sessionsSortCol, sessionsSortDesc, new Dictionary<string, string>
        {
            ["Title"] = "Диалог",
            ["Surface"] = "Источник",
            ["Model"] = "Модель",
            ["Turns"] = "Ходы",
            ["Input"] = "Input",
            ["Thinking"] = "Thinking",
            ["Output"] = "Output",
            ["Cache"] = "Cache",
            ["CacheHit"] = "Cache %",
            ["Speed"] = "tok/s",
            ["Total"] = "Всего",
            ["Cost"] = "API $",
            ["Updated"] = "Обновлено",
        });

        IEnumerable<SessionUsageRow> sorted = sessionsSortCol switch
        {
            "Title" => Order(snap.Sessions, x => x.Title, sessionsSortDesc),
            "Surface" => Order(snap.Sessions, x => x.SurfaceLabel, sessionsSortDesc),
            "Model" => Order(snap.Sessions, x => x.PrimaryModelLabel, sessionsSortDesc),
            "Turns" => Order(snap.Sessions, x => x.TurnCount, sessionsSortDesc),
            "Input" => Order(snap.Sessions, x => x.InputTokens, sessionsSortDesc),
            "Thinking" => Order(snap.Sessions, x => x.ThinkingTokens, sessionsSortDesc),
            "Output" => Order(snap.Sessions, x => x.OutputTokens, sessionsSortDesc),
            "Cache" => Order(snap.Sessions, x => x.CacheTokens, sessionsSortDesc),
            "CacheHit" => Order(snap.Sessions, x => x.CacheHitPercent, sessionsSortDesc),
            "Speed" => Order(snap.Sessions, x => x.TokensPerSecond, sessionsSortDesc),
            "Total" => Order(snap.Sessions, x => x.TotalTokens, sessionsSortDesc),
            "Cost" => Order(snap.Sessions, x => x.CostUsd, sessionsSortDesc),
            _ => Order(snap.Sessions, x => x.UpdatedAtMs, sessionsSortDesc),
        };

        var list = sorted.ToList();
        int totalCount = list.Count;
        SessionsHeaderText.Text = snap.TotalSessionsBeforeSearch != totalCount
            ? $"Список сессий ({totalCount} из {snap.TotalSessionsBeforeSearch})"
            : $"Список сессий ({totalCount})";

        var pageSlice = Paginate(
            list,
            ref sessionsPageIndex,
            SessionsPagerBar,
            SessionsPagerInfoText,
            SessionsPageLabelText,
            SessionsPrevBtn,
            SessionsNextBtn);

        SessionsItemsControl.ItemsSource = pageSlice.Select(s =>
        {
            var (bg, bd, fg) = GetSurfaceBrushes(s.Surface);
            bool hasTokens = s.TurnCount > 0;
            bool isExpanded = string.Equals(expandedSessionId, s.ConversationId, StringComparison.OrdinalIgnoreCase);

            var wsDisplay = string.IsNullOrWhiteSpace(s.WorkspaceName) ? "—" : s.WorkspaceName;
            bool hasPath = !string.IsNullOrWhiteSpace(s.WorkspacePath);
            bool folderExists = hasPath && Directory.Exists(s.WorkspacePath);

            bool hasSpeed = s.TokensPerSecond > 0;
            var metaParts = new List<string>
            {
                $"Шагов: {s.StepCount}",
                $"Cache Hit: {TokenPricing.FormatPercent(s.CacheHitPercent)}",
            };
            if (hasSpeed)
            {
                metaParts.Add($"Скорость: {FormatSpeedCompact(s.TokensPerSecond)} (E2E {FormatSpeedCompact(s.E2ETokensPerSecond)})");
                metaParts.Add($"TTFT: {FormatTtftCompact(s.AvgTtftSeconds)}");
            }
            if (s.CreatedAtMs > 0)
                metaParts.Add($"Создана: {FormatUpdatedAt(s.CreatedAtMs)}");
            if (!string.IsNullOrWhiteSpace(s.AgentName))
                metaParts.Add($"Агент: {s.AgentName}");
            if (!string.IsNullOrWhiteSpace(s.ParentConversationId))
                metaParts.Add($"Родитель: #{TokenUsageScanner.ShortConversationId(s.ParentConversationId!)}");

            var detailLine2 = hasPath
                ? $"ID: {s.ConversationId}   ·   Папка: {s.WorkspacePath}"
                : $"ID: {s.ConversationId}";

            var breakdownVms = s.ModelBreakdowns.Select(mb =>
            {
                bool mbHasSpd = mb.TokensPerSecond > 0;
                return new SessionModelDetailVM(
                    ModelName: mb.ModelDisplayName,
                    TurnsText: $"{mb.TurnCount} ход.",
                    InputText: $"In: {TokenPricing.FormatCompactTokens(mb.InputTokens)}",
                    ThinkingText: $"Think: {TokenPricing.FormatCompactTokens(mb.ThinkingTokens)}",
                    OutputText: $"Out: {TokenPricing.FormatCompactTokens(mb.OutputTokens)}",
                    CacheText: $"Cache: {TokenPricing.FormatCompactTokens(mb.CacheTokens)}",
                    SpeedText: mbHasSpd ? FormatSpeedCompact(mb.TokensPerSecond) : "—",
                    SpeedTooltip: mbHasSpd
                        ? FormatSpeedTooltip(mb.TokensPerSecond, mb.E2ETokensPerSecond, mb.AvgTtftSeconds, mb.StreamDurationMs, mb.TtftMs)
                        : "Нет данных тайминга",
                    TotalText: TokenPricing.FormatCompactTokens(mb.TotalTokens),
                    CostText: TokenPricing.FormatApproxUsd(mb.CostUsd),
                    ShareText: TokenPricing.FormatPercent(mb.SharePercent));
            }).ToList();

            var children = s.ChildSessions;
            bool hasChildren = children.Count > 0;
            var childVms = hasChildren
                ? children.Select(ch =>
                {
                    var (cbg, cbd, cfg) = GetSurfaceBrushes(ch.Surface);
                    var subParts = new List<string> { $"#{ch.ShortId}" };
                    if (!string.IsNullOrWhiteSpace(ch.AgentName))
                        subParts.Add($"агент: {ch.AgentName}");
                    subParts.Add($"Cache Hit: {TokenPricing.FormatPercent(ch.CacheHitPercent)}");
                    if (ch.TokensPerSecond > 0)
                        subParts.Add($"{FormatSpeedCompact(ch.TokensPerSecond)} · TTFT {FormatTtftCompact(ch.AvgTtftSeconds)}");
                    string chSpeedTip = ch.TokensPerSecond > 0
                        ? "\n" + FormatSpeedTooltip(ch.TokensPerSecond, ch.E2ETokensPerSecond, ch.AvgTtftSeconds, ch.StreamDurationMs, ch.TtftMs)
                        : string.Empty;
                    return new SessionChildDetailVM(
                        ConversationId: ch.ConversationId,
                        Title: ch.Title,
                        Subtitle: string.Join(" · ", subParts),
                        FullTooltip: $"{ch.Title}\nID: {ch.ConversationId}\nInput: {TokenPricing.FormatCompactTokens(ch.InputTokens)} · Thinking: {TokenPricing.FormatCompactTokens(ch.ThinkingTokens)} · Output: {TokenPricing.FormatCompactTokens(ch.OutputTokens)} · Cache: {TokenPricing.FormatCompactTokens(ch.CacheTokens)}{chSpeedTip}",
                        SurfaceLabel: ch.SurfaceLabel,
                        BadgeBackground: cbg,
                        BadgeBorder: cbd,
                        BadgeForeground: cfg,
                        ModelLabel: ch.PrimaryModelLabel,
                        TurnsText: $"{ch.TurnCount} ход.",
                        TotalText: TokenPricing.FormatCompactTokens(ch.TotalTokens),
                        CostText: TokenPricing.FormatApproxUsd(ch.CostUsd));
                }).ToList()
                : new List<SessionChildDetailVM>();

            string childHeader = hasChildren
                ? $"Вложенные субагенты и воркеры ({children.Count})   ·   Основной диалог: {TokenPricing.FormatCompactTokens(s.OwnTotalTokens)} ({s.OwnTurnCount} ход., {TokenPricing.FormatApproxUsd(s.OwnCostUsd)})"
                : string.Empty;

            return new SessionRowVM(
                ConversationId: s.ConversationId,
                WorkspacePath: s.WorkspacePath,
                RowBackground: isExpanded ? SelectedRowBrush : TransparentRowBrush,
                ExpandChevron: isExpanded ? "▾" : "▸",
                DetailVisibility: isExpanded ? Visibility.Visible : Visibility.Collapsed,
                Title: s.Title,
                Subtitle: $"{wsDisplay} · #{s.ShortId}",
                ChildBadgeVisibility: hasChildren ? Visibility.Visible : Visibility.Collapsed,
                ChildBadgeText: hasChildren ? $"+{children.Count}" : string.Empty,
                ChildBadgeTooltip: hasChildren
                    ? $"Суммарно включает {children.Count} вложенных субагентов/воркеров (основной диалог: {TokenPricing.FormatCompactTokens(s.OwnTotalTokens)}, {TokenPricing.FormatApproxUsd(s.OwnCostUsd)})"
                    : string.Empty,
                SurfaceLabel: s.SurfaceLabel,
                BadgeBackground: bg,
                BadgeBorder: bd,
                BadgeForeground: fg,
                ModelLabel: s.PrimaryModelLabel,
                ModelForeground: hasTokens ? TextPrimaryBrush : TextDimBrush,
                ModelTooltip: s.ModelsTooltip,
                Turns: TokenPricing.FormatGroupedInt(s.TurnCount),
                Input: TokenPricing.FormatCompactTokens(s.InputTokens),
                Thinking: TokenPricing.FormatCompactTokens(s.ThinkingTokens),
                Output: TokenPricing.FormatCompactTokens(s.OutputTokens),
                Cache: TokenPricing.FormatCompactTokens(s.CacheTokens),
                CacheHit: hasTokens ? TokenPricing.FormatPercent(s.CacheHitPercent) : "—",
                CacheHitForeground: !hasTokens
                    ? TextDimBrush
                    : s.CacheHitPercent >= 75.0
                        ? HighCacheHitBrush
                        : s.CacheHitPercent >= 40.0
                            ? TextPrimaryBrush
                            : TextSubtleBrush,
                Speed: hasSpeed ? FormatSpeedCompact(s.TokensPerSecond) : "—",
                SpeedForeground: hasSpeed ? GetSpeedBrush(s.TokensPerSecond) : TextDimBrush,
                SpeedTooltip: hasSpeed
                    ? FormatSpeedTooltip(s.TokensPerSecond, s.E2ETokensPerSecond, s.AvgTtftSeconds, s.StreamDurationMs, s.TtftMs)
                    : "Нет данных о времени генерации",
                Total: TokenPricing.FormatCompactTokens(s.TotalTokens),
                Cost: TokenPricing.FormatApproxUsd(s.CostUsd),
                UpdatedText: FormatUpdatedAt(s.UpdatedAtMs),
                DetailMetaLine1: string.Join("   ·   ", metaParts),
                DetailMetaLine2: detailLine2,
                WorkspaceActionsVisibility: hasPath ? Visibility.Visible : Visibility.Collapsed,
                OpenFolderVisibility: folderExists ? Visibility.Visible : Visibility.Collapsed,
                ModelBreakdowns: breakdownVms,
                ChildrenSectionVisibility: hasChildren ? Visibility.Visible : Visibility.Collapsed,
                ChildrenHeaderText: childHeader,
                ChildDetails: childVms);
        }).ToList();
    }

    private void SessionsSort_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string col } && currentSnapshot is not null)
        {
            bool textCol = col is "Title" or "Surface" or "Model";
            ToggleSort(ref sessionsSortCol, ref sessionsSortDesc, col, defaultDesc: !textCol);
            sessionsPageIndex = 0;
            BindSessionsTable(currentSnapshot);
        }
    }

    private void SessionsPrev_Click(object sender, RoutedEventArgs e)
    {
        if (currentSnapshot is null || sessionsPageIndex <= 0) return;
        sessionsPageIndex--;
        BindSessionsTable(currentSnapshot);
    }

    private void SessionsNext_Click(object sender, RoutedEventArgs e)
    {
        if (currentSnapshot is null) return;
        sessionsPageIndex++;
        BindSessionsTable(currentSnapshot);
    }

    private void SessionRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string cid } || currentSnapshot is null)
            return;

        expandedSessionId = string.Equals(expandedSessionId, cid, StringComparison.OrdinalIgnoreCase)
            ? null
            : cid;
        BindSessionsTable(currentSnapshot);
    }

    private void CopySessionId_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string cid } && !string.IsNullOrWhiteSpace(cid))
        {
            try { Clipboard.SetText(cid); } catch { }
        }
    }

    private void CopyWorkspacePath_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path } && !string.IsNullOrWhiteSpace(path))
        {
            try { Clipboard.SetText(path); } catch { }
        }
    }

    private void OpenWorkspaceFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path } && !string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{path}\"",
                    UseShellExecute = true,
                });
            }
            catch { }
        }
    }

    #endregion

    #region Trend Chart (Line + Stacked Bars)

    private void RenderChart()
    {
        TrendChartCanvas.Children.Clear();
        TrendOverlayCanvas.Children.Clear();
        chartPixelPoints.Clear();

        if (currentSnapshot is null)
            return;

        MetricTabsPanel.Visibility = isStackedChartMode ? Visibility.Collapsed : Visibility.Visible;
        StackLegendPanel.Visibility = isStackedChartMode ? Visibility.Visible : Visibility.Collapsed;

        var pts = currentSnapshot.ChartPoints;
        var activeMetric = isStackedChartMode ? ChartMetricKind.TotalTokens : selectedChartMetric;
        var strokeColor = GetMetricColor(activeMetric);
        var strokeBrush = Freeze(strokeColor);

        ChartHeadlineValueText.Foreground = strokeBrush;
        ChartHeadlineValueText.Text = FormatChartHeadline(currentSnapshot, activeMetric);

        double w = TrendChartCanvas.ActualWidth;
        double h = TrendChartCanvas.ActualHeight;
        if (w < 80 || h < 60 || pts.Count == 0)
            return;

        const double padLeft = 56;
        const double padRight = 18;
        const double padTop = 26;
        const double padBottom = 28;

        double plotW = Math.Max(10, w - padLeft - padRight);
        double plotH = Math.Max(10, h - padTop - padBottom);
        double baselineY = padTop + plotH;

        double maxVal = 0;
        int peakIdx = -1;
        for (int i = 0; i < pts.Count; i++)
        {
            double v = pts[i].GetMetricValue(activeMetric);
            if (v > maxVal)
            {
                maxVal = v;
                peakIdx = i;
            }
        }

        double yCeiling = maxVal > 0 ? maxVal * 1.13 : 1.0;

        for (int g = 0; g <= 2; g++)
        {
            double frac = g / 2.0;
            double y = baselineY - frac * plotH;
            TrendChartCanvas.Children.Add(new Line
            {
                X1 = padLeft,
                X2 = padLeft + plotW,
                Y1 = y,
                Y2 = y,
                Stroke = GridLineBrush,
                StrokeThickness = 1,
                StrokeDashArray = g == 0 ? null : new DoubleCollection { 3, 3 },
            });

            double labelVal = maxVal > 0 ? yCeiling * frac : 0;
            var yLbl = new TextBlock
            {
                Text = FormatMetricAxisValue(labelVal, activeMetric),
                FontSize = 11.5,
                Foreground = AxisLabelBrush,
            };
            yLbl.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(yLbl, Math.Max(0, padLeft - yLbl.DesiredSize.Width - 8));
            Canvas.SetTop(yLbl, y - yLbl.DesiredSize.Height / 2);
            TrendChartCanvas.Children.Add(yLbl);
        }

        if (isStackedChartMode)
        {
            double slotW = plotW / pts.Count;
            double barW = Math.Clamp(slotW * 0.66, 3.0, 30.0);

            for (int i = 0; i < pts.Count; i++)
            {
                double cx = padLeft + (i + 0.5) * slotW;
                double totV = pts[i].TotalTokens;
                double topY = baselineY - (totV / yCeiling) * plotH;
                chartPixelPoints.Add(new Point(cx, Math.Clamp(topY, padTop, baselineY)));

                if (totV <= 0)
                    continue;

                double curBottom = baselineY;
                DrawStackSegment(cx, barW, pts[i].CacheTokens, yCeiling, plotH, ref curBottom, StackCacheBrush);
                DrawStackSegment(cx, barW, pts[i].InputTokens, yCeiling, plotH, ref curBottom, StackInputBrush);
                DrawStackSegment(cx, barW, pts[i].OutputTokens, yCeiling, plotH, ref curBottom, StackOutputBrush);
                DrawStackSegment(cx, barW, pts[i].ThinkingTokens, yCeiling, plotH, ref curBottom, StackThinkBrush);
            }
        }
        else
        {
            for (int i = 0; i < pts.Count; i++)
            {
                double x = pts.Count == 1
                    ? padLeft + plotW / 2
                    : padLeft + (i / (double)(pts.Count - 1)) * plotW;
                double v = pts[i].GetMetricValue(activeMetric);
                double y = baselineY - (v / yCeiling) * plotH;
                chartPixelPoints.Add(new Point(x, Math.Clamp(y, padTop, baselineY)));
            }

            if (chartPixelPoints.Count >= 2)
            {
                var areaGeom = BuildMonotoneCurveGeometry(chartPixelPoints, closeArea: true, baselineY: baselineY);
                var areaFill = new LinearGradientBrush(
                    Color.FromArgb(0x52, strokeColor.R, strokeColor.G, strokeColor.B),
                    Color.FromArgb(0x04, strokeColor.R, strokeColor.G, strokeColor.B),
                    new Point(0, 0),
                    new Point(0, 1));
                areaFill.Freeze();

                TrendChartCanvas.Children.Add(new System.Windows.Shapes.Path { Data = areaGeom, Fill = areaFill });

                var lineGeom = BuildMonotoneCurveGeometry(chartPixelPoints, closeArea: false, baselineY: baselineY);
                TrendChartCanvas.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = lineGeom,
                    Stroke = strokeBrush,
                    StrokeThickness = 2.4,
                    StrokeLineJoin = PenLineJoin.Round,
                });
            }

            for (int i = 0; i < chartPixelPoints.Count; i++)
            {
                if (pts[i].GetMetricValue(activeMetric) <= 0 && chartPixelPoints.Count > 1)
                    continue;
                var p = chartPixelPoints[i];
                var dot = new Ellipse
                {
                    Width = i == peakIdx ? 7.5 : 5,
                    Height = i == peakIdx ? 7.5 : 5,
                    Fill = strokeBrush,
                };
                Canvas.SetLeft(dot, p.X - dot.Width / 2);
                Canvas.SetTop(dot, p.Y - dot.Height / 2);
                TrendChartCanvas.Children.Add(dot);
            }
        }

        if (peakIdx >= 0 && maxVal > 0 && peakIdx < chartPixelPoints.Count)
        {
            var pk = chartPixelPoints[peakIdx];
            var badge = new Border
            {
                Background = Freeze(Color.FromArgb(0xE8, 0x1A, 0x22, 0x34)),
                BorderBrush = strokeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 1, 6, 1),
                Child = new TextBlock
                {
                    Text = FormatMetricPointValue(maxVal, activeMetric),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextPrimaryBrush,
                },
            };
            badge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double bx = Math.Clamp(pk.X - badge.DesiredSize.Width / 2, padLeft, w - padRight - badge.DesiredSize.Width);
            double by = Math.Max(2, pk.Y - badge.DesiredSize.Height - 6);
            Canvas.SetLeft(badge, bx);
            Canvas.SetTop(badge, by);
            TrendChartCanvas.Children.Add(badge);
        }

        int step = Math.Max(1, (int)Math.Ceiling(pts.Count / 7.0));
        for (int i = 0; i < pts.Count; i += step)
            DrawXAxisTick(pts[i].AxisLabel, chartPixelPoints[i].X, baselineY + 6);

        if ((pts.Count - 1) % step != 0 && pts.Count > 1)
        {
            int last = pts.Count - 1;
            if (chartPixelPoints[last].X - chartPixelPoints[(pts.Count - 1) / step * step].X > 42)
                DrawXAxisTick(pts[last].AxisLabel, chartPixelPoints[last].X, baselineY + 6);
        }
    }

    private void DrawStackSegment(
        double centerX,
        double barWidth,
        long tokens,
        double yCeiling,
        double plotH,
        ref double curBottomY,
        Brush fill)
    {
        if (tokens <= 0) return;
        double segH = Math.Max(1.2, (tokens / yCeiling) * plotH);
        double topY = Math.Max(26, curBottomY - segH);
        double actualH = Math.Max(0, curBottomY - topY);
        if (actualH <= 0) return;

        var rect = new Rectangle
        {
            Width = barWidth,
            Height = actualH,
            Fill = fill,
            RadiusX = 2,
            RadiusY = 2,
        };
        Canvas.SetLeft(rect, centerX - barWidth / 2);
        Canvas.SetTop(rect, topY);
        TrendChartCanvas.Children.Add(rect);
        curBottomY = topY;
    }

    private void DrawXAxisTick(string text, double centerX, double topY)
    {
        var lbl = new TextBlock
        {
            Text = text,
            FontSize = 11.5,
            Foreground = AxisLabelBrush,
        };
        lbl.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(lbl, centerX - lbl.DesiredSize.Width / 2);
        Canvas.SetTop(lbl, topY);
        TrendChartCanvas.Children.Add(lbl);
    }

    private void ChartHost_MouseMove(object sender, MouseEventArgs e)
    {
        TrendOverlayCanvas.Children.Clear();
        if (currentSnapshot is null || chartPixelPoints.Count == 0)
            return;

        var pos = e.GetPosition(TrendChartCanvas);
        int nearest = 0;
        double bestDist = double.MaxValue;
        for (int i = 0; i < chartPixelPoints.Count; i++)
        {
            double d = Math.Abs(chartPixelPoints[i].X - pos.X);
            if (d < bestDist)
            {
                bestDist = d;
                nearest = i;
            }
        }

        if (bestDist > 64)
            return;

        var pt = chartPixelPoints[nearest];
        var bucket = currentSnapshot.ChartPoints[nearest];
        var activeMetric = isStackedChartMode ? ChartMetricKind.TotalTokens : selectedChartMetric;
        var strokeColor = GetMetricColor(activeMetric);
        var strokeBrush = Freeze(strokeColor);

        double h = TrendChartCanvas.ActualHeight;
        double w = TrendChartCanvas.ActualWidth;

        TrendOverlayCanvas.Children.Add(new Line
        {
            X1 = pt.X,
            X2 = pt.X,
            Y1 = 20,
            Y2 = Math.Max(20, h - 28),
            Stroke = Freeze(Color.FromArgb(0x88, strokeColor.R, strokeColor.G, strokeColor.B)),
            StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection { 3, 3 },
        });

        var ring = new Ellipse
        {
            Width = 9,
            Height = 9,
            Fill = Freeze(Color.FromRgb(0x15, 0x1A, 0x24)),
            Stroke = strokeBrush,
            StrokeThickness = 2.3,
        };
        Canvas.SetLeft(ring, pt.X - 4.5);
        Canvas.SetTop(ring, pt.Y - 4.5);
        TrendOverlayCanvas.Children.Add(ring);

        var tipBox = BuildChartTooltipCard(bucket, activeMetric, strokeBrush);
        tipBox.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        double tx = pt.X + 14;
        if (tx + tipBox.DesiredSize.Width > w - 8)
            tx = Math.Max(8, pt.X - tipBox.DesiredSize.Width - 14);
        double ty = Math.Clamp(pt.Y - tipBox.DesiredSize.Height / 2, 6, Math.Max(6, h - tipBox.DesiredSize.Height - 28));

        Canvas.SetLeft(tipBox, Math.Round(tx));
        Canvas.SetTop(tipBox, Math.Round(ty));
        TrendOverlayCanvas.Children.Add(tipBox);
    }

    private static FrameworkElement BuildChartTooltipCard(ChartBucketPoint bucket, ChartMetricKind activeMetric, Brush accentBrush)
    {
        var content = new StackPanel { Margin = new Thickness(12, 9, 12, 10) };

        // Header: Date (left) + Turns & Cost (right)
        var header = new DockPanel();
        var turnsCost = new TextBlock
        {
            Text = $"{bucket.TurnCount} ход. · {TokenPricing.FormatApproxUsd(bucket.CostUsd)}",
            FontSize = 11.5,
            Foreground = TextSubtleBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0),
        };
        DockPanel.SetDock(turnsCost, Dock.Right);
        header.Children.Add(turnsCost);
        header.Children.Add(new TextBlock
        {
            Text = bucket.TooltipTitle,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        content.Children.Add(header);

        // Hero value for currently selected chart metric
        var (heroVal, heroUnit) = FormatChartTooltipHero(bucket, activeMetric);
        var heroRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 3, 0, 0),
        };
        heroRow.Children.Add(new TextBlock
        {
            Text = heroVal,
            FontSize = 17,
            FontWeight = FontWeights.Bold,
            Foreground = accentBrush,
            VerticalAlignment = VerticalAlignment.Bottom,
        });
        if (!string.IsNullOrEmpty(heroUnit))
        {
            heroRow.Children.Add(new TextBlock
            {
                Text = heroUnit,
                FontSize = 11.5,
                Foreground = TextDimBrush,
                Margin = new Thickness(6, 0, 0, 2),
                VerticalAlignment = VerticalAlignment.Bottom,
            });
        }
        content.Children.Add(heroRow);

        // Divider
        var dividerBrush = Freeze(Color.FromRgb(0x25, 0x2F, 0x43));
        content.Children.Add(new Border
        {
            Height = 1,
            Background = dividerBrush,
            Margin = new Thickness(0, 7, 0, 7),
        });

        // 2x2 token breakdown grid with color dots & crisp right-aligned numbers
        var tokGrid = new Grid();
        tokGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tokGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        tokGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tokGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        tokGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(4) });
        tokGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        AddTooltipMetricCell(tokGrid, 0, 0, StackInputBrush, "In", TokenPricing.FormatCompactTokens(bucket.InputTokens));
        AddTooltipMetricCell(tokGrid, 0, 2, StackThinkBrush, "Think", TokenPricing.FormatCompactTokens(bucket.ThinkingTokens));
        AddTooltipMetricCell(tokGrid, 2, 0, StackOutputBrush, "Out", TokenPricing.FormatCompactTokens(bucket.OutputTokens));
        AddTooltipMetricCell(tokGrid, 2, 2, StackCacheBrush, "Cache", TokenPricing.FormatCompactTokens(bucket.CacheTokens));
        content.Children.Add(tokGrid);

        // Speed & TTFT footer strip (when timing data exists)
        if (bucket.TokensPerSecond > 0)
        {
            content.Children.Add(new Border
            {
                Height = 1,
                Background = dividerBrush,
                Margin = new Thickness(0, 7, 0, 7),
            });

            var speedGrid = new Grid();
            speedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            speedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            speedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            AddTooltipStatColumn(speedGrid, 0, "Скорость", FormatSpeedCompact(bucket.TokensPerSecond), FastSpeedBrush, HorizontalAlignment.Left);
            AddTooltipStatColumn(speedGrid, 1, "E2E", FormatSpeedCompact(bucket.E2ETokensPerSecond), TextPrimaryBrush, HorizontalAlignment.Center);
            AddTooltipStatColumn(speedGrid, 2, "TTFT", FormatTtftCompact(bucket.AvgTtftSeconds), Freeze(Color.FromRgb(0xF4, 0x72, 0xB6)), HorizontalAlignment.Right);
            content.Children.Add(speedGrid);
        }

        return WrapTooltipCard(content, accentBrush, minWidth: 238, shadowBlur: 18);
    }

    private static Grid WrapTooltipCard(UIElement content, Brush? topAccentBrush, double minWidth, double shadowBlur)
    {
        var bgBrush = Freeze(Color.FromRgb(0x0E, 0x13, 0x1D));
        var borderBrush = Freeze(Color.FromRgb(0x3B, 0x4B, 0x68));

        var root = new Grid
        {
            MinWidth = minWidth,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
        };

        // Shadow lives on a separate sibling backdrop so WPF keeps crisp ClearType text rendering on the foreground content
        root.Children.Add(new Border
        {
            Background = bgBrush,
            CornerRadius = new CornerRadius(9),
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = shadowBlur,
                ShadowDepth = 4,
                Direction = 270,
                Opacity = 0.72,
            },
        });

        var inner = new StackPanel();
        if (topAccentBrush is not null)
        {
            inner.Children.Add(new Border
            {
                Height = 2,
                Background = topAccentBrush,
                Margin = new Thickness(8, 0, 8, 0),
                CornerRadius = new CornerRadius(0, 0, 2, 2),
            });
        }
        inner.Children.Add(content);

        root.Children.Add(new Border
        {
            Background = bgBrush,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Child = inner,
        });

        return root;
    }

    private static (string Value, string Unit) FormatChartTooltipHero(ChartBucketPoint b, ChartMetricKind metric) => metric switch
    {
        ChartMetricKind.TokensPerSecond => (b.TokensPerSecond > 0 ? FormatSpeedCompact(b.TokensPerSecond) : "—", "генерация"),
        ChartMetricKind.AvgTtftSeconds => (b.AvgTtftSeconds > 0 ? FormatTtftCompact(b.AvgTtftSeconds) : "—", "средний TTFT"),
        ChartMetricKind.InputTokens => (TokenPricing.FormatCompactTokens(b.InputTokens), "входных"),
        ChartMetricKind.ThinkingTokens => (TokenPricing.FormatCompactTokens(b.ThinkingTokens), "размышлений"),
        ChartMetricKind.OutputTokens => (TokenPricing.FormatCompactTokens(b.OutputTokens), "выходных"),
        ChartMetricKind.CacheTokens => (TokenPricing.FormatCompactTokens(b.CacheTokens), "кэш"),
        ChartMetricKind.TurnCount => ($"{TokenPricing.FormatGroupedInt(b.TurnCount)}", "ходов"),
        ChartMetricKind.CostUsd => (TokenPricing.FormatApproxUsd(b.CostUsd), "эквив. API"),
        _ => (TokenPricing.FormatCompactTokens(b.TotalTokens), "всего токенов"),
    };

    private static void AddTooltipMetricCell(Grid grid, int row, int col, Brush dotBrush, string label, string value)
    {
        var dp = new DockPanel();
        var valTxt = new TextBlock
        {
            Text = value,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        DockPanel.SetDock(valTxt, Dock.Right);
        dp.Children.Add(valTxt);

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new Ellipse
        {
            Width = 6.5,
            Height = 6.5,
            Fill = dotBrush,
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        left.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            Foreground = TextSubtleBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        dp.Children.Add(left);

        Grid.SetRow(dp, row);
        Grid.SetColumn(dp, col);
        grid.Children.Add(dp);
    }

    private static void AddTooltipStatColumn(Grid grid, int col, string label, string value, Brush valueBrush, HorizontalAlignment align)
    {
        var sp = new StackPanel { HorizontalAlignment = align };
        sp.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 10.5,
            Foreground = TextDimBrush,
            HorizontalAlignment = align,
        });
        sp.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = valueBrush,
            HorizontalAlignment = align,
            Margin = new Thickness(0, 1, 0, 0),
        });
        Grid.SetColumn(sp, col);
        grid.Children.Add(sp);
    }

    private void ChartHost_MouseLeave(object sender, MouseEventArgs e) =>
        TrendOverlayCanvas.Children.Clear();

    private void TrendChartCanvas_SizeChanged(object sender, SizeChangedEventArgs e) =>
        RenderChart();

    private void ChartMode_Checked(object sender, RoutedEventArgs e)
    {
        if (StackModeRadio is null) return;
        isStackedChartMode = StackModeRadio.IsChecked == true;
        if (currentSnapshot is not null)
            RenderChart();
    }

    private void MetricTab_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag } && Enum.TryParse<ChartMetricKind>(tag, out var parsed))
        {
            selectedChartMetric = parsed;
            if (currentSnapshot is not null)
                RenderChart();
        }
    }

    #endregion

    #region 365-Day Activity Heatmap (Render + Hover + Day Click Cross-Filter)

    private void RenderHeatmap()
    {
        HeatmapCanvas.Children.Clear();
        HeatmapOverlayCanvas.Children.Clear();
        heatmapHitRects.Clear();

        if (currentSnapshot is null)
            return;

        var hm = currentSnapshot.Heatmap;
        double w = HeatmapCanvas.ActualWidth;
        double h = HeatmapCanvas.ActualHeight;
        if (w < 80 || h < 50 || hm.TotalWeeks <= 0)
            return;

        const double padLeft = 24;
        const double padTop = 17;
        const double gap = 2.4;

        double availW = Math.Max(40, w - padLeft - 2);
        double availH = Math.Max(30, h - padTop - 2);

        double maxCellByW = (availW - gap * (hm.TotalWeeks - 1)) / hm.TotalWeeks;
        double maxCellByH = (availH - gap * 6) / 7.0;
        double cellSize = Math.Clamp(Math.Min(maxCellByW, maxCellByH), 4.5, 13.5);
        double step = cellSize + gap;

        var dayLabels = new (int Row, string Text)[] { (0, "Пн"), (2, "Ср"), (4, "Пт") };
        foreach (var (row, txt) in dayLabels)
        {
            var lbl = new TextBlock
            {
                Text = txt,
                FontSize = 10.5,
                Foreground = TextDimBrush,
            };
            lbl.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(lbl, 0);
            Canvas.SetTop(lbl, padTop + row * step + (cellSize - lbl.DesiredSize.Height) / 2);
            HeatmapCanvas.Children.Add(lbl);
        }

        int lastLabeledMonth = -1;
        double lastLabelRight = -100;
        for (int wk = 0; wk < hm.TotalWeeks; wk++)
        {
            int idx = wk * 7;
            if (idx >= hm.Cells.Count) break;
            var firstInCol = hm.Cells[idx];
            if (firstInCol.IsOutOfRange) continue;

            int month = firstInCol.DateLocal.Month;
            if (month != lastLabeledMonth)
            {
                double x = padLeft + wk * step;
                if (x - lastLabelRight >= 24)
                {
                    var mLbl = new TextBlock
                    {
                        Text = RuMonthsShort[month - 1],
                        FontSize = 10.5,
                        Foreground = TextDimBrush,
                    };
                    mLbl.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    Canvas.SetLeft(mLbl, x);
                    Canvas.SetTop(mLbl, 0);
                    HeatmapCanvas.Children.Add(mLbl);
                    lastLabelRight = x + mLbl.DesiredSize.Width;
                }
                lastLabeledMonth = month;
            }
        }

        foreach (var cell in hm.Cells)
        {
            double x = padLeft + cell.WeekIndex * step;
            double y = padTop + cell.DayOfWeekIndex * step;

            if (cell.IsOutOfRange)
            {
                var ghost = new Border
                {
                    Width = cellSize,
                    Height = cellSize,
                    CornerRadius = new CornerRadius(2.2),
                    Background = Freeze(Color.FromArgb(0x20, 0x1C, 0x23, 0x31)),
                };
                Canvas.SetLeft(ghost, x);
                Canvas.SetTop(ghost, y);
                HeatmapCanvas.Children.Add(ghost);
                continue;
            }

            int lvl = Math.Clamp(cell.IntensityLevel, 0, 4);
            bool isSelected = selectedSpecificDay.HasValue && selectedSpecificDay.Value.Date == cell.DateLocal.Date;

            var box = new Border
            {
                Width = cellSize,
                Height = cellSize,
                CornerRadius = new CornerRadius(2.4),
                Background = HeatmapFillBrushes[lvl],
                BorderBrush = isSelected ? SelectedHeatmapStroke : HeatmapBorderBrushes[lvl],
                BorderThickness = new Thickness(isSelected ? 1.8 : 0.8),
            };
            Canvas.SetLeft(box, x);
            Canvas.SetTop(box, y);
            HeatmapCanvas.Children.Add(box);

            heatmapHitRects.Add((new Rect(x, y, cellSize, cellSize), cell));
        }
    }

    private HeatmapDayCell? HitTestHeatmap(Point pos, out Rect cellRect)
    {
        foreach (var (r, cell) in heatmapHitRects)
        {
            if (r.Contains(pos))
            {
                cellRect = r;
                return cell;
            }
        }

        cellRect = default;
        return null;
    }

    private void HeatmapHost_MouseMove(object sender, MouseEventArgs e)
    {
        HeatmapOverlayCanvas.Children.Clear();
        var pos = e.GetPosition(HeatmapCanvas);
        var hit = HitTestHeatmap(pos, out var rect);
        if (hit is null)
        {
            HeatmapCanvas.Cursor = Cursors.Arrow;
            return;
        }

        HeatmapCanvas.Cursor = Cursors.Hand;

        var highlight = new Border
        {
            Width = rect.Width + 2,
            Height = rect.Height + 2,
            CornerRadius = new CornerRadius(3),
            BorderBrush = TextPrimaryBrush,
            BorderThickness = new Thickness(1.4),
        };
        Canvas.SetLeft(highlight, rect.X - 1);
        Canvas.SetTop(highlight, rect.Y - 1);
        HeatmapOverlayCanvas.Children.Add(highlight);

        var tipBox = BuildHeatmapTooltipCard(hit);
        tipBox.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        double w = HeatmapCanvas.ActualWidth;
        double tx = Math.Clamp(rect.X + rect.Width / 2 - tipBox.DesiredSize.Width / 2, 2, Math.Max(2, w - tipBox.DesiredSize.Width - 2));
        double ty = rect.Y - tipBox.DesiredSize.Height - 8;
        if (ty < -18)
            ty = rect.Bottom + 8;

        Canvas.SetLeft(tipBox, Math.Round(tx));
        Canvas.SetTop(tipBox, Math.Round(ty));
        HeatmapOverlayCanvas.Children.Add(tipBox);
    }

    private static FrameworkElement BuildHeatmapTooltipCard(HeatmapDayCell hit)
    {
        string dowName = RuDayNamesShort[(int)hit.DateLocal.DayOfWeek];
        string dateLabel = $"{hit.DateLocal:dd.MM.yyyy} ({dowName})";
        bool hasActivity = hit.TotalTokens > 0;
        var accentBrush = hasActivity ? AccentTextBrush : TextDimBrush;

        var content = new StackPanel { Margin = new Thickness(11, 8, 11, 9) };

        if (!hasActivity)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock
            {
                Text = dateLabel,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
            });
            row.Children.Add(new TextBlock
            {
                Text = "·  Нет активности",
                FontSize = 11.5,
                Foreground = TextDimBrush,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            content.Children.Add(row);
        }
        else
        {
            var header = new DockPanel();
            var turnsCost = new TextBlock
            {
                Text = $"{hit.TurnCount} ход. · {TokenPricing.FormatApproxUsd(hit.CostUsd)}",
                FontSize = 11.5,
                Foreground = TextSubtleBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 0, 0),
            };
            DockPanel.SetDock(turnsCost, Dock.Right);
            header.Children.Add(turnsCost);
            header.Children.Add(new TextBlock
            {
                Text = dateLabel,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
            });
            content.Children.Add(header);

            var heroRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 3, 0, 0),
            };
            heroRow.Children.Add(new TextBlock
            {
                Text = TokenPricing.FormatCompactTokens(hit.TotalTokens),
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = accentBrush,
                VerticalAlignment = VerticalAlignment.Bottom,
            });
            heroRow.Children.Add(new TextBlock
            {
                Text = "токенов",
                FontSize = 11.5,
                Foreground = TextDimBrush,
                Margin = new Thickness(6, 0, 0, 2),
                VerticalAlignment = VerticalAlignment.Bottom,
            });
            content.Children.Add(heroRow);

            if (hit.TokensPerSecond > 0)
            {
                content.Children.Add(new Border
                {
                    Height = 1,
                    Background = Freeze(Color.FromRgb(0x25, 0x2F, 0x43)),
                    Margin = new Thickness(0, 6, 0, 6),
                });

                var speedGrid = new Grid();
                speedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                speedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                AddTooltipStatColumn(speedGrid, 0, "Скорость", FormatSpeedCompact(hit.TokensPerSecond), FastSpeedBrush, HorizontalAlignment.Left);
                AddTooltipStatColumn(speedGrid, 1, "TTFT", FormatTtftCompact(hit.AvgTtftSeconds), Freeze(Color.FromRgb(0xF4, 0x72, 0xB6)), HorizontalAlignment.Right);
                content.Children.Add(speedGrid);
            }
        }

        return WrapTooltipCard(content, hasActivity ? accentBrush : null, minWidth: hasActivity ? 210 : 185, shadowBlur: 16);
    }

    private void HeatmapHost_MouseLeave(object sender, MouseEventArgs e) =>
        HeatmapOverlayCanvas.Children.Clear();

    private void HeatmapHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(HeatmapCanvas);
        var hit = HitTestHeatmap(pos, out _);
        if (hit is null)
            return;

        if (selectedSpecificDay.HasValue && selectedSpecificDay.Value.Date == hit.DateLocal.Date)
            selectedSpecificDay = null;
        else
            selectedSpecificDay = hit.DateLocal.Date;

        RebuildDashboard(resetPages: true);
    }

    private void HeatmapCanvas_SizeChanged(object sender, SizeChangedEventArgs e) =>
        RenderHeatmap();

    #endregion

    #region Helpers (Dropdowns, Monotone Curve, Pagination, Sorting)

    private void RefreshDynamicDropdowns(TokenDashboardSnapshot snap)
    {
        suppressFilterEvents = true;

        var prevModel = (ModelCombo.SelectedItem as ComboChoice<string?>)?.Value;
        var modelChoices = new List<ComboChoice<string?>>(1 + snap.AvailableModels.Count) { new(null, "Все модели") };
        foreach (var m in snap.AvailableModels)
            modelChoices.Add(new ComboChoice<string?>(m, m));
        ModelCombo.ItemsSource = modelChoices;
        int modelIdx = prevModel is null
            ? 0
            : modelChoices.FindIndex(c => string.Equals(c.Value, prevModel, StringComparison.OrdinalIgnoreCase));
        ModelCombo.SelectedIndex = modelIdx >= 0 ? modelIdx : 0;

        var prevWs = (WorkspaceCombo.SelectedItem as ComboChoice<string?>)?.Value;
        var wsChoices = new List<ComboChoice<string?>>(1 + snap.AvailableWorkspaces.Count) { new(null, "Все папки") };
        foreach (var w in snap.AvailableWorkspaces)
            wsChoices.Add(new ComboChoice<string?>(w.Key, w.Label));
        WorkspaceCombo.ItemsSource = wsChoices;
        int wsIdx = prevWs is null
            ? 0
            : wsChoices.FindIndex(c => string.Equals(c.Value, prevWs, StringComparison.OrdinalIgnoreCase));
        WorkspaceCombo.SelectedIndex = wsIdx >= 0 ? wsIdx : 0;

        suppressFilterEvents = false;
    }

    private static IReadOnlyList<T> Paginate<T>(
        IReadOnlyList<T> allItems,
        ref int pageIndex,
        FrameworkElement pagerBar,
        TextBlock infoText,
        TextBlock pageLabel,
        Button prevBtn,
        Button nextBtn)
    {
        int total = allItems.Count;
        if (total <= TablePageSize)
        {
            pageIndex = 0;
            pagerBar.Visibility = Visibility.Collapsed;
            return allItems;
        }

        int totalPages = (total + TablePageSize - 1) / TablePageSize;
        pageIndex = Math.Clamp(pageIndex, 0, totalPages - 1);

        int skip = pageIndex * TablePageSize;
        var slice = allItems.Skip(skip).Take(TablePageSize).ToList();

        int from = skip + 1;
        int to = skip + slice.Count;
        pageLabel.Text = $"Стр. {pageIndex + 1} из {totalPages}";
        infoText.Text = $"({from}–{to} из {total})";
        prevBtn.IsEnabled = pageIndex > 0;
        nextBtn.IsEnabled = pageIndex < totalPages - 1;
        pagerBar.Visibility = Visibility.Visible;

        return slice;
    }

    private static void ToggleSort(ref string currentCol, ref bool currentDesc, string clickedCol, bool defaultDesc)
    {
        if (string.Equals(currentCol, clickedCol, StringComparison.Ordinal))
        {
            currentDesc = !currentDesc;
        }
        else
        {
            currentCol = clickedCol;
            currentDesc = defaultDesc;
        }
    }

    private static IEnumerable<T> Order<T, TKey>(IEnumerable<T> source, Func<T, TKey> keySelector, bool desc) =>
        desc ? source.OrderByDescending(keySelector) : source.OrderBy(keySelector);

    private static void UpdateSortHeaderButtons(
        DependencyObject container,
        string activeCol,
        bool desc,
        Dictionary<string, string> baseLabels)
    {
        int count = VisualTreeHelper.GetChildrenCount(container);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(container, i);
            if (child is Button { Tag: string tag } btn && baseLabels.TryGetValue(tag, out var baseText))
            {
                bool isActive = string.Equals(tag, activeCol, StringComparison.Ordinal);
                btn.Content = isActive ? $"{baseText} {(desc ? "↓" : "↑")}" : baseText;
                btn.Foreground = isActive ? AccentTextBrush : TextDimBrush;
            }
            else if (child is not ItemsControl)
            {
                UpdateSortHeaderButtons(child, activeCol, desc, baseLabels);
            }
        }
    }

    private static StreamGeometry BuildMonotoneCurveGeometry(IReadOnlyList<Point> pts, bool closeArea, double baselineY)
    {
        int n = pts.Count;
        var slopes = new double[n];
        var secants = new double[n - 1];

        for (int i = 0; i < n - 1; i++)
        {
            double dx = pts[i + 1].X - pts[i].X;
            secants[i] = dx > 1e-6 ? (pts[i + 1].Y - pts[i].Y) / dx : 0.0;
        }

        slopes[0] = secants[0];
        slopes[n - 1] = secants[n - 2];
        for (int i = 1; i < n - 1; i++)
        {
            slopes[i] = secants[i - 1] * secants[i] <= 0
                ? 0.0
                : (secants[i - 1] + secants[i]) * 0.5;
        }

        for (int i = 0; i < n - 1; i++)
        {
            if (Math.Abs(secants[i]) < 1e-9)
            {
                slopes[i] = 0.0;
                slopes[i + 1] = 0.0;
            }
            else
            {
                double a = slopes[i] / secants[i];
                double b = slopes[i + 1] / secants[i];
                double sumSq = a * a + b * b;
                if (sumSq > 9.0)
                {
                    double tau = 3.0 / Math.Sqrt(sumSq);
                    slopes[i] = tau * a * secants[i];
                    slopes[i + 1] = tau * b * secants[i];
                }
            }
        }

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            if (closeArea)
            {
                ctx.BeginFigure(new Point(pts[0].X, baselineY), isFilled: true, isClosed: true);
                ctx.LineTo(pts[0], isStroked: false, isSmoothJoin: false);
            }
            else
            {
                ctx.BeginFigure(pts[0], isFilled: false, isClosed: false);
            }

            for (int i = 0; i < n - 1; i++)
            {
                double dx = (pts[i + 1].X - pts[i].X) / 3.0;
                var c1 = new Point(pts[i].X + dx, pts[i].Y + slopes[i] * dx);
                var c2 = new Point(pts[i + 1].X - dx, pts[i + 1].Y - slopes[i + 1] * dx);
                ctx.BezierTo(c1, c2, pts[i + 1], isStroked: !closeArea, isSmoothJoin: true);
            }

            if (closeArea)
                ctx.LineTo(new Point(pts[n - 1].X, baselineY), isStroked: false, isSmoothJoin: false);
        }

        geom.Freeze();
        return geom;
    }

    private void FilterControl_Changed(object sender, RoutedEventArgs e)
    {
        if (suppressFilterEvents || currentScan is null)
            return;

        if (ReferenceEquals(sender, PeriodCombo))
            selectedSpecificDay = null;

        RebuildDashboard(resetPages: true);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool empty = string.IsNullOrEmpty(SearchBox.Text);
        SearchPlaceholderText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchBtn.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;

        if (suppressFilterEvents || currentScan is null)
            return;

        RebuildDashboard(resetPages: true);
    }

    private void ClearSearchBtn_Click(object sender, RoutedEventArgs e) =>
        SearchBox.Text = string.Empty;

    private async void RefreshBtn_Click(object sender, RoutedEventArgs e) =>
        await RunScanAsync(forceRescan: false);

    private async void RescanBtn_Click(object sender, RoutedEventArgs e) =>
        await RunScanAsync(forceRescan: true);

    private static (Brush Bg, Brush Border, Brush Fg) GetSurfaceBrushes(SessionSurfaceKind surface) => surface switch
    {
        SessionSurfaceKind.Cli => (CliBg, CliBorder, CliFg),
        SessionSurfaceKind.T3 => (T3Bg, T3Border, T3Fg),
        SessionSurfaceKind.Subagent => (SubagentBg, SubagentBorder, SubagentFg),
        SessionSurfaceKind.Swarm => (SwarmBg, SwarmBorder, SwarmFg),
        _ => (VsCodeBg, VsCodeBorder, VsCodeFg),
    };

    private static Color GetMetricColor(ChartMetricKind metric) => metric switch
    {
        ChartMetricKind.InputTokens => Color.FromRgb(0x60, 0xA5, 0xFA),
        ChartMetricKind.ThinkingTokens => Color.FromRgb(0x2D, 0xD4, 0xBF),
        ChartMetricKind.OutputTokens => Color.FromRgb(0xA7, 0x8B, 0xFA),
        ChartMetricKind.CacheTokens => Color.FromRgb(0x4A, 0xDE, 0x80),
        ChartMetricKind.TurnCount => Color.FromRgb(0x38, 0xBD, 0xF8),
        ChartMetricKind.CostUsd => Color.FromRgb(0xFB, 0xBF, 0x24),
        ChartMetricKind.TokensPerSecond => Color.FromRgb(0x22, 0xD3, 0xEE),
        ChartMetricKind.AvgTtftSeconds => Color.FromRgb(0xF4, 0x72, 0xB6),
        _ => Color.FromRgb(0x6E, 0x8B, 0xFF),
    };

    private static string FormatChartHeadline(TokenDashboardSnapshot snap, ChartMetricKind metric) => metric switch
    {
        ChartMetricKind.InputTokens => TokenPricing.FormatCompactTokens(snap.InputTokens),
        ChartMetricKind.ThinkingTokens => TokenPricing.FormatCompactTokens(snap.ThinkingTokens),
        ChartMetricKind.OutputTokens => TokenPricing.FormatCompactTokens(snap.OutputTokens),
        ChartMetricKind.CacheTokens => TokenPricing.FormatCompactTokens(snap.CacheReadTokens + snap.CacheWriteTokens),
        ChartMetricKind.TurnCount => $"{TokenPricing.FormatGroupedInt(snap.TotalTurnCount)} ход.",
        ChartMetricKind.CostUsd => TokenPricing.FormatApproxUsd(snap.TotalCostUsd),
        ChartMetricKind.TokensPerSecond => snap.AvgTokensPerSecond > 0 ? $"ср. {FormatSpeedCompact(snap.AvgTokensPerSecond)}" : "—",
        ChartMetricKind.AvgTtftSeconds => snap.AvgTtftSeconds > 0 ? $"ср. {FormatTtftCompact(snap.AvgTtftSeconds)}" : "—",
        _ => TokenPricing.FormatCompactTokens(snap.TotalTokens),
    };

    private static string FormatMetricAxisValue(double value, ChartMetricKind metric) => metric switch
    {
        ChartMetricKind.TurnCount => ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture),
        ChartMetricKind.CostUsd => $"${value.ToString("F2", CultureInfo.InvariantCulture)}",
        ChartMetricKind.TokensPerSecond => $"{Math.Round(value).ToString(CultureInfo.InvariantCulture)} t/s",
        ChartMetricKind.AvgTtftSeconds => $"{value.ToString("F1", CultureInfo.InvariantCulture)}с",
        _ => TokenPricing.FormatCompactTokens((long)Math.Round(value)),
    };

    private static string FormatMetricPointValue(double value, ChartMetricKind metric) => metric switch
    {
        ChartMetricKind.TurnCount => $"{(long)Math.Round(value)} ход.",
        ChartMetricKind.CostUsd => $"≈ ${value.ToString("F2", CultureInfo.InvariantCulture)}",
        ChartMetricKind.TokensPerSecond => FormatSpeedCompact(value),
        ChartMetricKind.AvgTtftSeconds => FormatTtftCompact(value),
        _ => TokenPricing.FormatCompactTokens((long)Math.Round(value)),
    };

    private static string FormatSpeedCompact(double tokPerSec)
    {
        if (tokPerSec <= 0)
            return "—";
        return tokPerSec >= 100.0
            ? $"{Math.Round(tokPerSec).ToString(CultureInfo.InvariantCulture)} t/s"
            : $"{tokPerSec.ToString("F1", CultureInfo.InvariantCulture)} t/s";
    }

    private static string FormatTtftCompact(double seconds)
    {
        if (seconds <= 0)
            return "—";
        if (seconds < 1.0)
            return $"{Math.Round(seconds * 1000.0).ToString(CultureInfo.InvariantCulture)}мс";
        if (seconds < 60.0)
            return $"{seconds.ToString("F1", CultureInfo.InvariantCulture)}с";
        int mins = (int)(seconds / 60.0);
        int remSec = (int)Math.Round(seconds % 60.0);
        return $"{mins}м {remSec}с";
    }

    private static string FormatDurationCompact(long durationMs)
    {
        if (durationMs <= 0)
            return "0с";
        double sec = durationMs / 1000.0;
        if (sec < 60.0)
            return $"{sec.ToString("F1", CultureInfo.InvariantCulture)}с";
        int totalSec = (int)Math.Round(sec);
        int hours = totalSec / 3600;
        int mins = (totalSec % 3600) / 60;
        int remSec = totalSec % 60;
        return hours > 0 ? $"{hours}ч {mins}м" : $"{mins}м {remSec}с";
    }

    private static string FormatSpeedTooltip(
        double streamTokPerSec,
        double e2eTokPerSec,
        double avgTtftSec,
        long streamDurationMs,
        long ttftMs)
    {
        return $"Генерация (стриминг): {streamTokPerSec.ToString("F1", CultureInfo.InvariantCulture)} tok/s\n" +
               $"E2E (с ожиданием TTFT): {e2eTokPerSec.ToString("F1", CultureInfo.InvariantCulture)} tok/s\n" +
               $"Средний TTFT: {FormatTtftCompact(avgTtftSec)}\n" +
               $"Время стриминга: {FormatDurationCompact(streamDurationMs)} · Ожидание TTFT: {FormatDurationCompact(ttftMs)}";
    }

    private static Brush GetSpeedBrush(double tokPerSec) => tokPerSec switch
    {
        >= 180.0 => FastSpeedBrush,
        >= 90.0 => TextPrimaryBrush,
        > 0.0 => SlowSpeedBrush,
        _ => TextDimBrush,
    };

    private static string FormatUpdatedAt(long updatedAtMs)
    {
        if (updatedAtMs <= 0)
            return "—";
        var local = DateTimeOffset.FromUnixTimeMilliseconds(updatedAtMs).ToLocalTime();
        return local.Year == DateTimeOffset.Now.Year
            ? local.ToString("dd.MM, HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("dd.MM.yy, HH:mm", CultureInfo.InvariantCulture);
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    #endregion
}
