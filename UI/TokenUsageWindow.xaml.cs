using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using CockpitOverlay.Core;
using CockpitOverlay.Native;

namespace CockpitOverlay.UI;

public partial class TokenUsageWindow : Window
{
    private const int TablePageSize = 12;
    private const double MinStackedStrokeHeightPx = 2.5;
    private const double MinHoverRingSeparationPx = 5.0;

    private static readonly SolidColorBrush GoodBrush = Freeze(Color.FromRgb(0x34, 0xD3, 0x99));
    private static readonly SolidColorBrush WarnBrush = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly SolidColorBrush TextPrimaryBrush = Freeze(Color.FromRgb(0xEC, 0xEF, 0xF4));
    private static readonly SolidColorBrush TextSubtleBrush = Freeze(Color.FromRgb(0xB0, 0xBC, 0xD0));
    private static readonly SolidColorBrush TextDimBrush = Freeze(Color.FromRgb(0x84, 0x92, 0xAA));
    private static readonly SolidColorBrush FastSpeedBrush = Freeze(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly SolidColorBrush SlowSpeedBrush = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly SolidColorBrush AccentTextBrush = Freeze(Color.FromRgb(0x8E, 0xA6, 0xFF));
    private static readonly SolidColorBrush RowAccentActiveBrush = Freeze(Color.FromRgb(0x6E, 0x8B, 0xFF));
    private static readonly SolidColorBrush GridLineBrush = Freeze(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush AxisLabelBrush = Freeze(Color.FromRgb(0x85, 0x93, 0xAA));
    private static readonly SolidColorBrush HeatmapLabelBrush = Freeze(Color.FromRgb(0x85, 0x93, 0xAA));
    private static readonly SolidColorBrush SelectedRowBrush = Freeze(Color.FromArgb(0x22, 0x6E, 0x8B, 0xFF));
    private static readonly SolidColorBrush TransparentRowBrush = Brushes.Transparent;

    // Model brand icons
    private static readonly Geometry GeminiStarGeom = FreezeGeom(
        "M 12 0 C 12 6.627 6.627 12 0 12 C 6.627 12 12 17.373 12 24 C 12 17.373 17.373 12 24 12 C 17.373 12 12 6.627 12 0 Z");
    private static readonly Brush GeminiStarBrush = CreateGeminiGradientBrush();
    private static readonly Geometry ClaudeSparkGeom = FreezeGeom(
        "M 12 2 L 12 22 M 3.34 7 L 20.66 17 M 20.66 7 L 3.34 17");
    private static readonly SolidColorBrush ClaudeBrandBrush = Freeze(Color.FromRgb(0xE0, 0x8B, 0x5A));
    private static readonly Geometry OpenAiHexGeom = FreezeGeom(
        "M 12 2 L 20.66 7 L 20.66 17 L 12 22 L 3.34 17 L 3.34 7 Z M 12 8 L 15.46 10 L 15.46 14 L 12 16 L 8.54 14 L 8.54 10 Z");
    private static readonly SolidColorBrush OpenAiBrandBrush = Freeze(Color.FromRgb(0x34, 0xD3, 0x99));
    private static readonly Geometry PiBrandGeom = FreezeGeom(
        "M 4 7 H 20 M 9 7 V 19 C 9 19 8.2 20.5 6.8 20.5 M 15 7 V 17.5 C 15 19.3 16 20.5 17.6 20.5 C 18.8 20.5 19.6 19.8 20 19");
    private static readonly SolidColorBrush PiBrandBrush = Freeze(Color.FromRgb(0xC0, 0x84, 0xFC));

    // Token category brushes
    private static readonly SolidColorBrush StackCacheBrush = Freeze(Color.FromRgb(0x34, 0xD3, 0x99));
    private static readonly SolidColorBrush StackInputBrush = Freeze(Color.FromRgb(0x60, 0xA5, 0xFA));
    private static readonly SolidColorBrush StackOutputBrush = Freeze(Color.FromRgb(0xA7, 0x8B, 0xFA));
    private static readonly SolidColorBrush StackThinkBrush = Freeze(Color.FromRgb(0x2D, 0xD4, 0xBF));

    // Surface dot brushes
    private static readonly SolidColorBrush VsCodeDotBrush = Freeze(Color.FromRgb(0x6E, 0x8B, 0xFF));
    private static readonly SolidColorBrush CliDotBrush = Freeze(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly SolidColorBrush T3DotBrush = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly SolidColorBrush SubagentDotBrush = Freeze(Color.FromRgb(0xA7, 0x8B, 0xFA));
    private static readonly SolidColorBrush SwarmDotBrush = Freeze(Color.FromRgb(0x34, 0xD3, 0x99));

    // Provider brand accent colors & badge palettes
    private static readonly Color ProviderAgColor = Color.FromRgb(0x6E, 0x8B, 0xFF);
    private static readonly Color ProviderCxColor = Color.FromRgb(0x34, 0xD3, 0x99);
    private static readonly Color ProviderClColor = Color.FromRgb(0xE0, 0x8B, 0x5A);
    private static readonly Color ProviderPiColor = Color.FromRgb(0xC0, 0x84, 0xFC);

    private static readonly SolidColorBrush ProviderAgBrush = Freeze(ProviderAgColor);
    private static readonly SolidColorBrush ProviderCxBrush = Freeze(ProviderCxColor);
    private static readonly SolidColorBrush ProviderClBrush = Freeze(ProviderClColor);
    private static readonly SolidColorBrush ProviderPiBrush = Freeze(ProviderPiColor);

    private static readonly SolidColorBrush ProviderAgBadgeBg = Freeze(Color.FromArgb(0x2E, 0x6E, 0x8B, 0xFF));
    private static readonly SolidColorBrush ProviderAgBadgeBorder = Freeze(Color.FromArgb(0x59, 0x6E, 0x8B, 0xFF));
    private static readonly SolidColorBrush ProviderAgBadgeFg = Freeze(Color.FromRgb(0x9B, 0xB0, 0xFF));

    private static readonly SolidColorBrush ProviderCxBadgeBg = Freeze(Color.FromArgb(0x2B, 0x34, 0xD3, 0x99));
    private static readonly SolidColorBrush ProviderCxBadgeBorder = Freeze(Color.FromArgb(0x59, 0x34, 0xD3, 0x99));
    private static readonly SolidColorBrush ProviderCxBadgeFg = Freeze(Color.FromRgb(0x6E, 0xE7, 0xB7));

    private static readonly SolidColorBrush ProviderClBadgeBg = Freeze(Color.FromArgb(0x2E, 0xE0, 0x8B, 0x5A));
    private static readonly SolidColorBrush ProviderClBadgeBorder = Freeze(Color.FromArgb(0x59, 0xE0, 0x8B, 0x5A));
    private static readonly SolidColorBrush ProviderClBadgeFg = Freeze(Color.FromRgb(0xF5, 0xAA, 0x80));

    private static readonly SolidColorBrush ProviderPiBadgeBg = Freeze(Color.FromArgb(0x2E, 0xC0, 0x84, 0xFC));
    private static readonly SolidColorBrush ProviderPiBadgeBorder = Freeze(Color.FromArgb(0x59, 0xC0, 0x84, 0xFC));
    private static readonly SolidColorBrush ProviderPiBadgeFg = Freeze(Color.FromRgb(0xD8, 0xB4, 0xFE));

    // Heatmap intensity brushes (0..4) — calm minimal palettes per provider
    private static readonly SolidColorBrush[] HeatmapFillBrushes =
    {
        Freeze(Color.FromRgb(0x1A, 0x21, 0x30)),
        Freeze(Color.FromRgb(0x21, 0x3A, 0x69)),
        Freeze(Color.FromRgb(0x31, 0x5B, 0xA8)),
        Freeze(Color.FromRgb(0x4D, 0x7E, 0xE3)),
        Freeze(Color.FromRgb(0x6E, 0x8B, 0xFF)),
    };

    private static readonly SolidColorBrush[] HeatmapCodexBrushes =
    {
        Freeze(Color.FromRgb(0x1A, 0x21, 0x30)),
        Freeze(Color.FromRgb(0x16, 0x45, 0x38)),
        Freeze(Color.FromRgb(0x1F, 0x6B, 0x54)),
        Freeze(Color.FromRgb(0x27, 0x9B, 0x74)),
        Freeze(Color.FromRgb(0x34, 0xD3, 0x99)),
    };

    private static readonly SolidColorBrush[] HeatmapClaudeBrushes =
    {
        Freeze(Color.FromRgb(0x1A, 0x21, 0x30)),
        Freeze(Color.FromRgb(0x4D, 0x2C, 0x1D)),
        Freeze(Color.FromRgb(0x7A, 0x44, 0x2C)),
        Freeze(Color.FromRgb(0xB3, 0x64, 0x40)),
        Freeze(Color.FromRgb(0xE0, 0x8B, 0x5A)),
    };

    private static readonly SolidColorBrush[] HeatmapPiBrushes =
    {
        Freeze(Color.FromRgb(0x1A, 0x21, 0x30)),
        Freeze(Color.FromRgb(0x3B, 0x24, 0x57)),
        Freeze(Color.FromRgb(0x5E, 0x37, 0x8C)),
        Freeze(Color.FromRgb(0x8D, 0x5A, 0xC9)),
        Freeze(Color.FromRgb(0xC0, 0x84, 0xFC)),
    };

    private static readonly SolidColorBrush SelectedHeatmapStroke = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly SolidColorBrush HeatmapOutOfRangeBrush = Freeze(Color.FromArgb(0x16, 0x1C, 0x23, 0x31));
    private static readonly SolidColorBrush SkeletonDividerBrush = Freeze(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));

    private static readonly Geometry ChevronRightGeom = FreezeGeom("M 2 1 L 6 4.5 L 2 8");
    private static readonly Geometry ChevronDownGeom = FreezeGeom("M 1 2.5 L 4.5 6.5 L 8 2.5");

    private static readonly string[] RuMonthsShort =
    {
        "Янв", "Фев", "Мар", "Апр", "Май", "Июн", "Июл", "Авг", "Сен", "Окт", "Ноя", "Дек",
    };

    private static readonly string[] RuDayNamesShort =
    {
        "Вс", "Пн", "Вт", "Ср", "Чт", "Пт", "Сб",
    };

    private readonly IReadOnlyList<ITokenUsageProvider> providers;
    private readonly Dictionary<TokenProviderKind, TokenScanReport> providerReports = new();
    private readonly Func<string?>? getCockpitDataDir;
    private readonly Func<OverlaySnapshot?>? getOverlaySnapshot;
    private readonly Func<TokenScanReport, OverlaySnapshot?, string?, long?, QuotaCapacitySnapshot?>? quotaCapacityLoader;
    private double currentZoom = 1.0;

    private OverlaySnapshot? latestLiveOverlaySnapshot;
    private QuotaCapacitySnapshot? currentQuotaCapacity;
    private string? selectedQuotaCapTier;
    private long? quotaCalibrationSinceMs;
    private bool quotaCapShowPool;
    private bool suppressQuotaCapEvents;
    private int quotaCapGeneration;
    private string? lastLiveQuotaSignature;

    public event Action<double>? ZoomChanged;
    public event Action<TokenProviderKind?>? ProviderChanged;
    public event Action<DashboardPreferences>? PreferencesChanged;

    private bool isUiReady;
    private bool suppressProviderEvents;
    private bool suppressPreferenceNotifications = true;
    private DashboardPreferences lastPersistedPreferences = new();
    private readonly DispatcherTimer windowGeometrySaveTimer;
    private bool windowGeometryDirty;
    private int? savedWindowWidth;
    private int? savedWindowHeight;
    private bool savedWindowMaximized;
    private bool initialHideEmptySessions = true;
    private bool initialGroupSubagents = true;
    private TokenProviderKind? selectedProvider = TokenProviderKind.Antigravity;
    private TokenScanReport? currentScan;
    private TokenDashboardSnapshot? currentSnapshot;

    internal enum ChartDisplayMode
    {
        Line = 0,
        TokenStack = 1,
        ProviderStack = 2,
    }

    private int? selectedPeriodDays = 30;
    private ChartGranularity selectedGranularity = ChartGranularity.ByDay;
    private ChartMetricKind selectedChartMetric = ChartMetricKind.TotalTokens;
    private ChartDisplayMode chartMode = ChartDisplayMode.Line;
    private ChartDisplayMode preferredAllChartMode = ChartDisplayMode.ProviderStack;
    private ChartDisplayMode preferredSingleChartMode = ChartDisplayMode.Line;
    private bool mixShowProvidersInAll = true;
    private bool rightBreakdownShowProvidersInAll = true;
    private bool suppressModeEvents;
    private bool isHeatmapHalfYear = true;
    private DateTime? selectedSpecificDay;
    private string? expandedSessionId;
    private string activeDetailTab = "Sessions";
    private bool isFilterDrawerOpen;
    private bool wasMoreMenuOpenBeforeClick;
    private bool suppressFilterEvents;
    private bool isScanning;
    private Task? activeScanTask;
    private SolidColorBrush? skeletonPulseBrush;
    private bool isInitialLoading = true;
    private bool isSkeletonAnimating;
    private bool isClosed;
    private bool hasCompletedInitialLoad;
    private Task<ScanPipelineResult>? prestartedScanTask;
    private bool sessionsTabDirty;
    private bool modelsTabDirty;
    private bool workspacesTabDirty;
    private bool modelsSkeletonBuilt;
    private bool workspacesSkeletonBuilt;
    private HwndSource? hwndSource;
    private IntPtr windowHwnd;
    private bool isCloakedForInitialRender;
    private bool waitingFirstFrameUncloak;
    private int postContentRenderFrames;
    private DispatcherTimer? uncloakFallbackTimer;
    private readonly Dictionary<string, bool> directoryExistsCache = new(StringComparer.OrdinalIgnoreCase);

    // Smooth inertial scrolling state
    internal const double SmoothScrollDecayRate = 16.0;
    internal const double SmoothScrollWheelFactor = 0.95;
    internal const double SmoothScrollStopEpsilon = 0.35;

    private double smoothTargetOffset;
    private double smoothCurrentOffset;
    private double pendingSmoothOffset;
    private bool hasPendingSmoothOffset;
    private bool isSmoothScrolling;
    private readonly Stopwatch smoothClock = new();
    private double lastFrameSeconds;
    private TimeSpan lastSmoothRenderingTime = TimeSpan.MinValue;
    private bool highResTimerActive;

    // Sort & Pagination states
    private string modelsSortCol = "Total";
    private bool modelsSortDesc = true;
    private int modelsPageIndex;

    private string workspacesSortCol = "Total";
    private bool workspacesSortDesc = true;
    private int workspacesPageIndex;

    private string sessionsSortCol = "Updated";
    private bool sessionsSortDesc = true;
    private int sessionsPageIndex;

    // Cached geometry for chart & heatmap hit-testing
    private readonly List<Point> chartPixelPoints = new();
    private readonly List<(TokenProviderKind Provider, List<Point> CumulativePoints, List<double> SliceValues)> stackedAreaLayers = new();
    private readonly List<(Rect Bounds, HeatmapDayCell Cell)> heatmapHitRects = new();

    internal TokenProviderKind? SelectedProvider => selectedProvider;
    internal string ActiveDetailTab => activeDetailTab;
    internal int? SelectedPeriodDays => selectedPeriodDays;
    internal ChartGranularity SelectedGranularity => selectedGranularity;
    internal ChartMetricKind SelectedChartMetric => selectedChartMetric;
    internal bool IsHideEmptySessions => HideEmptyCheck.IsChecked == true;
    internal bool IsGroupSubagents => GroupSubagentsCheck.IsChecked != false;
    internal (string Col, bool Desc) SessionsSortState => (sessionsSortCol, sessionsSortDesc);
    internal (string Col, bool Desc) ModelsSortState => (modelsSortCol, modelsSortDesc);
    internal (string Col, bool Desc) WorkspacesSortState => (workspacesSortCol, workspacesSortDesc);
    internal bool IsFilterBarOpen => isFilterDrawerOpen;
    internal bool IsHeatmapHalfYear => isHeatmapHalfYear;
    internal ChartDisplayMode ActiveChartMode => chartMode;
    internal bool IsProviderStackOptionVisible => ProviderStackModeRadio.Visibility == Visibility.Visible;
    internal bool HasProviderTab(TokenProviderKind kind) =>
        ProviderTabsPanel.Children
            .OfType<RadioButton>()
            .Any(rb => rb.Tag is TokenProviderKind pk && pk == kind);
    internal IReadOnlyList<string> HeatmapAllLegendCodes =>
        HeatmapAllLegendPanel.Children
            .OfType<TextBlock>()
            .Select(tb => tb.Text)
            .ToList();
    internal bool IsMixProvidersMode => IsAllMultiProviderMode() && mixShowProvidersInAll;
    internal bool IsRightBreakdownProvidersMode => IsAllMultiProviderMode() && rightBreakdownShowProvidersInAll;
    internal int VisibleProvidersBreakdownRowCount => ProvidersBreakdownItemsControl.Items.Count;
    internal bool IsLineStackedAreaActive
    {
        get
        {
            if (currentSnapshot is null)
                return false;
            var effectiveMode = GetEffectiveChartMode();
            var activeMetric = effectiveMode == ChartDisplayMode.TokenStack ? ChartMetricKind.TotalTokens : selectedChartMetric;
            return ShouldUseProviderStackedArea(effectiveMode, activeMetric);
        }
    }
    internal bool IsProviderLegendVisible => ProviderStackLegendPanel.Visibility == Visibility.Visible;
    internal bool AreTablePagersCentered =>
        SessionsPagerControls.HorizontalAlignment == HorizontalAlignment.Center &&
        ModelsPagerControls.HorizontalAlignment == HorizontalAlignment.Center &&
        WorkspacesPagerControls.HorizontalAlignment == HorizontalAlignment.Center;
    internal void SetSearchQuery(string query) => SearchBox.Text = query;
    internal int VisibleModelsRowCount => ModelsItemsControl.Items.Count;
    internal int VisibleWorkspacesRowCount => WorkspacesItemsControl.Items.Count;
    internal bool IsSkeletonVisible => isInitialLoading;
    internal bool IsQuotaCapacityCardVisible => QuotaCapacityCardBorder.Visibility == Visibility.Visible;
    internal bool HasQuotaCapacityCardWideTooltip => QuotaCapacityCardBorder.ToolTip is not null;
    internal bool HasQuotaCapacityBadgeTooltip => QuotaCapConfidenceBadge.ToolTip is not null;
    internal string QuotaCapacitySummaryHeadline => QuotaCapSummaryText.Text;
    internal string QuotaCapacityHydrogenText => QuotaCapHydrogenMainText.Text;
    internal bool QuotaCapacitySelectedScopeIsPool => quotaCapShowPool;
    internal long? QuotaCalibrationSinceMs => quotaCalibrationSinceMs;
    internal bool IsQuotaCapClearResetVisible => QuotaCapClearResetBtn.Visibility == Visibility.Visible;
    internal void ClickQuotaCapResetForTest() => QuotaCapResetBtn_Click(QuotaCapResetBtn, new RoutedEventArgs());
    internal void ClickQuotaCapClearResetForTest() => QuotaCapClearResetBtn_Click(QuotaCapClearResetBtn, new RoutedEventArgs());
    internal void SetQuotaCapacityScopePool(bool showPool)
    {
        if (showPool)
            QuotaCapScopePoolRadio.IsChecked = true;
        else
            QuotaCapScopeActiveRadio.IsChecked = true;
    }
    internal double HeatmapHostActualHeight => HeatmapHostGrid.ActualHeight;
    internal double SurfacesCardActualHeight => SurfacesCardBorder.ActualHeight;
    internal double DetailCardActualHeight => DetailCardBorder.ActualHeight;
    internal bool IsCloakedForInitialRender => isCloakedForInitialRender;
    internal bool IsSmoothScrolling => isSmoothScrolling;
    internal double CurrentVerticalOffset => MainScroller.VerticalOffset;
    internal double ScrollableHeight => MainScroller.ScrollableHeight;
    internal void ScrollExternallyForTest(double offset) => MainScroller.ScrollToVerticalOffset(offset);

    public sealed record ComboChoice<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }

    public sealed record MetricChoice(ChartMetricKind Metric, string Label, Brush DotBrush)
    {
        public override string ToString() => Label;
    }

    public sealed record ModelRowVM(
        string RawKey,
        Brush RowBackground,
        Brush RowAccentBrush,
        Geometry BrandIconData,
        Brush? BrandIconFill,
        Brush? BrandIconStroke,
        double BrandIconStrokeThickness,
        string Name,
        string Subtitle,
        string Turns,
        string Input,
        string GenOut,
        string CacheHit,
        Brush CacheHitForeground,
        string Speed,
        Brush SpeedForeground,
        string Ttft,
        string Total,
        string Cost,
        double SharePercentValue,
        string ShareText);

    public sealed record WorkspaceRowVM(
        string RawKey,
        Brush RowBackground,
        Brush RowAccentBrush,
        string Name,
        string FullPath,
        string? PathTooltip,
        Visibility WorktreeBadgeVisibility,
        Visibility OpenFolderVisibility,
        string Sessions,
        string Turns,
        string Total,
        string CacheHit,
        Brush CacheHitForeground,
        string Cost,
        double SharePercentValue,
        string ShareText,
        Brush SingleBarBrush,
        Visibility SingleShareBarVisibility,
        Visibility StackedShareBarVisibility,
        GridLength Seg1Width,
        Brush Seg1Brush,
        GridLength SegGap1Width,
        GridLength Seg2Width,
        Brush Seg2Brush,
        GridLength SegGap2Width,
        GridLength Seg3Width,
        Brush Seg3Brush,
        GridLength SegGap3Width,
        GridLength Seg4Width,
        Brush Seg4Brush,
        GridLength EmptyTrackWidth,
        object? ProviderBreakdownTooltip);

    public sealed record ProviderBreakdownRowVM(
        TokenProviderKind Provider,
        Brush DotBrush,
        string Label,
        double SharePercentValue,
        string Total,
        string Cost,
        string ShareText,
        string RowTooltip);

    public sealed record SurfaceRowVM(
        SessionSurfaceKind RawSurface,
        Brush RowBackground,
        Brush RowAccentBrush,
        Brush DotBrush,
        string Label,
        double SharePercentValue,
        string Total,
        string ShareText);

    public sealed record SessionModelDetailVM(
        string ModelName,
        string TurnsText,
        string InputText,
        string ThinkingText,
        string OutputText,
        string CacheText,
        string SpeedText,
        string TotalText,
        string CostText,
        string ShareText);

    public sealed record SessionChildDetailVM(
        string ConversationId,
        string Title,
        string Subtitle,
        string SurfaceLabel,
        Brush DotBrush,
        string ModelLabel,
        string TurnsText,
        string TotalText,
        string CostText);

    public sealed record SessionExpandedDetailVM(
        string ConversationId,
        string WorkspacePath,
        string DetailMetaLine1,
        string DetailMetaLine2,
        GridLength MixCacheCol,
        GridLength MixInputCol,
        GridLength MixOutputCol,
        GridLength MixThinkCol,
        string DetailInputText,
        string DetailThinkingText,
        string DetailOutputText,
        string DetailCacheText,
        Visibility WorkspaceActionsVisibility,
        Visibility OpenFolderVisibility,
        Visibility ModelBreakdownsHeaderVisibility,
        IReadOnlyList<SessionModelDetailVM> ModelBreakdowns,
        Visibility ChildrenSectionVisibility,
        string ChildrenHeaderText,
        IReadOnlyList<SessionChildDetailVM> ChildDetails);

    public sealed record SessionRowVM(
        string ConversationId,
        Brush RowBackground,
        Brush RowAccentBrush,
        Geometry ChevronPath,
        Visibility ProviderBadgeVisibility,
        string ProviderBadgeText,
        Brush ProviderBadgeBg,
        Brush ProviderBadgeBorder,
        Brush ProviderBadgeFg,
        string? ProviderBadgeTooltip,
        string Title,
        string Subtitle,
        Visibility ChildBadgeVisibility,
        string ChildBadgeText,
        string? ChildBadgeTooltip,
        string SurfaceLabel,
        Brush SurfaceDotBrush,
        string ModelLabel,
        Brush ModelForeground,
        string? ModelTooltip,
        string Turns,
        string Total,
        string CacheHit,
        Brush CacheHitForeground,
        string Speed,
        Brush SpeedForeground,
        string Cost,
        string UpdatedText,
        string? UpdatedTooltip,
        SessionExpandedDetailVM? ExpandedDetail);

    private sealed record ScanPipelineResult(
        Dictionary<TokenProviderKind, TokenScanReport> Reports,
        TokenScanReport MergedScan,
        TokenDashboardFilter PrebuiltFilter,
        TokenDashboardSnapshot? PrebuiltSnapshot,
        QuotaCapacitySnapshot? QuotaCapacity,
        string? LiveQuotaSignature);

    public TokenUsageWindow(
        TokenUsageScanner scanner,
        Func<string?> getCustomIdeDir,
        Func<string?> getCustomCliDir,
        double initialZoom = 1.0,
        string? initialProviderId = null,
        CodexTokenUsageScanner? codexScanner = null,
        Func<string?>? getCustomCodexDir = null,
        ClaudeTokenUsageScanner? claudeScanner = null,
        Func<string?>? getCustomClaudeDir = null,
        DashboardPreferences? initialPreferences = null,
        Func<string?>? getCockpitDataDir = null,
        Func<OverlaySnapshot?>? getOverlaySnapshot = null,
        Func<TokenScanReport, OverlaySnapshot?, string?, long?, QuotaCapacitySnapshot?>? quotaCapacityLoader = null,
        PiTokenUsageScanner? piScanner = null,
        Func<string?>? getCustomPiDir = null,
        bool? includePi = null)
        : this(
            TokenUsageProviderCatalog.CreateDefaultProviders(
                scanner,
                getCustomIdeDir,
                getCustomCliDir,
                codexScanner,
                getCustomCodexDir,
                claudeScanner,
                getCustomClaudeDir,
                piScanner,
                getCustomPiDir,
                includePi),
            initialZoom,
            initialProviderId,
            initialPreferences,
            getCockpitDataDir,
            getOverlaySnapshot,
            quotaCapacityLoader)
    {
    }

    public TokenUsageWindow(
        IReadOnlyList<ITokenUsageProvider> providers,
        double initialZoom = 1.0,
        string? initialProviderId = null,
        DashboardPreferences? initialPreferences = null,
        Func<string?>? getCockpitDataDir = null,
        Func<OverlaySnapshot?>? getOverlaySnapshot = null,
        Func<TokenScanReport, OverlaySnapshot?, string?, long?, QuotaCapacitySnapshot?>? quotaCapacityLoader = null)
    {
        if (providers is null || providers.Count == 0)
            throw new ArgumentException("At least one token usage provider is required.", nameof(providers));

        this.providers = providers;
        this.getCockpitDataDir = getCockpitDataDir;
        this.getOverlaySnapshot = getOverlaySnapshot;
        this.quotaCapacityLoader = quotaCapacityLoader;
        latestLiveOverlaySnapshot = getOverlaySnapshot?.Invoke();
        windowGeometrySaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        windowGeometrySaveTimer.Tick += (_, _) => FlushPendingGeometrySave();

        bool includeAllTab = TokenUsageProviderCatalog.CountImplemented(providers) >= 2;
        if (!string.IsNullOrWhiteSpace(initialProviderId))
        {
            var parsed = OverlayConfig.ParseDashboardProvider(initialProviderId);
            if (parsed.HasValue && providers.Any(p => p.Descriptor.Kind == parsed.Value))
                selectedProvider = parsed.Value;
            else
                selectedProvider = includeAllTab ? null : providers[0].Descriptor.Kind;
        }
        else
        {
            selectedProvider = includeAllTab
                ? null
                : providers[0].Descriptor.Kind;
        }

        if (initialPreferences is not null)
            ApplyInitialPreferencesState(initialPreferences);

        var initialFilter = new TokenDashboardFilter
        {
            Provider = selectedProvider,
            PeriodDays = selectedPeriodDays,
            SpecificDayLocal = selectedSpecificDay,
            Granularity = selectedGranularity,
            Surface = null,
            ModelDisplayName = null,
            WorkspaceKey = null,
            HideEmptySessions = initialHideEmptySessions,
            GroupSubagents = initialGroupSubagents,
            SearchQuery = string.Empty,
        };
        prestartedScanTask = StartScanAndPreAggregateTask(forceRescan: false, initialFilter);

        InitializeComponent();
        isUiReady = true;

        if (initialPreferences is not null)
            RestoreWindowGeometry();

        skeletonPulseBrush = TryFindResource("SkeletonPulseBrush") as SolidColorBrush;
        InitSkeletonPanels();
        SetInitialLoadingState(true);

        ApplyZoom(initialZoom, notify: false);
        suppressProviderEvents = true;
        try
        {
            InitProviderTabs();
        }
        finally
        {
            suppressProviderEvents = false;
        }
        InitStaticControls();
        SyncRestoredControlsToState();
        SyncProviderDependentModeControls();
        ApplyDetailTabVisibility();
        UpdateProviderViewState();
        lastPersistedPreferences = ExportPreferences();
        suppressPreferenceNotifications = false;

        SizeChanged += Window_SizeOrStateChanged;
        StateChanged += Window_SizeOrStateChanged;
        Closed += (_, _) =>
        {
            FlushPendingGeometrySave();
            isClosed = true;
            UncloakAfterInitialRender();
            hwndSource?.RemoveHook(WndProcHook);
            hwndSource = null;
            StopSmoothScroll();
            StopSkeletonAnimation();
            if (prestartedScanTask is { IsCompleted: false } pending)
                _ = pending.ContinueWith(static t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        };
        Loaded += async (_, _) =>
        {
            if (!hasCompletedInitialLoad)
                await RunScanAsync(forceRescan: false);
        };
    }

    private static ChartDisplayMode ParseChartDisplayMode(string? value, bool allowProviderStack) =>
        DashboardPreferences.NormalizeChartMode(value, allowProviderStack) switch
        {
            DashboardPreferences.ChartModeTokenStack => ChartDisplayMode.TokenStack,
            DashboardPreferences.ChartModeProviderStack => allowProviderStack ? ChartDisplayMode.ProviderStack : ChartDisplayMode.Line,
            _ => ChartDisplayMode.Line,
        };

    private static string FormatChartDisplayMode(ChartDisplayMode mode) => mode switch
    {
        ChartDisplayMode.TokenStack => DashboardPreferences.ChartModeTokenStack,
        ChartDisplayMode.ProviderStack => DashboardPreferences.ChartModeProviderStack,
        _ => DashboardPreferences.ChartModeLine,
    };

    private void ApplyInitialPreferencesState(DashboardPreferences raw)
    {
        var prefs = raw.Clone();
        selectedPeriodDays = DashboardPreferences.ParsePeriodDays(prefs.Period);
        selectedGranularity = DashboardPreferences.ParseGranularity(prefs.Granularity);
        selectedChartMetric = DashboardPreferences.ParseChartMetric(prefs.ChartMetric);
        preferredAllChartMode = ParseChartDisplayMode(prefs.ChartModeAll, allowProviderStack: true);
        preferredSingleChartMode = ParseChartDisplayMode(prefs.ChartModeSingle, allowProviderStack: false);
        mixShowProvidersInAll = prefs.MixShowProviders;
        isHeatmapHalfYear = !string.Equals(prefs.HeatmapSpan, DashboardPreferences.HeatmapSpan1y, StringComparison.OrdinalIgnoreCase);
        rightBreakdownShowProvidersInAll = !string.Equals(prefs.RightBreakdown, DashboardPreferences.BreakdownSurfaces, StringComparison.OrdinalIgnoreCase);
        activeDetailTab = DashboardPreferences.ToDetailTabTag(prefs.DetailTab);
        initialHideEmptySessions = prefs.HideEmptySessions;
        initialGroupSubagents = prefs.GroupSubagents;
        sessionsSortCol = prefs.SessionsSortCol;
        sessionsSortDesc = prefs.SessionsSortDesc;
        modelsSortCol = prefs.ModelsSortCol;
        modelsSortDesc = prefs.ModelsSortDesc;
        workspacesSortCol = prefs.WorkspacesSortCol;
        workspacesSortDesc = prefs.WorkspacesSortDesc;
        savedWindowWidth = prefs.WindowWidth;
        savedWindowHeight = prefs.WindowHeight;
        savedWindowMaximized = prefs.WindowMaximized;
        quotaCalibrationSinceMs = prefs.QuotaCalibrationSinceMs;
    }

    private void RestoreWindowGeometry()
    {
        var workArea = SystemParameters.WorkArea;
        if (savedWindowWidth is { } w && w > 0)
        {
            double maxW = workArea.Width > 0 ? Math.Max(MinWidth, workArea.Width) : DashboardPreferences.MaxWindowWidth;
            Width = Math.Clamp(w, MinWidth, maxW);
        }
        if (savedWindowHeight is { } h && h > 0)
        {
            double maxH = workArea.Height > 0 ? Math.Max(MinHeight, workArea.Height) : DashboardPreferences.MaxWindowHeight;
            Height = Math.Clamp(h, MinHeight, maxH);
        }
        if (savedWindowMaximized)
            WindowState = WindowState.Maximized;
    }

    private void SyncRestoredControlsToState()
    {
        bool prevFilterSuppress = suppressFilterEvents;
        bool prevModeSuppress = suppressModeEvents;
        suppressFilterEvents = true;
        suppressModeEvents = true;
        try
        {
            string expectedPeriodTag = selectedPeriodDays.HasValue
                ? selectedPeriodDays.Value.ToString(CultureInfo.InvariantCulture)
                : "All";
            if (PeriodSegmentedTrack.Child is Panel periodPanel)
            {
                foreach (var child in periodPanel.Children)
                {
                    if (child is RadioButton rb && rb.Tag is string tag)
                        rb.IsChecked = string.Equals(tag, expectedPeriodTag, StringComparison.Ordinal);
                }
            }

            if (selectedGranularity == ChartGranularity.ByHour)
                GranularityHourRadio.IsChecked = true;
            else
                GranularityDayRadio.IsChecked = true;

            if (MetricCombo.ItemsSource is IList<MetricChoice> metricChoices)
            {
                for (int i = 0; i < metricChoices.Count; i++)
                {
                    if (metricChoices[i].Metric == selectedChartMetric)
                    {
                        MetricCombo.SelectedIndex = i;
                        break;
                    }
                }
            }

            if (isHeatmapHalfYear)
                HeatmapHalfYearRadio.IsChecked = true;
            else
                HeatmapYearRadio.IsChecked = true;

            if (activeDetailTab == "Models")
                ModelsTabRadio.IsChecked = true;
            else if (activeDetailTab == "Workspaces")
                WorkspacesTabRadio.IsChecked = true;
            else
                SessionsTabRadio.IsChecked = true;

            HideEmptyCheck.IsChecked = initialHideEmptySessions;
            GroupSubagentsCheck.IsChecked = initialGroupSubagents;
        }
        finally
        {
            suppressFilterEvents = prevFilterSuppress;
            suppressModeEvents = prevModeSuppress;
        }
    }

    internal DashboardPreferences ExportPreferences()
    {
        var prefs = new DashboardPreferences
        {
            Period = DashboardPreferences.FormatPeriodDays(selectedPeriodDays),
            Granularity = DashboardPreferences.FormatGranularity(selectedGranularity),
            ChartModeAll = FormatChartDisplayMode(preferredAllChartMode),
            ChartModeSingle = FormatChartDisplayMode(preferredSingleChartMode == ChartDisplayMode.ProviderStack ? ChartDisplayMode.Line : preferredSingleChartMode),
            ChartMetric = DashboardPreferences.FormatChartMetric(selectedChartMetric),
            MixShowProviders = mixShowProvidersInAll,
            HeatmapSpan = isHeatmapHalfYear ? DashboardPreferences.HeatmapSpan6m : DashboardPreferences.HeatmapSpan1y,
            RightBreakdown = rightBreakdownShowProvidersInAll ? DashboardPreferences.BreakdownProviders : DashboardPreferences.BreakdownSurfaces,
            DetailTab = DashboardPreferences.FromDetailTabTag(activeDetailTab),
            HideEmptySessions = HideEmptyCheck?.IsChecked ?? initialHideEmptySessions,
            GroupSubagents = GroupSubagentsCheck?.IsChecked ?? initialGroupSubagents,
            SessionsSortCol = sessionsSortCol,
            SessionsSortDesc = sessionsSortDesc,
            ModelsSortCol = modelsSortCol,
            ModelsSortDesc = modelsSortDesc,
            WorkspacesSortCol = workspacesSortCol,
            WorkspacesSortDesc = workspacesSortDesc,
            WindowWidth = savedWindowWidth,
            WindowHeight = savedWindowHeight,
            WindowMaximized = savedWindowMaximized,
            QuotaCalibrationSinceMs = quotaCalibrationSinceMs,
        };
        prefs.Normalize();
        return prefs;
    }

    private void NotifyPreferencesChanged()
    {
        if (suppressPreferenceNotifications || !isUiReady || isClosed)
            return;

        var current = ExportPreferences();
        if (current.Equals(lastPersistedPreferences))
            return;

        lastPersistedPreferences = current;
        PreferencesChanged?.Invoke(current.Clone());
    }

    private void Window_SizeOrStateChanged(object? sender, EventArgs e)
    {
        if (!isUiReady || isClosed || !IsLoaded || !hasCompletedInitialLoad || suppressPreferenceNotifications)
            return;

        if (WindowState == WindowState.Minimized)
            return;

        if (WindowState == WindowState.Maximized)
        {
            savedWindowMaximized = true;
            if (!RestoreBounds.IsEmpty && RestoreBounds.Width >= MinWidth && RestoreBounds.Height >= MinHeight)
            {
                savedWindowWidth = Math.Clamp((int)Math.Round(RestoreBounds.Width), DashboardPreferences.MinWindowWidth, DashboardPreferences.MaxWindowWidth);
                savedWindowHeight = Math.Clamp((int)Math.Round(RestoreBounds.Height), DashboardPreferences.MinWindowHeight, DashboardPreferences.MaxWindowHeight);
            }
        }
        else if (WindowState == WindowState.Normal)
        {
            savedWindowMaximized = false;
            double curW = ActualWidth > 0 ? ActualWidth : Width;
            double curH = ActualHeight > 0 ? ActualHeight : Height;
            if (!double.IsNaN(curW) && !double.IsInfinity(curW) && curW >= MinWidth)
                savedWindowWidth = Math.Clamp((int)Math.Round(curW), DashboardPreferences.MinWindowWidth, DashboardPreferences.MaxWindowWidth);
            if (!double.IsNaN(curH) && !double.IsInfinity(curH) && curH >= MinHeight)
                savedWindowHeight = Math.Clamp((int)Math.Round(curH), DashboardPreferences.MinWindowHeight, DashboardPreferences.MaxWindowHeight);
        }

        windowGeometryDirty = true;
        windowGeometrySaveTimer.Stop();
        windowGeometrySaveTimer.Start();
    }

    private void FlushPendingGeometrySave()
    {
        windowGeometrySaveTimer.Stop();
        if (!windowGeometryDirty)
            return;

        windowGeometryDirty = false;
        NotifyPreferencesChanged();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        windowHwnd = new WindowInteropHelper(this).Handle;
        Win32.EnableDarkTitleBar(windowHwnd);
        Win32.SetTitleBarColor(windowHwnd, 0x0A, 0x0D, 0x12);

        hwndSource = HwndSource.FromHwnd(windowHwnd);
        if (hwndSource is not null)
        {
            if (hwndSource.CompositionTarget is not null)
            {
                hwndSource.CompositionTarget.BackgroundColor = Color.FromRgb(0x0A, 0x0D, 0x12);
                hwndSource.CompositionTarget.RenderMode = RenderMode.Default;
            }
            hwndSource.AddHook(WndProcHook);
        }

        if (Win32.SetWindowCloaked(windowHwnd, true))
        {
            isCloakedForInitialRender = true;
            uncloakFallbackTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(160),
            };
            uncloakFallbackTimer.Tick += (_, _) => UncloakAfterInitialRender();
            uncloakFallbackTimer.Start();
        }
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        if (isCloakedForInitialRender && !waitingFirstFrameUncloak)
        {
            waitingFirstFrameUncloak = true;
            postContentRenderFrames = 0;
            CompositionTarget.Rendering += OnPostContentRenderFrame;
        }
    }

    private void OnPostContentRenderFrame(object? sender, EventArgs e)
    {
        if (++postContentRenderFrames >= 2)
            UncloakAfterInitialRender();
    }

    private void UncloakAfterInitialRender()
    {
        if (uncloakFallbackTimer is not null)
        {
            uncloakFallbackTimer.Stop();
            uncloakFallbackTimer = null;
        }

        if (waitingFirstFrameUncloak)
        {
            CompositionTarget.Rendering -= OnPostContentRenderFrame;
            waitingFirstFrameUncloak = false;
        }

        if (isCloakedForInitialRender)
        {
            isCloakedForInitialRender = false;
            Win32.SetWindowCloaked(windowHwnd, false);
        }
    }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_ERASEBKGND && Win32.PaintClientBackground(hwnd, wParam, 0x0A, 0x0D, 0x12))
        {
            handled = true;
            return new IntPtr(1);
        }

        return IntPtr.Zero;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (isSmoothScrolling && e.Key is Key.PageUp or Key.PageDown or Key.Home or Key.End or Key.Up or Key.Down)
            StopSmoothScroll();

        if (e.Key == Key.F5)
        {
            _ = RunScanAsync(forceRescan: false);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (MoreMenuPopup.IsOpen)
            {
                MoreMenuPopup.IsOpen = false;
                e.Handled = true;
                return;
            }
            if (isFilterDrawerOpen)
            {
                SetFilterDrawerOpen(false);
                e.Handled = true;
                return;
            }
            if (expandedSessionId is not null && currentSnapshot is not null)
            {
                expandedSessionId = null;
                BindSessionsTable(currentSnapshot);
                e.Handled = true;
                return;
            }
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
            return;

        if (e.Key == Key.F)
        {
            if (IsActiveProviderAvailable())
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
            }
            e.Handled = true;
        }
        else if (e.Key == Key.R && (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
        {
            _ = RunScanAsync(forceRescan: true);
            e.Handled = true;
        }
        else if (e.Key is Key.OemPlus or Key.Add)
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

    internal void ApplyZoom(double zoom, bool notify)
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

    internal static double ComputeSmoothScrollTarget(
        double currentOffset,
        double previousTargetOffset,
        bool isScrolling,
        int wheelDelta,
        double scrollableHeight)
    {
        double maxOffset = Math.Max(0.0, scrollableHeight);
        double delta = -wheelDelta * SmoothScrollWheelFactor;
        double baseOffset = isScrolling && (previousTargetOffset - currentOffset) * delta >= 0.0
            ? previousTargetOffset
            : currentOffset;
        return Math.Clamp(baseOffset + delta, 0.0, maxOffset);
    }

    internal static (double NextOffset, bool Finished) ComputeSmoothScrollStep(
        double currentOffset,
        double targetOffset,
        double scrollableHeight,
        double dtSeconds)
    {
        double clampedTarget = Math.Clamp(targetOffset, 0.0, Math.Max(0.0, scrollableHeight));
        double diff = clampedTarget - currentOffset;
        if (Math.Abs(diff) <= SmoothScrollStopEpsilon)
            return (clampedTarget, true);

        double dt = Math.Clamp(dtSeconds, 0.001, 0.05);
        double blend = 1.0 - Math.Exp(-SmoothScrollDecayRate * dt);
        double next = currentOffset + diff * blend;
        if (Math.Abs(clampedTarget - next) <= SmoothScrollStopEpsilon)
            return (clampedTarget, true);

        return (next, false);
    }

    internal static bool ShouldCancelSmoothScrollOnScrollChanged(
        bool smoothScrollingActive,
        bool hasPendingSmoothOffset,
        double expectedSmoothOffset,
        double actualVerticalOffset,
        double verticalChange)
    {
        if (!smoothScrollingActive || Math.Abs(verticalChange) <= 0.001)
            return false;

        if (hasPendingSmoothOffset && Math.Abs(actualVerticalOffset - expectedSmoothOffset) <= 0.75)
            return false;

        return true;
    }

    internal void HandleWheelScrollDelta(int wheelDelta)
    {
        double currentOffset = isSmoothScrolling ? smoothCurrentOffset : MainScroller.VerticalOffset;
        double maxOffset = Math.Max(0, MainScroller.ScrollableHeight);
        double nextTarget = ComputeSmoothScrollTarget(currentOffset, smoothTargetOffset, isSmoothScrolling, wheelDelta, maxOffset);

        if (Math.Abs(nextTarget - currentOffset) <= SmoothScrollStopEpsilon)
        {
            if (isSmoothScrolling)
                StopSmoothScroll();
            return;
        }

        if (TrendOverlayCanvas.Children.Count > 0)
            TrendOverlayCanvas.Children.Clear();
        if (HeatmapOverlayCanvas.Children.Count > 0)
            HeatmapOverlayCanvas.Children.Clear();

        smoothTargetOffset = nextTarget;

        if (!isSmoothScrolling)
        {
            smoothCurrentOffset = currentOffset;
            pendingSmoothOffset = currentOffset;
            hasPendingSmoothOffset = false;
            isSmoothScrolling = true;
            smoothClock.Restart();
            lastFrameSeconds = 0;
            lastSmoothRenderingTime = TimeSpan.MinValue;
            highResTimerActive = Win32.TryBeginHighResolutionTimer(1);
            CompositionTarget.Rendering += OnSmoothScrollFrame;
        }
    }

    private void MainScroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None)
            return;

        if (SurfaceCombo.IsDropDownOpen || ModelCombo.IsDropDownOpen ||
            WorkspaceCombo.IsDropDownOpen || MetricCombo.IsDropDownOpen || MoreMenuPopup.IsOpen)
        {
            return;
        }

        e.Handled = true;
        HandleWheelScrollDelta(e.Delta);
    }

    internal void ApplySmoothScrollStep(double dtSeconds)
    {
        if (!isSmoothScrolling)
            return;

        var (nextOffset, finished) = ComputeSmoothScrollStep(
            smoothCurrentOffset,
            smoothTargetOffset,
            MainScroller.ScrollableHeight,
            dtSeconds);

        smoothCurrentOffset = nextOffset;
        pendingSmoothOffset = nextOffset;
        hasPendingSmoothOffset = true;
        MainScroller.ScrollToVerticalOffset(nextOffset);

        if (finished)
            StopSmoothScroll();
    }

    private void OnSmoothScrollFrame(object? sender, EventArgs e)
    {
        if (e is RenderingEventArgs renderingArgs)
        {
            if (renderingArgs.RenderingTime == lastSmoothRenderingTime)
                return;
            lastSmoothRenderingTime = renderingArgs.RenderingTime;
        }

        double nowSec = smoothClock.Elapsed.TotalSeconds;
        double dt = nowSec - lastFrameSeconds;
        lastFrameSeconds = nowSec;

        ApplySmoothScrollStep(dt);
    }

    private void MainScroller_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (isSmoothScrolling && IsInsideScrollBar(e.OriginalSource as DependencyObject))
            StopSmoothScroll();
    }

    private static bool IsInsideScrollBar(DependencyObject? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is System.Windows.Controls.Primitives.ScrollBar or System.Windows.Controls.Primitives.Thumb)
                return true;

            current = current is Visual visual
                ? VisualTreeHelper.GetParent(visual)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    private void MainScroller_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!isSmoothScrolling || Math.Abs(e.VerticalChange) <= 0.001)
            return;

        if (ShouldCancelSmoothScrollOnScrollChanged(
                isSmoothScrolling,
                hasPendingSmoothOffset,
                pendingSmoothOffset,
                e.VerticalOffset,
                e.VerticalChange))
        {
            StopSmoothScroll();
            return;
        }

        hasPendingSmoothOffset = false;
    }

    private void StopSmoothScroll()
    {
        if (isSmoothScrolling)
        {
            CompositionTarget.Rendering -= OnSmoothScrollFrame;
            smoothClock.Stop();
            lastSmoothRenderingTime = TimeSpan.MinValue;
            hasPendingSmoothOffset = false;
            isSmoothScrolling = false;
        }

        if (highResTimerActive)
        {
            highResTimerActive = false;
            Win32.EndHighResolutionTimer(1);
        }
    }

    #endregion

    #region Initialization & Provider Switching

    private void InitProviderTabs()
    {
        ProviderTabsPanel.Children.Clear();
        var segStyle = (Style)FindResource("SegmentRadioStyle");
        bool includeAllTab = TokenUsageProviderCatalog.CountImplemented(providers) >= 2;

        if (includeAllTab)
        {
            var allRadio = new RadioButton
            {
                GroupName = "ProviderGroup",
                Style = segStyle,
                Padding = new Thickness(11, 4, 11, 4),
                Content = "Все",
                Tag = "ALL",
                IsChecked = selectedProvider is null,
            };
            allRadio.Checked += ProviderTabRadio_Checked;
            ProviderTabsPanel.Children.Add(allRadio);
        }

        foreach (var provider in providers)
        {
            var desc = provider.Descriptor;
            bool isComingSoon = desc.Availability != TokenProviderAvailability.Ready;
            var dotColor = ParseColorOrDefault(desc.AccentHex, Color.FromRgb(0x6E, 0x8B, 0xFF));

            var labelPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            labelPanel.Children.Add(new Ellipse
            {
                Width = 6.5,
                Height = 6.5,
                Fill = Freeze(dotColor),
                Opacity = isComingSoon ? 0.65 : 1.0,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            labelPanel.Children.Add(new TextBlock
            {
                Text = desc.DisplayName,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var radio = new RadioButton
            {
                GroupName = "ProviderGroup",
                Style = segStyle,
                Padding = new Thickness(10, 4, 10, 4),
                Content = labelPanel,
                Tag = desc.Kind,
                IsChecked = selectedProvider == desc.Kind,
                Opacity = isComingSoon ? 0.72 : 1.0,
                ToolTip = isComingSoon ? $"{desc.DisplayName} · скоро" : desc.SummaryDescription,
            };
            radio.Checked += ProviderTabRadio_Checked;
            ProviderTabsPanel.Children.Add(radio);
        }

        ApplyProviderTabVisuals();
        InitHeatmapAllLegend();
    }

    private void InitHeatmapAllLegend()
    {
        HeatmapAllLegendPanel.Children.Clear();
        var readyProviders = providers
            .Where(p => p.Descriptor.Availability == TokenProviderAvailability.Ready)
            .ToList();

        for (int i = 0; i < readyProviders.Count; i++)
        {
            var kind = readyProviders[i].Descriptor.Kind;
            HeatmapAllLegendPanel.Children.Add(new Border
            {
                Width = 8,
                Height = 8,
                CornerRadius = new CornerRadius(2),
                Background = GetProviderAccentBrush(kind),
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            HeatmapAllLegendPanel.Children.Add(new TextBlock
            {
                Text = GetProviderShortCode(kind),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextSubtleBrush,
                Margin = i + 1 < readyProviders.Count ? new Thickness(0, 0, 8, 0) : new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
    }

    private void ApplyProviderTabVisuals()
    {
        foreach (var child in ProviderTabsPanel.Children)
        {
            if (child is not RadioButton rb)
                continue;

            if (rb.IsChecked == true)
            {
                Color accent = Color.FromRgb(0x6E, 0x8B, 0xFF);
                if (rb.Tag is TokenProviderKind pk)
                {
                    var desc = ResolveSelectedProviderImpl(pk)?.Descriptor
                        ?? TokenUsageProviderCatalog.GetDescriptor(pk);
                    accent = ParseColorOrDefault(desc.AccentHex, accent);
                }

                const byte bgAlpha = 0x26;
                const byte borderAlpha = 0x45;
                rb.Background = Freeze(Color.FromArgb(bgAlpha, accent.R, accent.G, accent.B));
                rb.BorderBrush = Freeze(Color.FromArgb(borderAlpha, accent.R, accent.G, accent.B));
            }
            else
            {
                rb.ClearValue(BackgroundProperty);
                rb.ClearValue(BorderBrushProperty);
            }
        }
    }

    private ITokenUsageProvider? ResolveSelectedProviderImpl(TokenProviderKind kind) =>
        providers.FirstOrDefault(p => p.Descriptor.Kind == kind);

    private void InitStaticControls()
    {
        suppressFilterEvents = true;

        SurfaceCombo.ItemsSource = new[]
        {
            new ComboChoice<SessionSurfaceKind?>(null, "Все источники"),
            new ComboChoice<SessionSurfaceKind?>(SessionSurfaceKind.VsCode, "VS Code / IDE"),
            new ComboChoice<SessionSurfaceKind?>(SessionSurfaceKind.Cli, "CLI"),
            new ComboChoice<SessionSurfaceKind?>(SessionSurfaceKind.T3, "T3 Code"),
            new ComboChoice<SessionSurfaceKind?>(SessionSurfaceKind.Subagent, "Субагенты"),
            new ComboChoice<SessionSurfaceKind?>(SessionSurfaceKind.Swarm, "Рой (Swarm)"),
        };
        SurfaceCombo.SelectedIndex = 0;

        ModelCombo.ItemsSource = new[] { new ComboChoice<string?>(null, "Все модели") };
        ModelCombo.SelectedIndex = 0;

        WorkspaceCombo.ItemsSource = new[] { new ComboChoice<string?>(null, "Все папки") };
        WorkspaceCombo.SelectedIndex = 0;

        MetricCombo.ItemsSource = new[]
        {
            new MetricChoice(ChartMetricKind.TotalTokens, "Всего токенов", Freeze(GetMetricColor(ChartMetricKind.TotalTokens))),
            new MetricChoice(ChartMetricKind.CacheTokens, "Кэш", Freeze(GetMetricColor(ChartMetricKind.CacheTokens))),
            new MetricChoice(ChartMetricKind.InputTokens, "Входные", Freeze(GetMetricColor(ChartMetricKind.InputTokens))),
            new MetricChoice(ChartMetricKind.OutputTokens, "Выходные", Freeze(GetMetricColor(ChartMetricKind.OutputTokens))),
            new MetricChoice(ChartMetricKind.ThinkingTokens, "Размышления", Freeze(GetMetricColor(ChartMetricKind.ThinkingTokens))),
            new MetricChoice(ChartMetricKind.CostUsd, "Эквив. API $", Freeze(GetMetricColor(ChartMetricKind.CostUsd))),
            new MetricChoice(ChartMetricKind.TurnCount, "Ходы", Freeze(GetMetricColor(ChartMetricKind.TurnCount))),
            new MetricChoice(ChartMetricKind.TokensPerSecond, "Скорость (tok/s)", Freeze(GetMetricColor(ChartMetricKind.TokensPerSecond))),
            new MetricChoice(ChartMetricKind.AvgTtftSeconds, "Средний TTFT", Freeze(GetMetricColor(ChartMetricKind.AvgTtftSeconds))),
        };
        MetricCombo.SelectedIndex = 0;

        suppressFilterEvents = false;
    }

    internal void SelectProvider(TokenProviderKind? kind)
    {
        if (selectedProvider == kind)
            return;

        suppressProviderEvents = true;
        try
        {
            foreach (var child in ProviderTabsPanel.Children)
            {
                if (child is RadioButton rb)
                {
                    bool match = kind is null
                        ? rb.Tag is string s && s == "ALL"
                        : rb.Tag is TokenProviderKind pk && pk == kind.Value;
                    if (match)
                    {
                        rb.IsChecked = true;
                        break;
                    }
                }
            }
        }
        finally
        {
            suppressProviderEvents = false;
        }

        ApplySelectedProviderChange(kind, notify: true);
    }

    private void ApplySelectedProviderChange(TokenProviderKind? next, bool notify)
    {
        selectedProvider = next;
        ApplyProviderTabVisuals();
        SyncProviderDependentModeControls();
        UpdateProviderViewState();
        if (IsActiveProviderAvailable() && currentScan is not null)
            RebuildDashboard(resetPages: true);
        else
        {
            BindQuotaCapacityCard();
            if (currentScan is not null)
                UpdateStoreStatusText(currentScan);
        }

        if (notify)
            ProviderChanged?.Invoke(selectedProvider);
    }

    private bool HasMultipleReadyProviders() =>
        TokenUsageProviderCatalog.CountImplemented(providers) >= 2;

    private bool IsAllMultiProviderMode() =>
        selectedProvider is null && HasMultipleReadyProviders();

    private void SyncProviderDependentModeControls()
    {
        bool isAllMulti = IsAllMultiProviderMode();
        suppressModeEvents = true;
        try
        {
            // Trend chart mode radios: keep Линия + Стек always, expose Провайдеры in «Все» mode
            ProviderStackModeRadio.Visibility = isAllMulti ? Visibility.Visible : Visibility.Collapsed;
            var targetMode = isAllMulti ? preferredAllChartMode : preferredSingleChartMode;
            if (!isAllMulti && targetMode == ChartDisplayMode.ProviderStack)
                targetMode = ChartDisplayMode.Line;
            if (targetMode == ChartDisplayMode.ProviderStack && !IsSummableChartMetric(selectedChartMetric))
            {
                selectedChartMetric = ChartMetricKind.TotalTokens;
                suppressFilterEvents = true;
                MetricCombo.SelectedIndex = 0;
                suppressFilterEvents = false;
            }

            chartMode = targetMode;
            LineModeRadio.IsChecked = targetMode == ChartDisplayMode.Line;
            StackModeRadio.IsChecked = targetMode == ChartDisplayMode.TokenStack;
            ProviderStackModeRadio.IsChecked = targetMode == ChartDisplayMode.ProviderStack;

            // Row 1b Mix bar toggle
            MixModeToggleBorder.Visibility = isAllMulti ? Visibility.Visible : Visibility.Collapsed;
            MixModeProvidersRadio.IsChecked = mixShowProvidersInAll;
            MixModeTypesRadio.IsChecked = !mixShowProvidersInAll;

            // Heatmap top-right legend
            HeatmapAllLegendPanel.Visibility = isAllMulti ? Visibility.Visible : Visibility.Collapsed;
            HeatmapSingleLegendPanel.Visibility = isAllMulti ? Visibility.Collapsed : Visibility.Visible;
            if (!isAllMulti)
            {
                var palette = GetHeatmapPalette(selectedProvider ?? TokenProviderKind.Antigravity);
                HeatmapLegendSq0.Background = palette[0];
                HeatmapLegendSq1.Background = palette[1];
                HeatmapLegendSq2.Background = palette[2];
                HeatmapLegendSq3.Background = palette[3];
                HeatmapLegendSq4.Background = palette[4];
            }

            // Right breakdown card (Провайдеры | Источники)
            RightBreakdownToggleBorder.Visibility = isAllMulti ? Visibility.Visible : Visibility.Collapsed;
            SurfacesCardTitleText.Visibility = isAllMulti ? Visibility.Collapsed : Visibility.Visible;
            RightBreakdownProvidersRadio.IsChecked = rightBreakdownShowProvidersInAll;
            RightBreakdownSurfacesRadio.IsChecked = !rightBreakdownShowProvidersInAll;
            SurfacesCardHintText.Text = isAllMulti && rightBreakdownShowProvidersInAll
                ? "Клик — вкладка"
                : "Клик — фильтр";

            if (!isInitialLoading)
            {
                bool showProviders = isAllMulti && rightBreakdownShowProvidersInAll;
                ProvidersBreakdownItemsControl.Visibility = showProviders ? Visibility.Visible : Visibility.Collapsed;
                SurfacesItemsControl.Visibility = showProviders ? Visibility.Collapsed : Visibility.Visible;
            }
        }
        finally
        {
            suppressModeEvents = false;
        }
    }

    internal void SetChartDisplayMode(ChartDisplayMode mode)
    {
        if (mode == ChartDisplayMode.ProviderStack && !IsAllMultiProviderMode())
            return;

        switch (mode)
        {
            case ChartDisplayMode.Line:
                LineModeRadio.IsChecked = true;
                break;
            case ChartDisplayMode.TokenStack:
                StackModeRadio.IsChecked = true;
                break;
            case ChartDisplayMode.ProviderStack:
                ProviderStackModeRadio.IsChecked = true;
                break;
        }
    }

    internal void SetMixBarProviders(bool showProviders)
    {
        if (!IsAllMultiProviderMode())
            return;

        if (showProviders)
            MixModeProvidersRadio.IsChecked = true;
        else
            MixModeTypesRadio.IsChecked = true;
    }

    internal void SetRightBreakdownProviders(bool showProviders)
    {
        if (!IsAllMultiProviderMode())
            return;

        if (showProviders)
            RightBreakdownProvidersRadio.IsChecked = true;
        else
            RightBreakdownSurfacesRadio.IsChecked = true;
    }

    internal void SelectDetailTab(string tabTag)
    {
        activeDetailTab = tabTag;
        if (tabTag == "Models" && ModelsTabRadio.IsChecked != true)
            ModelsTabRadio.IsChecked = true;
        else if (tabTag == "Workspaces" && WorkspacesTabRadio.IsChecked != true)
            WorkspacesTabRadio.IsChecked = true;
        else if (tabTag == "Sessions" && SessionsTabRadio.IsChecked != true)
            SessionsTabRadio.IsChecked = true;

        ApplyDetailTabVisibility();
        NotifyPreferencesChanged();
    }

    internal void SetPeriod(int? days)
    {
        string expectedTag = days.HasValue ? days.Value.ToString(CultureInfo.InvariantCulture) : "All";
        if (PeriodSegmentedTrack.Child is Panel panel)
        {
            foreach (var child in panel.Children)
            {
                if (child is RadioButton rb && rb.Tag is string tag && string.Equals(tag, expectedTag, StringComparison.Ordinal))
                {
                    rb.IsChecked = true;
                    break;
                }
            }
        }
    }

    internal void SetGranularity(ChartGranularity granularity)
    {
        if (granularity == ChartGranularity.ByHour)
            GranularityHourRadio.IsChecked = true;
        else
            GranularityDayRadio.IsChecked = true;
    }

    internal void SetChartMetric(ChartMetricKind metric)
    {
        if (MetricCombo.ItemsSource is IList<MetricChoice> choices)
        {
            for (int i = 0; i < choices.Count; i++)
            {
                if (choices[i].Metric == metric)
                {
                    MetricCombo.SelectedIndex = i;
                    break;
                }
            }
        }
    }

    internal void SetHideEmptySessions(bool hideEmpty) => HideEmptyCheck.IsChecked = hideEmpty;

    internal void SetGroupSubagents(bool group) => GroupSubagentsCheck.IsChecked = group;

    internal void SortWorkspacesBy(string col)
    {
        ToggleSort(ref workspacesSortCol, ref workspacesSortDesc, col, defaultDesc: col != "Name");
        workspacesPageIndex = 0;
        if (currentSnapshot is not null)
            BindWorkspacesTable(currentSnapshot);
        NotifyPreferencesChanged();
    }

    internal void ToggleFilterBar() =>
        SetFilterDrawerOpen(!isFilterDrawerOpen);

    private void SetFilterDrawerOpen(bool open)
    {
        isFilterDrawerOpen = open;
        if (FilterDrawerBorder is not null)
            FilterDrawerBorder.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
    }

    private ITokenUsageProvider? ResolveSelectedProviderImpl() =>
        selectedProvider.HasValue
            ? providers.FirstOrDefault(p => p.Descriptor.Kind == selectedProvider.Value)
            : null;

    private static bool IsProviderAvailable(IReadOnlyList<ITokenUsageProvider> providerList, TokenProviderKind? provider)
    {
        if (!provider.HasValue)
            return TokenUsageProviderCatalog.CountImplemented(providerList) > 0;

        var impl = providerList.FirstOrDefault(p => p.Descriptor.Kind == provider.Value);
        return impl is { Descriptor.Availability: TokenProviderAvailability.Ready };
    }

    private bool IsActiveProviderAvailable() =>
        IsProviderAvailable(providers, selectedProvider);

    private void UpdateProviderViewState()
    {
        bool available = IsActiveProviderAvailable();
        if (available)
        {
            ProviderComingSoonPanel.Visibility = Visibility.Collapsed;
            MainScroller.Visibility = Visibility.Visible;
            FilterToggleBtn.IsEnabled = true;
            PeriodSegmentedTrack.IsEnabled = true;
            PeriodSegmentedTrack.Opacity = 1.0;
            if (FilterDrawerBorder is not null)
                FilterDrawerBorder.Visibility = isFilterDrawerOpen ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            var desc = ResolveSelectedProviderImpl()?.Descriptor
                ?? TokenUsageProviderCatalog.GetDescriptor(selectedProvider ?? TokenProviderKind.Codex);
            PopulateComingSoonPanel(desc);
            ProviderComingSoonPanel.Visibility = Visibility.Visible;
            MainScroller.Visibility = Visibility.Collapsed;
            FilterToggleBtn.IsEnabled = false;
            PeriodSegmentedTrack.IsEnabled = false;
            PeriodSegmentedTrack.Opacity = 0.45;
            if (FilterDrawerBorder is not null)
                FilterDrawerBorder.Visibility = Visibility.Collapsed;
            ActiveFilterChipsPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void PopulateComingSoonPanel(TokenProviderDescriptor desc)
    {
        var accent = ParseColorOrDefault(desc.AccentHex, Color.FromRgb(0x34, 0xD3, 0x99));
        ComingSoonDot.Fill = Freeze(accent);
        ComingSoonTitleText.Text = desc.DisplayName;
        ComingSoonDescText.Text = desc.SummaryDescription;
        ComingSoonSourcePathText.Text = desc.ExpectedDataSourceHint;

        ComingSoonCapabilitiesPanel.Children.Clear();
        var tags = new List<string> { "Токены и сессии" };
        if (desc.Capabilities.SupportsCacheMetrics) tags.Add("Кэш и экономия");
        if (desc.Capabilities.SupportsThinkingTokens) tags.Add("Размышления");
        if (desc.Capabilities.SupportsSpeedMetrics) tags.Add("Скорость (tok/s)");
        tags.Add("Эквивалент API $");

        foreach (var tag in tags)
        {
            ComingSoonCapabilitiesPanel.Children.Add(new Border
            {
                Background = Freeze(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
                BorderBrush = Freeze(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 6, 6),
                Child = new TextBlock
                {
                    Text = tag,
                    FontSize = 11.5,
                    Foreground = TextSubtleBrush,
                },
            });
        }
    }

    private void ProviderTabRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (!isUiReady || suppressProviderEvents || sender is not RadioButton rb)
            return;

        TokenProviderKind? next = rb.Tag is TokenProviderKind pk ? pk : null;
        if (selectedProvider == next)
            return;

        ApplySelectedProviderChange(next, notify: true);
    }

    private void BackToAntigravityBtn_Click(object sender, RoutedEventArgs e) =>
        SelectProvider(TokenProviderKind.Antigravity);

    #endregion

    #region Scanning & Dashboard Aggregation

    public Task RunScanAsync(bool forceRescan)
    {
        if (activeScanTask is not null && !activeScanTask.IsCompleted)
            return activeScanTask;

        activeScanTask = RunScanCoreAsync(forceRescan);
        return activeScanTask;
    }

    private Task<ScanPipelineResult> StartScanAndPreAggregateTask(bool forceRescan, TokenDashboardFilter filter)
    {
        var readyProviders = providers
            .Where(p => p.Descriptor.Availability == TokenProviderAvailability.Ready)
            .ToList();
        var liveSnap = latestLiveOverlaySnapshot ?? getOverlaySnapshot?.Invoke();
        var liveSig = BuildOverlayQuotaSignature(liveSnap);
        var tier = selectedQuotaCapTier;
        var sinceMs = quotaCalibrationSinceMs;

        return Task.Run(() =>
        {
            var sw = Stopwatch.StartNew();
            var concurrent = new ConcurrentDictionary<TokenProviderKind, TokenScanReport>();
            if (readyProviders.Count == 1)
            {
                var p = readyProviders[0];
                concurrent[p.Descriptor.Kind] = p.Scan(forceRescan);
            }
            else if (readyProviders.Count > 1)
            {
                Parallel.ForEach(readyProviders, p =>
                {
                    concurrent[p.Descriptor.Kind] = p.Scan(forceRescan);
                });
            }

            var dict = new Dictionary<TokenProviderKind, TokenScanReport>(concurrent);
            sw.Stop();

            var merged = MergeReports(dict, sw.ElapsedMilliseconds);
            TokenDashboardSnapshot? prebuilt = null;
            if (IsProviderAvailable(providers, filter.Provider))
                prebuilt = TokenUsageAggregator.Build(merged, filter);

            QuotaCapacitySnapshot? quotaCap = null;
            if (dict.TryGetValue(TokenProviderKind.Antigravity, out var agRep)
                && (quotaCapacityLoader is not null || getCockpitDataDir is not null))
            {
                quotaCap = EvaluateQuotaCapacity(agRep, liveSnap, tier, sinceMs);
            }

            return new ScanPipelineResult(dict, merged, filter, prebuilt, quotaCap, liveSig);
        });
    }

    private QuotaCapacitySnapshot? EvaluateQuotaCapacity(
        TokenScanReport? agReport,
        OverlaySnapshot? liveSnap,
        string? tier,
        long? sinceMs)
    {
        if (agReport is null)
            return null;

        if (quotaCapacityLoader is not null)
            return quotaCapacityLoader(agReport, liveSnap, tier, sinceMs);

        if (getCockpitDataDir is not null)
            return AntigravityQuotaCapacityCalibrator.Analyze(
                agReport,
                getCockpitDataDir(),
                liveSnap,
                tier,
                calibrationSinceMs: sinceMs);

        return null;
    }

    public void UpdateQuotaSnapshot(OverlaySnapshot? snapshot)
    {
        latestLiveOverlaySnapshot = snapshot;
        if (isClosed || !isUiReady || isInitialLoading)
            return;

        if (quotaCapacityLoader is null && getCockpitDataDir is null)
            return;

        var sig = BuildOverlayQuotaSignature(snapshot);
        if (string.Equals(sig, lastLiveQuotaSignature, StringComparison.Ordinal))
            return;

        lastLiveQuotaSignature = sig;
        if (!providerReports.TryGetValue(TokenProviderKind.Antigravity, out var agRep))
            return;

        _ = RefreshQuotaCapacityAsync(agRep, snapshot, selectedQuotaCapTier, quotaCalibrationSinceMs);
    }

    private async Task RefreshQuotaCapacityAsync(
        TokenScanReport agReport,
        OverlaySnapshot? liveSnap,
        string? tier,
        long? sinceMs)
    {
        int gen = Interlocked.Increment(ref quotaCapGeneration);
        QuotaCapacitySnapshot? next = null;
        try
        {
            next = await Task.Run(() => EvaluateQuotaCapacity(agReport, liveSnap, tier, sinceMs));
        }
        catch
        {
            return;
        }

        if (isClosed || gen != Volatile.Read(ref quotaCapGeneration))
            return;

        currentQuotaCapacity = next;
        BindQuotaCapacityCard();
    }

    private static string? BuildOverlayQuotaSignature(OverlaySnapshot? snap)
    {
        if (snap is null)
            return null;

        var sb = new StringBuilder(128);
        static void AppendAcc(StringBuilder s, AccountQuotaState? acc)
        {
            if (acc is null) return;
            s.Append(acc.Id).Append(':')
                .Append(acc.IsCurrent ? '1' : '0').Append(':')
                .Append(acc.SubscriptionTier).Append(':')
                .Append(acc.Weekly?.Percentage).Append(':')
                .Append(acc.FiveHour?.Percentage).Append(';');
        }

        AppendAcc(sb, snap.ActiveAccount);
        foreach (var other in snap.OtherAccounts)
            AppendAcc(sb, other);
        return sb.ToString();
    }

    private async Task RunScanCoreAsync(bool forceRescan)
    {
        if (isScanning || isClosed) return;
        isScanning = true;
        RefreshBtn.IsEnabled = false;
        MenuRefreshBtn.IsEnabled = false;
        MenuRescanBtn.IsEnabled = false;
        StoresStatusDot.Fill = WarnBrush;
        ScanStatsText.Text = forceRescan ? "Перескан…" : "Чтение…";

        try
        {
            var capturedFilter = CaptureCurrentFilter();
            Task<ScanPipelineResult> pipelineTask;
            if (!forceRescan && prestartedScanTask is not null)
            {
                pipelineTask = prestartedScanTask;
                prestartedScanTask = null;
            }
            else
            {
                if (forceRescan)
                    prestartedScanTask = null;
                pipelineTask = StartScanAndPreAggregateTask(forceRescan, capturedFilter);
            }

            var result = await pipelineTask;
            if (isClosed)
                return;

            directoryExistsCache.Clear();
            providerReports.Clear();
            foreach (var kv in result.Reports)
                providerReports[kv.Key] = kv.Value;

            currentScan = result.MergedScan;
            currentQuotaCapacity = result.QuotaCapacity;
            lastLiveQuotaSignature = result.LiveQuotaSignature;
            Interlocked.Increment(ref quotaCapGeneration);
            hasCompletedInitialLoad = true;
            SetInitialLoadingState(false);
            UpdateStoreStatusText(currentScan);

            if (IsActiveProviderAvailable())
            {
                var latestFilter = CaptureCurrentFilter();
                if (result.PrebuiltSnapshot is not null && Equals(latestFilter, result.PrebuiltFilter))
                    ApplyDashboardSnapshot(result.PrebuiltSnapshot, currentScan, resetPages: false);
                else
                    RebuildDashboard(resetPages: false);
            }
            else
            {
                BindQuotaCapacityCard();
            }

            if (latestLiveOverlaySnapshot is not null)
                UpdateQuotaSnapshot(latestLiveOverlaySnapshot);
        }
        finally
        {
            if (!isClosed)
            {
                isScanning = false;
                RefreshBtn.IsEnabled = true;
                MenuRefreshBtn.IsEnabled = true;
                MenuRescanBtn.IsEnabled = true;
            }
        }
    }

    private static TokenScanReport MergeReports(
        IReadOnlyDictionary<TokenProviderKind, TokenScanReport> reports,
        long? wallElapsedMs = null)
    {
        if (reports.TryGetValue(TokenProviderKind.Antigravity, out var agReport) && reports.Count == 1)
            return agReport;

        var allSessions = reports.Values
            .SelectMany(r => r.Sessions)
            .OrderByDescending(s => s.LastModifiedAtMs)
            .ToList();

        var first = reports.Values.FirstOrDefault();
        return new TokenScanReport(
            IdeDataDir: first?.IdeDataDir ?? string.Empty,
            CliDataDir: first?.CliDataDir ?? string.Empty,
            IdeDirExists: reports.Values.Any(r => r.IdeDirExists),
            CliDirExists: reports.Values.Any(r => r.CliDirExists),
            DbFilesChecked: reports.Values.Sum(r => r.DbFilesChecked),
            CacheHits: reports.Values.Sum(r => r.CacheHits),
            CacheMisses: reports.Values.Sum(r => r.CacheMisses),
            DurationMs: wallElapsedMs ?? (reports.Count > 0 ? reports.Values.Max(r => r.DurationMs) : 0),
            SyncedAt: reports.Count > 0 ? reports.Values.Max(r => r.SyncedAt) : DateTimeOffset.Now,
            Sessions: allSessions,
            T3DataDirs: first?.T3DataDirs,
            T3DirExists: reports.Values.Any(r => r.T3DirExists));
    }

    private TokenDashboardFilter CaptureCurrentFilter()
    {
        var surface = (SurfaceCombo.SelectedItem as ComboChoice<SessionSurfaceKind?>)?.Value;
        var model = (ModelCombo.SelectedItem as ComboChoice<string?>)?.Value;
        var workspace = (WorkspaceCombo.SelectedItem as ComboChoice<string?>)?.Value;
        bool hideEmpty = HideEmptyCheck.IsChecked == true;
        bool groupSubagents = GroupSubagentsCheck.IsChecked != false;
        var query = SearchBox.Text;

        return new TokenDashboardFilter
        {
            Provider = selectedProvider,
            PeriodDays = selectedPeriodDays,
            SpecificDayLocal = selectedSpecificDay,
            Granularity = selectedGranularity,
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
        if (currentScan is null || !IsActiveProviderAvailable())
            return;

        if (resetPages)
        {
            modelsPageIndex = 0;
            workspacesPageIndex = 0;
            sessionsPageIndex = 0;
        }

        var filter = CaptureCurrentFilter();
        var snap = TokenUsageAggregator.Build(currentScan, filter);
        ApplyDashboardSnapshot(snap, currentScan, resetPages: false);
    }

    private void ApplyDashboardSnapshot(TokenDashboardSnapshot snap, TokenScanReport scan, bool resetPages)
    {
        if (resetPages)
        {
            modelsPageIndex = 0;
            workspacesPageIndex = 0;
            sessionsPageIndex = 0;
        }

        currentSnapshot = snap;
        RefreshDynamicDropdowns(snap);

        var updatedFilter = CaptureCurrentFilter();
        if (!string.Equals(updatedFilter.ModelDisplayName, snap.AppliedFilter.ModelDisplayName, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(updatedFilter.WorkspaceKey, snap.AppliedFilter.WorkspaceKey, StringComparison.OrdinalIgnoreCase))
        {
            snap = TokenUsageAggregator.Build(scan, updatedFilter);
            currentSnapshot = snap;
        }

        UpdateStoreStatusText(scan);
        UpdateFilterDrawerBadge(snap.AppliedFilter);
        RenderActiveFilterChips(snap.AppliedFilter);
        BindKpiCards(snap);
        BindTokenCompositionBar(snap);
        BindQuotaCapacityCard();
        UpdateHeatmapSubtitle(GetDisplayHeatmap(snap));

        ChartTitleText.Text = selectedSpecificDay.HasValue
            ? $"Динамика · {selectedSpecificDay.Value:dd.MM}"
            : "Динамика";

        BindRightBreakdownCard(snap);
        UpdateDetailTabHeaders(snap);

        sessionsTabDirty = true;
        modelsTabDirty = true;
        workspacesTabDirty = true;
        EnsureActiveDetailTabBound();

        RenderChart();
        RenderHeatmap();
    }

    private void UpdateStoreStatusText(TokenScanReport report)
    {
        if (selectedProvider == TokenProviderKind.Antigravity)
        {
            var ag = providerReports.TryGetValue(TokenProviderKind.Antigravity, out var agRep) ? agRep : report;
            var storeParts = new List<string>(3);
            if (ag.IdeDirExists) storeParts.Add("IDE");
            if (ag.CliDirExists) storeParts.Add("CLI");
            if (ag.T3DirExists) storeParts.Add("T3");
            bool anyOk = storeParts.Count > 0;
            StoresStatusDot.Fill = anyOk ? GoodBrush : WarnBrush;
            var storesLabel = anyOk ? string.Join("+", storeParts) : "Нет БД";
            ScanStatsText.Text = $"{storesLabel} · {ag.DbFilesChecked} БД · {ag.DurationMs} мс";
            ScanSubStatsText.Text = $"Кэш: {ag.CacheHits}/{ag.DbFilesChecked} · {ag.SyncedAt.ToLocalTime():HH:mm:ss}";
            return;
        }

        if (selectedProvider == TokenProviderKind.Codex)
        {
            if (providerReports.TryGetValue(TokenProviderKind.Codex, out var cx))
            {
                bool anyOk = cx.IdeDirExists || cx.CliDirExists || cx.DbFilesChecked > 0;
                StoresStatusDot.Fill = anyOk ? GoodBrush : WarnBrush;
                ScanStatsText.Text = anyOk
                    ? $"Codex · {cx.DbFilesChecked} сесс. · {cx.DurationMs} мс"
                    : "Codex не найден";
                ScanSubStatsText.Text = $"Кэш: {cx.CacheHits}/{cx.DbFilesChecked} · {cx.SyncedAt.ToLocalTime():HH:mm:ss}";
            }
            else
            {
                StoresStatusDot.Fill = WarnBrush;
                ScanStatsText.Text = "Codex · нет данных";
                ScanSubStatsText.Text = "—";
            }
            return;
        }

        if (selectedProvider == TokenProviderKind.Claude)
        {
            if (providerReports.TryGetValue(TokenProviderKind.Claude, out var cl))
            {
                bool anyOk = cl.IdeDirExists || cl.DbFilesChecked > 0;
                StoresStatusDot.Fill = anyOk ? GoodBrush : WarnBrush;
                ScanStatsText.Text = anyOk
                    ? $"Claude · {cl.DbFilesChecked} сесс. · {cl.DurationMs} мс"
                    : "Claude не найден";
                ScanSubStatsText.Text = $"Кэш: {cl.CacheHits}/{cl.DbFilesChecked} · {cl.SyncedAt.ToLocalTime():HH:mm:ss}";
            }
            else
            {
                StoresStatusDot.Fill = WarnBrush;
                ScanStatsText.Text = "Claude · нет данных";
                ScanSubStatsText.Text = "—";
            }
            return;
        }

        if (selectedProvider == TokenProviderKind.Pi)
        {
            if (providerReports.TryGetValue(TokenProviderKind.Pi, out var pi))
            {
                bool anyOk = pi.IdeDirExists || pi.CliDirExists || pi.DbFilesChecked > 0;
                StoresStatusDot.Fill = anyOk ? GoodBrush : WarnBrush;
                ScanStatsText.Text = anyOk
                    ? $"Pi · {pi.DbFilesChecked} сесс. · {pi.DurationMs} мс"
                    : "Pi не найден";
                ScanSubStatsText.Text = $"Кэш: {pi.CacheHits}/{pi.DbFilesChecked} · {pi.SyncedAt.ToLocalTime():HH:mm:ss}";
            }
            else
            {
                StoresStatusDot.Fill = WarnBrush;
                ScanStatsText.Text = "Pi · нет данных";
                ScanSubStatsText.Text = "—";
            }
            return;
        }

        var foundProviders = new List<string>(4);
        if (providerReports.TryGetValue(TokenProviderKind.Antigravity, out var agAll)
            && (agAll.IdeDirExists || agAll.CliDirExists || agAll.T3DirExists))
            foundProviders.Add("AG");
        if (providerReports.TryGetValue(TokenProviderKind.Codex, out var cxAll)
            && (cxAll.IdeDirExists || cxAll.CliDirExists || cxAll.DbFilesChecked > 0))
            foundProviders.Add("Codex");
        if (providerReports.TryGetValue(TokenProviderKind.Claude, out var clAll)
            && (clAll.IdeDirExists || clAll.DbFilesChecked > 0))
            foundProviders.Add("Claude");
        if (providerReports.TryGetValue(TokenProviderKind.Pi, out var piAll)
            && (piAll.IdeDirExists || piAll.CliDirExists || piAll.DbFilesChecked > 0))
            foundProviders.Add("Pi");

        bool anyFound = foundProviders.Count > 0;
        StoresStatusDot.Fill = anyFound ? GoodBrush : WarnBrush;
        ScanStatsText.Text = anyFound
            ? $"{string.Join("+", foundProviders)} · {report.DbFilesChecked} ист. · {report.DurationMs} мс"
            : "Нет данных";
        ScanSubStatsText.Text = $"Кэш: {report.CacheHits}/{report.DbFilesChecked} · {report.SyncedAt.ToLocalTime():HH:mm:ss}";
    }

    private void UpdateFilterDrawerBadge(TokenDashboardFilter f)
    {
        int count = 0;
        if (f.Surface.HasValue) count++;
        if (!string.IsNullOrWhiteSpace(f.ModelDisplayName)) count++;
        if (!string.IsNullOrWhiteSpace(f.WorkspaceKey)) count++;

        if (count > 0)
        {
            FilterCountText.Text = count.ToString(CultureInfo.InvariantCulture);
            FilterCountBadge.Visibility = Visibility.Visible;
        }
        else
        {
            FilterCountBadge.Visibility = Visibility.Collapsed;
        }
    }

    private void BindKpiCards(TokenDashboardSnapshot snap)
    {
        bool isAllMulti = IsAllMultiProviderMode();
        var provsByTok = snap.Providers;
        var provsByCost = provsByTok.Count > 1
            ? provsByTok.OrderByDescending(p => p.CostUsd).ThenByDescending(p => p.TotalTokens).ToList()
            : provsByTok;

        HeroTotalCompactText.Text = TokenPricing.FormatCompactTokens(snap.TotalTokens);
        if (isAllMulti && provsByTok.Count > 1 && snap.TotalTokens > 0)
        {
            KpiTokensSubText.Text =
                $"{TokenPricing.FormatGroupedInt(snap.MatchingSessionCount)} сесс. · {FormatCompactProviderShares(provsByTok, byCost: false)}";
            PopulateProviderMicroBar(
                KpiTokensProviderBarGrid,
                provsByTok.Select(p => (p.Provider, (double)p.TotalTokens)).ToList(),
                gapPx: 1.5,
                minSegmentPx: 3.0);
            KpiTokensProviderBar.Visibility = Visibility.Visible;
            string? avgNote = snap.ActiveDaysCount > 0
                ? $"~{TokenPricing.FormatCompactTokens(snap.AvgTokensPerActiveDay)}/акт. дн. · {TokenPricing.FormatGroupedInt(snap.TotalTurnCount)} ходов"
                : $"{TokenPricing.FormatGroupedInt(snap.TotalTurnCount)} ходов";
            KpiTokensCardBorder.ToolTip = BuildKpiProviderTooltip("Токены по провайдерам", provsByTok, byCost: false, avgNote);
        }
        else
        {
            KpiTokensSubText.Text = snap.ActiveDaysCount > 0
                ? $"{TokenPricing.FormatGroupedInt(snap.MatchingSessionCount)} сессий · ~{TokenPricing.FormatCompactTokens(snap.AvgTokensPerActiveDay)}/дн."
                : $"{TokenPricing.FormatGroupedInt(snap.MatchingSessionCount)} сесс. · {TokenPricing.FormatGroupedInt(snap.TotalTurnCount)} ход.";
            KpiTokensProviderBar.Visibility = Visibility.Collapsed;
            KpiTokensCardBorder.ToolTip = null;
        }

        CardCacheHitValueText.Text = TokenPricing.FormatPercent(snap.CacheHitPercent);
        CardCacheHitValueText.Foreground = snap.CacheHitPercent >= 70.0
            ? GoodBrush
            : snap.CacheHitPercent >= 35.0
                ? TextPrimaryBrush
                : TextSubtleBrush;
        long cachePromptDenom = snap.CacheReadTokens + snap.InputTokens + snap.CacheWriteTokens;
        KpiCacheSubText.Text = cachePromptDenom <= 0
            ? "нет данных кэша"
            : snap.CacheWriteTokens > 0
                ? $"R {TokenPricing.FormatCompactTokens(snap.CacheReadTokens)} · W {TokenPricing.FormatCompactTokens(snap.CacheWriteTokens)}"
                : $"{TokenPricing.FormatCompactTokens(snap.CacheReadTokens)} из {TokenPricing.FormatCompactTokens(cachePromptDenom)} промпта";
        KpiCacheCardBorder.ToolTip = isAllMulti && provsByTok.Count > 1 && cachePromptDenom > 0
            ? BuildKpiCacheTooltip(provsByTok)
            : null;

        bool hasGlobalSpeed = snap.AvgTokensPerSecond > 0;
        KpiSpeedValueText.Text = hasGlobalSpeed ? FormatSpeedCompact(snap.AvgTokensPerSecond) : "—";
        KpiSpeedValueText.Foreground = hasGlobalSpeed ? GetSpeedBrush(snap.AvgTokensPerSecond) : TextDimBrush;
        var timedProviders = provsByTok.Where(p => p.HasSpeedData).ToList();
        if (isAllMulti && hasGlobalSpeed && provsByTok.Count > 1 && timedProviders.Count == 1)
        {
            var onlyTimed = timedProviders[0];
            KpiSpeedSubText.Text = snap.AvgTtftSeconds > 0
                ? $"TTFT {FormatTtftCompact(snap.AvgTtftSeconds)} · только {GetProviderShortCode(onlyTimed.Provider)}"
                : $"E2E · только {GetProviderShortCode(onlyTimed.Provider)}";
            KpiSpeedProviderFill.Background = GetProviderAccentBrush(onlyTimed.Provider);
            KpiSpeedProviderBar.Visibility = Visibility.Visible;
            KpiSpeedCardBorder.ToolTip = snap.AvgTtftSeconds > 0
                ? $"Тайминг генерации доступен только у {onlyTimed.DisplayName}\nE2E: {FormatSpeedCompact(snap.AvgE2ETokensPerSecond)} · TTFT: {FormatTtftCompact(snap.AvgTtftSeconds)}"
                : $"Тайминг генерации доступен только у {onlyTimed.DisplayName}\nE2E: {FormatSpeedCompact(snap.AvgE2ETokensPerSecond)}";
        }
        else
        {
            KpiSpeedSubText.Text = hasGlobalSpeed
                ? (snap.AvgTtftSeconds > 0
                    ? $"TTFT {FormatTtftCompact(snap.AvgTtftSeconds)} · E2E {FormatSpeedCompact(snap.AvgE2ETokensPerSecond)}"
                    : "E2E по времени ответа")
                : "нет данных тайминга";
            KpiSpeedProviderBar.Visibility = Visibility.Collapsed;
            KpiSpeedCardBorder.ToolTip = null;
        }

        KpiCostText.Text = TokenPricing.FormatApproxUsd(snap.TotalCostUsd);
        if (isAllMulti && provsByCost.Count > 1 && snap.TotalCostUsd > 0)
        {
            KpiCacheSavingsText.Text = FormatCompactProviderShares(provsByCost, byCost: true);
            KpiCacheSavingsText.Foreground = TextSubtleBrush;
            PopulateProviderMicroBar(
                KpiCostProviderBarGrid,
                provsByCost.Select(p => (p.Provider, p.CostUsd)).ToList(),
                gapPx: 1.5,
                minSegmentPx: 3.0);
            KpiCostProviderBar.Visibility = Visibility.Visible;
            string? savingsNote = snap.CacheSavingsUsd >= 0.005
                ? $"Экономия кэша: {TokenPricing.FormatApproxUsd(snap.CacheSavingsUsd)}"
                : null;
            KpiCostCardBorder.ToolTip = BuildKpiProviderTooltip("Эквивалент API по провайдерам", provsByCost, byCost: true, savingsNote);
        }
        else if (snap.CacheSavingsUsd >= 0.005)
        {
            KpiCacheSavingsText.Text = $"экономия кэша {TokenPricing.FormatApproxUsd(snap.CacheSavingsUsd)}";
            KpiCacheSavingsText.Foreground = GoodBrush;
            KpiCostProviderBar.Visibility = Visibility.Collapsed;
            KpiCostCardBorder.ToolTip = null;
        }
        else
        {
            KpiCacheSavingsText.Text = selectedProvider == TokenProviderKind.Pi
                ? (snap.TotalCostUsd <= 0.0005 && snap.TotalTokens > 0
                    ? "локальные модели ($0)"
                    : "факт / каталог Pi")
                : "по тарифам API";
            KpiCacheSavingsText.Foreground = TextDimBrush;
            KpiCostProviderBar.Visibility = Visibility.Collapsed;
            KpiCostCardBorder.ToolTip = null;
        }
    }

    private void BindTokenCompositionBar(TokenDashboardSnapshot snap)
    {
        long totalCache = snap.CacheReadTokens + snap.CacheWriteTokens;
        double denom = snap.TotalTokens > 0 ? snap.TotalTokens : 1.0;

        MixCacheValueText.Text = TokenPricing.FormatCompactTokens(totalCache);
        MixCachePctText.Text = TokenPricing.FormatPercent(totalCache * 100.0 / denom);

        MixInputValueText.Text = TokenPricing.FormatCompactTokens(snap.InputTokens);
        MixInputPctText.Text = TokenPricing.FormatPercent(snap.InputTokens * 100.0 / denom);

        MixOutputValueText.Text = TokenPricing.FormatCompactTokens(snap.OutputTokens);
        MixOutputPctText.Text = TokenPricing.FormatPercent(snap.OutputTokens * 100.0 / denom);

        MixThinkValueText.Text = TokenPricing.FormatCompactTokens(snap.ThinkingTokens);
        MixThinkPctText.Text = TokenPricing.FormatPercent(snap.ThinkingTokens * 100.0 / denom);

        if (snap.TotalTokens <= 0)
        {
            MixCacheCol.MinWidth = 0;
            MixInputCol.MinWidth = 0;
            MixOutputCol.MinWidth = 0;
            MixThinkCol.MinWidth = 0;

            MixCacheCol.Width = new GridLength(1, GridUnitType.Star);
            MixGap1Col.Width = new GridLength(0);
            MixInputCol.Width = new GridLength(0);
            MixGap2Col.Width = new GridLength(0);
            MixOutputCol.Width = new GridLength(0);
            MixGap3Col.Width = new GridLength(0);
            MixThinkCol.Width = new GridLength(0);
        }
        else
        {
            MixCacheCol.MinWidth = totalCache > 0 ? 4.0 : 0.0;
            MixInputCol.MinWidth = snap.InputTokens > 0 ? 4.0 : 0.0;
            MixOutputCol.MinWidth = snap.OutputTokens > 0 ? 4.0 : 0.0;
            MixThinkCol.MinWidth = snap.ThinkingTokens > 0 ? 4.0 : 0.0;

            MixCacheCol.Width = new GridLength(Math.Max(0, totalCache), GridUnitType.Star);
            MixInputCol.Width = new GridLength(Math.Max(0, snap.InputTokens), GridUnitType.Star);
            MixOutputCol.Width = new GridLength(Math.Max(0, snap.OutputTokens), GridUnitType.Star);
            MixThinkCol.Width = new GridLength(Math.Max(0, snap.ThinkingTokens), GridUnitType.Star);

            MixGap1Col.Width = new GridLength(totalCache > 0 && (snap.InputTokens > 0 || snap.OutputTokens > 0 || snap.ThinkingTokens > 0) ? 2 : 0);
            MixGap2Col.Width = new GridLength(snap.InputTokens > 0 && (snap.OutputTokens > 0 || snap.ThinkingTokens > 0) ? 2 : 0);
            MixGap3Col.Width = new GridLength(snap.OutputTokens > 0 && snap.ThinkingTokens > 0 ? 2 : 0);
        }

        bool showProviders = IsAllMultiProviderMode() && mixShowProvidersInAll && snap.Providers.Count > 0;
        if (showProviders)
        {
            PopulateProviderMicroBar(
                MixProvidersBarGrid,
                snap.Providers.Select(p => (p.Provider, (double)p.TotalTokens)).ToList(),
                gapPx: 2.0,
                minSegmentPx: 4.0);

            MixProvidersLegendPanel.Children.Clear();
            var btnStyle = (Style)FindResource("MixLegendBtnStyle");
            foreach (var p in snap.Providers)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(new Ellipse
                {
                    Width = 7,
                    Height = 7,
                    Fill = GetProviderAccentBrush(p.Provider),
                    Margin = new Thickness(0, 0, 7, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                row.Children.Add(new TextBlock
                {
                    Text = p.DisplayName,
                    FontSize = 12,
                    Foreground = TextSubtleBrush,
                    Margin = new Thickness(0, 0, 7, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                var tokTxt = new TextBlock
                {
                    Text = TokenPricing.FormatCompactTokens(p.TotalTokens),
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextPrimaryBrush,
                    Margin = new Thickness(0, 0, 5, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                tokTxt.SetValue(Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
                row.Children.Add(tokTxt);

                var pctCostTxt = new TextBlock
                {
                    Text = $"{TokenPricing.FormatPercent(p.SharePercent)} · {TokenPricing.FormatApproxUsd(p.CostUsd)}",
                    FontSize = 11.5,
                    Foreground = TextDimBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                pctCostTxt.SetValue(Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
                row.Children.Add(pctCostTxt);

                var btn = new Button
                {
                    Style = btnStyle,
                    Tag = p.Provider,
                    Content = row,
                    Margin = new Thickness(0, 0, 14, 0),
                    ToolTip = $"Перейти на вкладку {p.DisplayName} ({TokenPricing.FormatGroupedInt(p.SessionCount)} сесс. · кэш {TokenPricing.FormatPercent(p.CacheHitPercent)})",
                };
                btn.Click += MixProviderLegendItem_Click;
                MixProvidersLegendPanel.Children.Add(btn);
            }

            MixProvidersBarGrid.Visibility = Visibility.Visible;
            MixProvidersLegendPanel.Visibility = Visibility.Visible;
            MixBarRealGrid.Visibility = Visibility.Collapsed;
            MixTypesLegendGrid.Visibility = Visibility.Collapsed;
        }
        else
        {
            MixProvidersBarGrid.Visibility = Visibility.Collapsed;
            MixProvidersLegendPanel.Visibility = Visibility.Collapsed;
            MixBarRealGrid.Visibility = isInitialLoading ? Visibility.Hidden : Visibility.Visible;
            MixTypesLegendGrid.Visibility = Visibility.Visible;
        }
    }

    private void MixBarMode_Checked(object sender, RoutedEventArgs e)
    {
        if (!isUiReady || suppressModeEvents || MixModeProvidersRadio is null)
            return;

        mixShowProvidersInAll = MixModeProvidersRadio.IsChecked == true;
        if (currentSnapshot is not null)
            BindTokenCompositionBar(currentSnapshot);
        NotifyPreferencesChanged();
    }

    private void MixProviderLegendItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TokenProviderKind provider })
            SelectProvider(provider);
    }

    private void RenderActiveFilterChips(TokenDashboardFilter f)
    {
        ActiveFilterChipsPanel.Children.Clear();

        void AddChip(string text, Action onClear)
        {
            var btn = new Button
            {
                Style = (Style)FindResource("SmallBtnStyle"),
                Background = Freeze(Color.FromArgb(0x22, 0x6E, 0x8B, 0xFF)),
                BorderBrush = Freeze(Color.FromArgb(0x55, 0x6E, 0x8B, 0xFF)),
                Foreground = TextPrimaryBrush,
                Margin = new Thickness(0, 2, 8, 2),
                Padding = new Thickness(10, 2, 10, 2),
                Content = $"{text}  ×",
            };
            btn.Click += (_, _) => onClear();
            ActiveFilterChipsPanel.Children.Add(btn);
        }

        if (f.SpecificDayLocal.HasValue)
        {
            AddChip($"День: {f.SpecificDayLocal.Value:dd.MM.yyyy}", () =>
            {
                selectedSpecificDay = null;
                RebuildDashboard(resetPages: true);
            });
        }

        if (f.Surface.HasValue)
        {
            AddChip($"Источник: {TokenUsageAggregator.GetSurfaceLabel(f.Surface.Value, selectedProvider)}", () =>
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
                Padding = new Thickness(10, 2, 10, 2),
            };
            resetAll.Click += ClearAllFilters_Click;
            ActiveFilterChipsPanel.Children.Add(resetAll);
        }

        ActiveFilterChipsPanel.Visibility = ActiveFilterChipsPanel.Children.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ClearAllFilters_Click(object sender, RoutedEventArgs e)
    {
        suppressFilterEvents = true;
        selectedSpecificDay = null;
        SurfaceCombo.SelectedIndex = 0;
        ModelCombo.SelectedIndex = 0;
        WorkspaceCombo.SelectedIndex = 0;
        SearchBox.Text = string.Empty;
        suppressFilterEvents = false;
        RebuildDashboard(resetPages: true);
    }

    #endregion

    #region Detail Tabs (Sessions | Models | Workspaces)

    private void DetailTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!isUiReady || sender is not RadioButton { Tag: string tab })
            return;

        activeDetailTab = tab;
        ApplyDetailTabVisibility();
        NotifyPreferencesChanged();
    }

    private void ApplyDetailTabVisibility()
    {
        if (SessionsTabContent is null || ModelsTabContent is null || WorkspacesTabContent is null)
            return;

        bool isSessions = activeDetailTab == "Sessions";
        bool isModels = activeDetailTab == "Models";
        bool isWorkspaces = activeDetailTab == "Workspaces";

        SessionsTabContent.Visibility = isSessions ? Visibility.Visible : Visibility.Collapsed;
        ModelsTabContent.Visibility = isModels ? Visibility.Visible : Visibility.Collapsed;
        WorkspacesTabContent.Visibility = isWorkspaces ? Visibility.Visible : Visibility.Collapsed;

        SearchPlaceholderText.Text = activeDetailTab switch
        {
            "Models" => "Поиск модели или провайдера… (Ctrl+F)",
            "Workspaces" => "Поиск рабочей папки или пути… (Ctrl+F)",
            _ => "Поиск диалога, папки, модели… (Ctrl+F)",
        };

        if (isInitialLoading && skeletonPulseBrush is not null)
        {
            if (isModels && !modelsSkeletonBuilt)
            {
                InitModelsSkeleton();
                modelsSkeletonBuilt = true;
            }
            else if (isWorkspaces && !workspacesSkeletonBuilt)
            {
                InitWorkspacesSkeleton();
                workspacesSkeletonBuilt = true;
            }
        }

        EnsureActiveDetailTabBound();
    }

    private void EnsureActiveDetailTabBound()
    {
        if (currentSnapshot is null)
            return;

        if (activeDetailTab == "Models")
        {
            if (modelsTabDirty)
                BindModelsTable(currentSnapshot);
        }
        else if (activeDetailTab == "Workspaces")
        {
            if (workspacesTabDirty)
                BindWorkspacesTable(currentSnapshot);
        }
        else
        {
            if (sessionsTabDirty)
                BindSessionsTable(currentSnapshot);
        }
    }

    private void UpdateDetailTabHeaders(TokenDashboardSnapshot snap)
    {
        int sessCount = snap.Sessions.Count;
        SessionsTabRadio.Content = snap.TotalSessionsBeforeSearch != sessCount
            ? $"Сессии ({sessCount}/{snap.TotalSessionsBeforeSearch})"
            : $"Сессии ({sessCount})";

        string q = SearchBox.Text?.Trim() ?? string.Empty;
        int modelTotal = snap.Models.Count;
        int modelCount = string.IsNullOrEmpty(q) ? modelTotal : snap.Models.Count(m => MatchesModelSearch(m, q));
        ModelsTabRadio.Content = modelCount != modelTotal
            ? $"Модели ({modelCount}/{modelTotal})"
            : $"Модели ({modelCount})";

        int wsTotal = snap.Workspaces.Count;
        int wsCount = string.IsNullOrEmpty(q) ? wsTotal : snap.Workspaces.Count(w => MatchesWorkspaceSearch(w, q));
        WorkspacesTabRadio.Content = wsCount != wsTotal
            ? $"Папки ({wsCount}/{wsTotal})"
            : $"Папки ({wsCount})";
    }

    private bool CachedDirectoryExists(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        if (directoryExistsCache.TryGetValue(path, out bool exists))
            return exists;
        exists = Directory.Exists(path);
        directoryExistsCache[path] = exists;
        return exists;
    }

    private static bool MatchesModelSearch(ModelUsageRow m, string q) =>
        m.ModelDisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
        m.ProviderName.Contains(q, StringComparison.OrdinalIgnoreCase);

    private static bool MatchesWorkspaceSearch(WorkspaceUsageRow w, string q)
    {
        var (displayName, isWt) = TokenUsageAggregator.FormatWorkspaceDisplay(w.Name, w.FullPath);
        return w.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
            || displayName.Contains(q, StringComparison.OrdinalIgnoreCase)
            || w.FullPath.Contains(q, StringComparison.OrdinalIgnoreCase)
            || (isWt && "worktree".Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    #endregion

    #region Providers / Surfaces Compact List (under Heatmap)

    private void BindRightBreakdownCard(TokenDashboardSnapshot snap)
    {
        BindProvidersBreakdownTable(snap);
        BindSurfacesTable(snap);

        bool showProviders = IsAllMultiProviderMode() && rightBreakdownShowProvidersInAll;
        SurfacesCardHintText.Text = showProviders ? "Клик — вкладка" : "Клик — фильтр";

        if (!isInitialLoading)
        {
            ProvidersBreakdownItemsControl.Visibility = showProviders ? Visibility.Visible : Visibility.Collapsed;
            SurfacesItemsControl.Visibility = showProviders ? Visibility.Collapsed : Visibility.Visible;
        }

        int activeRowCount = showProviders
            ? ProvidersBreakdownItemsControl.Items.Count
            : SurfacesItemsControl.Items.Count;
        SurfacesEmptyText.Visibility = activeRowCount == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BindProvidersBreakdownTable(TokenDashboardSnapshot snap)
    {
        ProvidersBreakdownItemsControl.ItemsSource = snap.Providers.Select(p =>
        {
            string tooltip =
                $"{p.DisplayName}\n" +
                $"Токены: {TokenPricing.FormatCompactTokens(p.TotalTokens)} ({TokenPricing.FormatPercent(p.SharePercent)})\n" +
                $"Эквив. API: {TokenPricing.FormatApproxUsd(p.CostUsd)} ({TokenPricing.FormatPercent(p.CostSharePercent)})\n" +
                $"Сессии: {TokenPricing.FormatGroupedInt(p.SessionCount)} · Ходы: {TokenPricing.FormatGroupedInt(p.TurnCount)} · Кэш-хит: {TokenPricing.FormatPercent(p.CacheHitPercent)}";

            return new ProviderBreakdownRowVM(
                Provider: p.Provider,
                DotBrush: GetProviderAccentBrush(p.Provider),
                Label: p.DisplayName,
                SharePercentValue: Math.Clamp(p.SharePercent, 0.0, 100.0),
                Total: TokenPricing.FormatCompactTokens(p.TotalTokens),
                Cost: TokenPricing.FormatApproxUsd(p.CostUsd),
                ShareText: TokenPricing.FormatPercent(p.SharePercent),
                RowTooltip: tooltip);
        }).ToList();
    }

    private void BindSurfacesTable(TokenDashboardSnapshot snap)
    {
        var activeSurf = snap.AppliedFilter.Surface;
        var visibleRows = snap.Surfaces
            .Where(s => s.TotalTokens > 0 || s.SessionCount > 0 || activeSurf == s.Surface)
            .OrderByDescending(s => s.TotalTokens)
            .ThenByDescending(s => s.SessionCount)
            .ToList();

        SurfacesItemsControl.ItemsSource = visibleRows.Select(s =>
        {
            bool isSelected = activeSurf == s.Surface;
            var dotBrush = GetSurfaceDotBrush(s.Surface);
            return new SurfaceRowVM(
                RawSurface: s.Surface,
                RowBackground: isSelected ? SelectedRowBrush : TransparentRowBrush,
                RowAccentBrush: isSelected ? dotBrush : TransparentRowBrush,
                DotBrush: dotBrush,
                Label: s.Label,
                SharePercentValue: Math.Clamp(s.SharePercent, 0.0, 100.0),
                Total: TokenPricing.FormatCompactTokens(s.TotalTokens),
                ShareText: TokenPricing.FormatPercent(s.SharePercent));
        }).ToList();
    }

    private void RightBreakdownMode_Checked(object sender, RoutedEventArgs e)
    {
        if (!isUiReady || suppressModeEvents || RightBreakdownProvidersRadio is null)
            return;

        rightBreakdownShowProvidersInAll = RightBreakdownProvidersRadio.IsChecked == true;
        if (currentSnapshot is not null)
            BindRightBreakdownCard(currentSnapshot);
        NotifyPreferencesChanged();
    }

    private void ProviderBreakdownRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TokenProviderKind provider })
            SelectProvider(provider);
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

    #region Models Table (Sorting + Pagination + Cross-Filter)

    private void BindModelsTable(TokenDashboardSnapshot snap)
    {
        UpdateSortHeaderButtons(ModelsTabContent, modelsSortCol, modelsSortDesc, new Dictionary<string, string>
        {
            ["Name"] = "Модель",
            ["Turns"] = "Ходы",
            ["Input"] = "Входные",
            ["GenOut"] = "Out+Thk",
            ["CacheHit"] = "Кэш %",
            ["Speed"] = "tok/s",
            ["Ttft"] = "TTFT",
            ["Total"] = "Всего",
            ["Cost"] = "API $",
            ["Share"] = "Доля",
        });

        modelsTabDirty = false;
        string q = SearchBox.Text?.Trim() ?? string.Empty;
        IEnumerable<ModelUsageRow> filtered = string.IsNullOrEmpty(q)
            ? snap.Models
            : snap.Models.Where(m => MatchesModelSearch(m, q));

        IEnumerable<ModelUsageRow> sorted = modelsSortCol switch
        {
            "Name" => Order(filtered, x => x.ModelDisplayName, modelsSortDesc),
            "Turns" => Order(filtered, x => x.TurnCount, modelsSortDesc),
            "Input" => Order(filtered, x => x.InputTokens, modelsSortDesc),
            "GenOut" => Order(filtered, x => x.OutputTokens + x.ThinkingTokens, modelsSortDesc),
            "CacheHit" => Order(filtered, x => x.CacheHitPercent, modelsSortDesc),
            "Speed" => Order(filtered, x => x.TokensPerSecond, modelsSortDesc),
            "Ttft" => Order(filtered, x => x.AvgTtftSeconds, modelsSortDesc),
            "Cost" => Order(filtered, x => x.CostUsd, modelsSortDesc),
            "Share" => Order(filtered, x => x.SharePercent, modelsSortDesc),
            _ => Order(filtered, x => x.TotalTokens, modelsSortDesc),
        };

        var list = sorted.ToList();
        int totalBefore = snap.Models.Count;
        ModelsTabRadio.Content = list.Count != totalBefore
            ? $"Модели ({list.Count}/{totalBefore})"
            : $"Модели ({list.Count})";
        ModelsEmptyState.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var pageSlice = Paginate(
            list,
            ref modelsPageIndex,
            ModelsFooterBar,
            ModelsShownText,
            ModelsPagerControls,
            ModelsPageLabelText,
            ModelsPrevBtn,
            ModelsNextBtn);

        var activeModel = snap.AppliedFilter.ModelDisplayName;
        ModelsItemsControl.ItemsSource = pageSlice.Select(m =>
        {
            bool isSelected = string.Equals(activeModel, m.ModelDisplayName, StringComparison.OrdinalIgnoreCase);
            bool hasSpd = m.TokensPerSecond > 0;
            bool hasCacheDenom = (m.InputTokens + m.CacheTokens) > 0;
            var (iconData, iconFill, iconStroke, iconStrokeThickness) = ResolveModelBrandIcon(m.ModelDisplayName, m.ProviderName);
            string sub = $"{m.ProviderName} · {m.SessionCount} сесс.";
            return new ModelRowVM(
                RawKey: m.ModelDisplayName,
                RowBackground: isSelected ? SelectedRowBrush : TransparentRowBrush,
                RowAccentBrush: isSelected ? RowAccentActiveBrush : TransparentRowBrush,
                BrandIconData: iconData,
                BrandIconFill: iconFill,
                BrandIconStroke: iconStroke,
                BrandIconStrokeThickness: iconStrokeThickness,
                Name: m.ModelDisplayName,
                Subtitle: sub,
                Turns: TokenPricing.FormatGroupedInt(m.TurnCount),
                Input: TokenPricing.FormatCompactTokens(m.InputTokens),
                GenOut: TokenPricing.FormatCompactTokens(m.OutputTokens + m.ThinkingTokens),
                CacheHit: hasCacheDenom ? TokenPricing.FormatPercent(m.CacheHitPercent) : "—",
                CacheHitForeground: !hasCacheDenom
                    ? TextDimBrush
                    : m.CacheHitPercent >= 75.0
                        ? GoodBrush
                        : m.CacheHitPercent >= 40.0
                            ? TextPrimaryBrush
                            : TextSubtleBrush,
                Speed: hasSpd ? FormatSpeedCompact(m.TokensPerSecond) : "—",
                SpeedForeground: hasSpd ? GetSpeedBrush(m.TokensPerSecond) : TextDimBrush,
                Ttft: m.AvgTtftSeconds > 0 ? FormatTtftCompact(m.AvgTtftSeconds) : "—",
                Total: TokenPricing.FormatCompactTokens(m.TotalTokens),
                Cost: TokenPricing.FormatApproxUsd(m.CostUsd),
                SharePercentValue: Math.Clamp(m.SharePercent, 0.0, 100.0),
                ShareText: TokenPricing.FormatPercent(m.SharePercent));
        }).ToList();
    }

    private void ModelsSort_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string col } && currentSnapshot is not null)
        {
            ToggleSort(ref modelsSortCol, ref modelsSortDesc, col, defaultDesc: col is not ("Name" or "Ttft"));
            modelsPageIndex = 0;
            BindModelsTable(currentSnapshot);
            NotifyPreferencesChanged();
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

    #region Workspaces Table (Sorting + Pagination + Cross-Filter)

    private void BindWorkspacesTable(TokenDashboardSnapshot snap)
    {
        UpdateSortHeaderButtons(WorkspacesTabContent, workspacesSortCol, workspacesSortDesc, new Dictionary<string, string>
        {
            ["Name"] = "Рабочая папка",
            ["Sessions"] = "Сессии",
            ["Turns"] = "Ходы",
            ["Total"] = "Всего",
            ["CacheHit"] = "Кэш %",
            ["Cost"] = "API $",
            ["Share"] = "Доля",
        });

        workspacesTabDirty = false;
        string q = SearchBox.Text?.Trim() ?? string.Empty;
        IEnumerable<WorkspaceUsageRow> filtered = string.IsNullOrEmpty(q)
            ? snap.Workspaces
            : snap.Workspaces.Where(w => MatchesWorkspaceSearch(w, q));

        IEnumerable<WorkspaceUsageRow> sorted = workspacesSortCol switch
        {
            "Name" => Order(filtered, x => TokenUsageAggregator.FormatWorkspaceDisplay(x.Name, x.FullPath).DisplayName, workspacesSortDesc),
            "Sessions" => Order(filtered, x => x.SessionCount, workspacesSortDesc),
            "Turns" => Order(filtered, x => x.TurnCount, workspacesSortDesc),
            "CacheHit" => Order(filtered, x => x.CacheHitPercent, workspacesSortDesc),
            "Cost" => Order(filtered, x => x.CostUsd, workspacesSortDesc),
            "Share" => Order(filtered, x => x.SharePercent, workspacesSortDesc),
            _ => Order(filtered, x => x.TotalTokens, workspacesSortDesc),
        };

        var list = sorted.ToList();
        int totalBefore = snap.Workspaces.Count;
        WorkspacesTabRadio.Content = list.Count != totalBefore
            ? $"Папки ({list.Count}/{totalBefore})"
            : $"Папки ({list.Count})";
        WorkspacesEmptyState.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var pageSlice = Paginate(
            list,
            ref workspacesPageIndex,
            WorkspacesFooterBar,
            WorkspacesShownText,
            WorkspacesPagerControls,
            WorkspacesPageLabelText,
            WorkspacesPrevBtn,
            WorkspacesNextBtn);

        var activeWs = snap.AppliedFilter.WorkspaceKey;
        bool showStacked = IsAllMultiProviderMode();
        long maxWsTokens = snap.Workspaces.Count > 0 ? snap.Workspaces.Max(x => x.TotalTokens) : 0;
        var singleBarBrush = GetProviderAccentBrush(selectedProvider ?? TokenProviderKind.Antigravity);

        WorkspacesItemsControl.ItemsSource = pageSlice.Select(w =>
        {
            bool isSelected = string.Equals(activeWs, w.Key, StringComparison.OrdinalIgnoreCase);
            var (displayName, isWorktree) = TokenUsageAggregator.FormatWorkspaceDisplay(w.Name, w.FullPath);
            string rawPath = w.FullPath ?? string.Empty;
            string fullPathDisplay = string.IsNullOrWhiteSpace(rawPath) ? "—" : rawPath;
            bool folderExists = CachedDirectoryExists(rawPath);
            bool hasCacheDenom = (w.InputTokens + w.CacheTokens) > 0;

            var slices = showStacked
                ? TokenUsageAggregator.OrderProviderSlicesDescending(w.Providers, ChartMetricKind.TotalTokens)
                : Array.Empty<ProviderMetricSlice>();
            bool useStacked = showStacked && maxWsTokens > 0 && w.TotalTokens > 0 && slices.Count > 0;

            GridLength seg1W = new GridLength(0);
            Brush seg1B = TransparentRowBrush;
            GridLength gap1W = new GridLength(0);
            GridLength seg2W = new GridLength(0);
            Brush seg2B = TransparentRowBrush;
            GridLength gap2W = new GridLength(0);
            GridLength seg3W = new GridLength(0);
            Brush seg3B = TransparentRowBrush;
            GridLength gap3W = new GridLength(0);
            GridLength seg4W = new GridLength(0);
            Brush seg4B = TransparentRowBrush;
            GridLength emptyW = new GridLength(1, GridUnitType.Star);
            object? breakdownTooltip = null;

            if (useStacked)
            {
                double totalRatio = Math.Clamp(w.TotalTokens / (double)maxWsTokens, 0.04, 1.0);
                double sumSliceTok = Math.Max(1.0, slices.Take(4).Sum(s => (double)s.TotalTokens));

                if (slices.Count >= 1 && slices[0].TotalTokens > 0)
                {
                    seg1W = new GridLength(totalRatio * (slices[0].TotalTokens / sumSliceTok), GridUnitType.Star);
                    seg1B = GetProviderAccentBrush(slices[0].Provider);
                }
                if (slices.Count >= 2 && slices[1].TotalTokens > 0)
                {
                    gap1W = new GridLength(1.0);
                    seg2W = new GridLength(totalRatio * (slices[1].TotalTokens / sumSliceTok), GridUnitType.Star);
                    seg2B = GetProviderAccentBrush(slices[1].Provider);
                }
                if (slices.Count >= 3 && slices[2].TotalTokens > 0)
                {
                    gap2W = new GridLength(1.0);
                    seg3W = new GridLength(totalRatio * (slices[2].TotalTokens / sumSliceTok), GridUnitType.Star);
                    seg3B = GetProviderAccentBrush(slices[2].Provider);
                }
                if (slices.Count >= 4 && slices[3].TotalTokens > 0)
                {
                    gap3W = new GridLength(1.0);
                    seg4W = new GridLength(totalRatio * (slices[3].TotalTokens / sumSliceTok), GridUnitType.Star);
                    seg4B = GetProviderAccentBrush(slices[3].Provider);
                }
                double emptyRatio = Math.Max(0.0, 1.0 - totalRatio);
                emptyW = emptyRatio > 0.001 ? new GridLength(emptyRatio, GridUnitType.Star) : new GridLength(0);
                breakdownTooltip = BuildWorkspaceProviderTooltip(displayName, w.TotalTokens, w.CostUsd, slices);
            }

            return new WorkspaceRowVM(
                RawKey: w.Key,
                RowBackground: isSelected ? SelectedRowBrush : TransparentRowBrush,
                RowAccentBrush: isSelected ? RowAccentActiveBrush : TransparentRowBrush,
                Name: displayName,
                FullPath: fullPathDisplay,
                PathTooltip: fullPathDisplay.Length > 48 ? fullPathDisplay : null,
                WorktreeBadgeVisibility: isWorktree ? Visibility.Visible : Visibility.Collapsed,
                OpenFolderVisibility: folderExists ? Visibility.Visible : Visibility.Collapsed,
                Sessions: TokenPricing.FormatGroupedInt(w.SessionCount),
                Turns: TokenPricing.FormatGroupedInt(w.TurnCount),
                Total: TokenPricing.FormatCompactTokens(w.TotalTokens),
                CacheHit: hasCacheDenom ? TokenPricing.FormatPercent(w.CacheHitPercent) : "—",
                CacheHitForeground: !hasCacheDenom
                    ? TextDimBrush
                    : w.CacheHitPercent >= 75.0
                        ? GoodBrush
                        : w.CacheHitPercent >= 40.0
                            ? TextPrimaryBrush
                            : TextSubtleBrush,
                Cost: TokenPricing.FormatApproxUsd(w.CostUsd),
                SharePercentValue: Math.Clamp(w.SharePercent, 0.0, 100.0),
                ShareText: TokenPricing.FormatPercent(w.SharePercent),
                SingleBarBrush: singleBarBrush,
                SingleShareBarVisibility: useStacked ? Visibility.Collapsed : Visibility.Visible,
                StackedShareBarVisibility: useStacked ? Visibility.Visible : Visibility.Collapsed,
                Seg1Width: seg1W,
                Seg1Brush: seg1B,
                SegGap1Width: gap1W,
                Seg2Width: seg2W,
                Seg2Brush: seg2B,
                SegGap2Width: gap2W,
                Seg3Width: seg3W,
                Seg3Brush: seg3B,
                SegGap3Width: gap3W,
                Seg4Width: seg4W,
                Seg4Brush: seg4B,
                EmptyTrackWidth: emptyW,
                ProviderBreakdownTooltip: breakdownTooltip);
        }).ToList();
    }

    private void WorkspacesSort_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string col } && currentSnapshot is not null)
        {
            ToggleSort(ref workspacesSortCol, ref workspacesSortDesc, col, defaultDesc: col != "Name");
            workspacesPageIndex = 0;
            BindWorkspacesTable(currentSnapshot);
            NotifyPreferencesChanged();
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

    #region Sessions Table (9 Spacious Columns + Expandable Drill-Down)

    private void BindSessionsTable(TokenDashboardSnapshot snap)
    {
        sessionsTabDirty = false;
        UpdateSortHeaderButtons(SessionsTabContent, sessionsSortCol, sessionsSortDesc, new Dictionary<string, string>
        {
            ["Title"] = "Диалог",
            ["Surface"] = "Источник",
            ["Model"] = "Модель",
            ["Turns"] = "Ходы",
            ["Total"] = "Всего",
            ["CacheHit"] = "Кэш %",
            ["Speed"] = "tok/s",
            ["Cost"] = "API $",
            ["Updated"] = "Обновлено",
        });

        IEnumerable<SessionUsageRow> sorted = sessionsSortCol switch
        {
            "Title" => Order(snap.Sessions, x => x.Title, sessionsSortDesc),
            "Surface" => Order(snap.Sessions, x => x.SurfaceLabel, sessionsSortDesc),
            "Model" => Order(snap.Sessions, x => x.PrimaryModelLabel, sessionsSortDesc),
            "Turns" => Order(snap.Sessions, x => x.TurnCount, sessionsSortDesc),
            "Total" => Order(snap.Sessions, x => x.TotalTokens, sessionsSortDesc),
            "CacheHit" => Order(snap.Sessions, x => x.CacheHitPercent, sessionsSortDesc),
            "Speed" => Order(snap.Sessions, x => x.TokensPerSecond, sessionsSortDesc),
            "Cost" => Order(snap.Sessions, x => x.CostUsd, sessionsSortDesc),
            _ => Order(snap.Sessions, x => x.UpdatedAtMs, sessionsSortDesc),
        };

        var list = sorted.ToList();
        int totalCount = list.Count;
        SessionsTabRadio.Content = snap.TotalSessionsBeforeSearch != totalCount
            ? $"Сессии ({totalCount}/{snap.TotalSessionsBeforeSearch})"
            : $"Сессии ({totalCount})";
        SessionsEmptyState.Visibility = totalCount == 0 ? Visibility.Visible : Visibility.Collapsed;

        var pageSlice = Paginate(
            list,
            ref sessionsPageIndex,
            SessionsFooterBar,
            SessionsShownText,
            SessionsPagerControls,
            SessionsPageLabelText,
            SessionsPrevBtn,
            SessionsNextBtn);

        SessionsItemsControl.ItemsSource = pageSlice.Select(s =>
        {
            bool hasTokens = s.TurnCount > 0;
            bool isExpanded = string.Equals(expandedSessionId, s.ConversationId, StringComparison.OrdinalIgnoreCase);
            var wsDisplay = string.IsNullOrWhiteSpace(s.WorkspaceName) ? "—" : s.WorkspaceName;
            bool hasSpeed = s.TokensPerSecond > 0;
            var children = s.ChildSessions;
            bool hasChildren = children.Count > 0;

            SessionExpandedDetailVM? expandedDetail = null;
            if (isExpanded)
            {
                bool hasPath = !string.IsNullOrWhiteSpace(s.WorkspacePath);
                bool folderExists = CachedDirectoryExists(s.WorkspacePath);

                var metaParts = new List<string>
                {
                    $"Шагов: {s.StepCount}",
                    $"Кэш-хит: {TokenPricing.FormatPercent(s.CacheHitPercent)}",
                };
                if (hasSpeed)
                {
                    if (s.AvgTtftSeconds > 0)
                    {
                        metaParts.Add($"Стриминг: {FormatSpeedCompact(s.TokensPerSecond)} (E2E {FormatSpeedCompact(s.E2ETokensPerSecond)})");
                        metaParts.Add($"TTFT: {FormatTtftCompact(s.AvgTtftSeconds)}");
                    }
                    else
                    {
                        metaParts.Add($"Скорость (E2E): {FormatSpeedCompact(s.E2ETokensPerSecond)}");
                    }
                }
                if (selectedProvider is null)
                    metaParts.Add($"Провайдер: {TokenUsageProviderCatalog.GetDescriptor(s.Provider).DisplayName}");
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
                        TurnsText: TokenPricing.FormatGroupedInt(mb.TurnCount),
                        InputText: TokenPricing.FormatCompactTokens(mb.InputTokens),
                        ThinkingText: TokenPricing.FormatCompactTokens(mb.ThinkingTokens),
                        OutputText: TokenPricing.FormatCompactTokens(mb.OutputTokens),
                        CacheText: TokenPricing.FormatCompactTokens(mb.CacheTokens),
                        SpeedText: mbHasSpd ? FormatSpeedCompact(mb.TokensPerSecond) : "—",
                        TotalText: TokenPricing.FormatCompactTokens(mb.TotalTokens),
                        CostText: TokenPricing.FormatApproxUsd(mb.CostUsd),
                        ShareText: TokenPricing.FormatPercent(mb.SharePercent));
                }).ToList();

                var childVms = hasChildren
                    ? children.Select(ch =>
                    {
                        var subParts = new List<string> { $"#{ch.ShortId}" };
                        if (!string.IsNullOrWhiteSpace(ch.AgentName))
                            subParts.Add($"агент: {ch.AgentName}");
                        subParts.Add($"Кэш: {TokenPricing.FormatPercent(ch.CacheHitPercent)}");
                        if (ch.TokensPerSecond > 0)
                            subParts.Add(ch.AvgTtftSeconds > 0
                                ? $"{FormatSpeedCompact(ch.TokensPerSecond)} · TTFT {FormatTtftCompact(ch.AvgTtftSeconds)}"
                                : $"{FormatSpeedCompact(ch.TokensPerSecond)} (E2E)");
                        return new SessionChildDetailVM(
                            ConversationId: ch.ConversationId,
                            Title: ch.Title,
                            Subtitle: string.Join(" · ", subParts),
                            SurfaceLabel: ch.SurfaceLabel,
                            DotBrush: GetSurfaceDotBrush(ch.Surface),
                            ModelLabel: ch.PrimaryModelLabel,
                            TurnsText: $"{ch.TurnCount} ход.",
                            TotalText: TokenPricing.FormatCompactTokens(ch.TotalTokens),
                            CostText: TokenPricing.FormatApproxUsd(ch.CostUsd));
                    }).ToList()
                    : new List<SessionChildDetailVM>();

                string childHeader = hasChildren
                    ? $"Вложенные субагенты ({children.Count})   ·   Основной диалог: {TokenPricing.FormatCompactTokens(s.OwnTotalTokens)} ({s.OwnTurnCount} ход., {TokenPricing.FormatApproxUsd(s.OwnCostUsd)})"
                    : string.Empty;

                bool hasSessionTokens = s.TotalTokens > 0;
                GridLength mixCache = hasSessionTokens ? new GridLength(Math.Max(0, s.CacheTokens), GridUnitType.Star) : new GridLength(1, GridUnitType.Star);
                GridLength mixInput = hasSessionTokens ? new GridLength(Math.Max(0, s.InputTokens), GridUnitType.Star) : new GridLength(0);
                GridLength mixOutput = hasSessionTokens ? new GridLength(Math.Max(0, s.OutputTokens), GridUnitType.Star) : new GridLength(0);
                GridLength mixThink = hasSessionTokens ? new GridLength(Math.Max(0, s.ThinkingTokens), GridUnitType.Star) : new GridLength(0);

                expandedDetail = new SessionExpandedDetailVM(
                    ConversationId: s.ConversationId,
                    WorkspacePath: s.WorkspacePath,
                    DetailMetaLine1: string.Join("   ·   ", metaParts),
                    DetailMetaLine2: detailLine2,
                    MixCacheCol: mixCache,
                    MixInputCol: mixInput,
                    MixOutputCol: mixOutput,
                    MixThinkCol: mixThink,
                    DetailInputText: $"Входные: {TokenPricing.FormatCompactTokens(s.InputTokens)}",
                    DetailThinkingText: $"Размышления: {TokenPricing.FormatCompactTokens(s.ThinkingTokens)}",
                    DetailOutputText: $"Выходные: {TokenPricing.FormatCompactTokens(s.OutputTokens)}",
                    DetailCacheText: $"Кэш: {TokenPricing.FormatCompactTokens(s.CacheTokens)}",
                    WorkspaceActionsVisibility: hasPath ? Visibility.Visible : Visibility.Collapsed,
                    OpenFolderVisibility: folderExists ? Visibility.Visible : Visibility.Collapsed,
                    ModelBreakdownsHeaderVisibility: breakdownVms.Count > 0 ? Visibility.Visible : Visibility.Collapsed,
                    ModelBreakdowns: breakdownVms,
                    ChildrenSectionVisibility: hasChildren ? Visibility.Visible : Visibility.Collapsed,
                    ChildrenHeaderText: childHeader,
                    ChildDetails: childVms);
            }

            bool showProviderBadge = selectedProvider is null;
            var (badgeBg, badgeBorder, badgeFg, badgeText) = GetProviderBadgeStyle(s.Provider);

            return new SessionRowVM(
                ConversationId: s.ConversationId,
                RowBackground: isExpanded ? SelectedRowBrush : TransparentRowBrush,
                RowAccentBrush: isExpanded ? RowAccentActiveBrush : TransparentRowBrush,
                ChevronPath: isExpanded ? ChevronDownGeom : ChevronRightGeom,
                ProviderBadgeVisibility: showProviderBadge ? Visibility.Visible : Visibility.Collapsed,
                ProviderBadgeText: badgeText,
                ProviderBadgeBg: badgeBg,
                ProviderBadgeBorder: badgeBorder,
                ProviderBadgeFg: badgeFg,
                ProviderBadgeTooltip: showProviderBadge
                    ? TokenUsageProviderCatalog.GetDescriptor(s.Provider).DisplayName
                    : null,
                Title: s.Title,
                Subtitle: $"{wsDisplay} · #{s.ShortId}",
                ChildBadgeVisibility: hasChildren ? Visibility.Visible : Visibility.Collapsed,
                ChildBadgeText: hasChildren ? $"+{children.Count}" : string.Empty,
                ChildBadgeTooltip: hasChildren
                    ? $"Включает {children.Count} субагентов (основной диалог: {TokenPricing.FormatCompactTokens(s.OwnTotalTokens)})"
                    : null,
                SurfaceLabel: s.SurfaceLabel,
                SurfaceDotBrush: GetSurfaceDotBrush(s.Surface),
                ModelLabel: s.PrimaryModelLabel,
                ModelForeground: hasTokens ? TextPrimaryBrush : TextDimBrush,
                ModelTooltip: s.ModelBreakdowns.Count > 1 ? s.ModelsTooltip : null,
                Turns: TokenPricing.FormatGroupedInt(s.TurnCount),
                Total: TokenPricing.FormatCompactTokens(s.TotalTokens),
                CacheHit: hasTokens ? TokenPricing.FormatPercent(s.CacheHitPercent) : "—",
                CacheHitForeground: !hasTokens
                    ? TextDimBrush
                    : s.CacheHitPercent >= 75.0
                        ? GoodBrush
                        : s.CacheHitPercent >= 40.0
                            ? TextPrimaryBrush
                            : TextSubtleBrush,
                Speed: hasSpeed ? FormatSpeedCompact(s.TokensPerSecond) : "—",
                SpeedForeground: hasSpeed ? GetSpeedBrush(s.TokensPerSecond) : TextDimBrush,
                Cost: TokenPricing.FormatApproxUsd(s.CostUsd),
                UpdatedText: FormatRelativeUpdatedAt(s.UpdatedAtMs),
                UpdatedTooltip: FormatUpdatedAt(s.UpdatedAtMs),
                ExpandedDetail: expandedDetail);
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
            NotifyPreferencesChanged();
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
        e.Handled = true;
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

    #region Trend Chart (Line + Token Stack + Provider Stack)

    private static bool IsSummableChartMetric(ChartMetricKind metric) =>
        metric is not (ChartMetricKind.TokensPerSecond or ChartMetricKind.AvgTtftSeconds);

    private bool ShouldUseProviderStackedArea(ChartDisplayMode effectiveMode, ChartMetricKind activeMetric) =>
        effectiveMode == ChartDisplayMode.Line &&
        IsAllMultiProviderMode() &&
        IsSummableChartMetric(activeMetric) &&
        currentSnapshot is not null &&
        currentSnapshot.Providers.Count > 0;

    private ChartDisplayMode GetEffectiveChartMode()
    {
        if (chartMode == ChartDisplayMode.ProviderStack)
        {
            if (!IsAllMultiProviderMode() || !IsSummableChartMetric(selectedChartMetric))
                return ChartDisplayMode.Line;
        }
        return chartMode;
    }

    private Color GetChartHeadlineColor(ChartMetricKind activeMetric)
    {
        if (selectedProvider.HasValue && activeMetric == ChartMetricKind.TotalTokens)
            return GetProviderAccentColor(selectedProvider.Value);
        return GetMetricColor(activeMetric);
    }

    private void RenderChart()
    {
        TrendChartCanvas.Children.Clear();
        TrendOverlayCanvas.Children.Clear();
        chartPixelPoints.Clear();
        stackedAreaLayers.Clear();

        if (currentSnapshot is null)
            return;

        var effectiveMode = GetEffectiveChartMode();
        var activeMetric = effectiveMode == ChartDisplayMode.TokenStack ? ChartMetricKind.TotalTokens : selectedChartMetric;
        bool useStackedArea = ShouldUseProviderStackedArea(effectiveMode, activeMetric);
        bool showProviderLegend = effectiveMode == ChartDisplayMode.ProviderStack || useStackedArea;

        MetricCombo.Visibility = effectiveMode == ChartDisplayMode.TokenStack ? Visibility.Collapsed : Visibility.Visible;
        StackLegendPanel.Visibility = effectiveMode == ChartDisplayMode.TokenStack ? Visibility.Visible : Visibility.Collapsed;
        ProviderStackLegendPanel.Visibility = showProviderLegend ? Visibility.Visible : Visibility.Collapsed;

        var pts = currentSnapshot.ChartPoints;
        var strokeColor = GetChartHeadlineColor(activeMetric);
        var strokeBrush = Freeze(strokeColor);

        ChartHeadlineValueText.Foreground = strokeBrush;
        ChartHeadlineValueText.Text = FormatChartHeadline(currentSnapshot, activeMetric);

        if (showProviderLegend)
            PopulateProviderStackLegend(currentSnapshot, activeMetric);

        double w = TrendChartCanvas.ActualWidth;
        double h = TrendChartCanvas.ActualHeight;
        if (w < 80 || h < 60 || pts.Count == 0)
            return;

        const double padLeft = 54;
        const double padRight = 18;
        const double padTop = 24;
        const double padBottom = 26;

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

        double yCeiling = ComputeNiceChartCeiling(maxVal, activeMetric);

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
                StrokeDashArray = g == 0 ? null : new DoubleCollection { 3, 4 },
            });

            double labelVal = maxVal > 0 ? yCeiling * frac : 0;
            var yLbl = new TextBlock
            {
                Text = FormatMetricAxisValue(labelVal, activeMetric),
                FontSize = 11,
                Foreground = AxisLabelBrush,
            };
            yLbl.SetValue(Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
            yLbl.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(yLbl, Math.Max(0, padLeft - yLbl.DesiredSize.Width - 8));
            Canvas.SetTop(yLbl, y - yLbl.DesiredSize.Height / 2);
            TrendChartCanvas.Children.Add(yLbl);
        }

        if (effectiveMode == ChartDisplayMode.TokenStack)
        {
            double slotW = plotW / pts.Count;
            double barW = Math.Clamp(slotW * 0.64, 3.0, 26.0);

            var cacheGroup = new GeometryGroup();
            var inputGroup = new GeometryGroup();
            var outputGroup = new GeometryGroup();
            var thinkGroup = new GeometryGroup();

            for (int i = 0; i < pts.Count; i++)
            {
                double cx = padLeft + (i + 0.5) * slotW;
                double totV = pts[i].TotalTokens;
                double topY = baselineY - (totV / yCeiling) * plotH;
                chartPixelPoints.Add(new Point(cx, Math.Clamp(topY, padTop, baselineY)));

                if (totV <= 0)
                    continue;

                double curBottom = baselineY;
                AddStackSegmentGeometry(cacheGroup, cx, barW, pts[i].CacheTokens, yCeiling, plotH, ref curBottom);
                AddStackSegmentGeometry(inputGroup, cx, barW, pts[i].InputTokens, yCeiling, plotH, ref curBottom);
                AddStackSegmentGeometry(outputGroup, cx, barW, pts[i].OutputTokens, yCeiling, plotH, ref curBottom);
                AddStackSegmentGeometry(thinkGroup, cx, barW, pts[i].ThinkingTokens, yCeiling, plotH, ref curBottom);
            }

            AddBatchedGeometryPath(TrendChartCanvas, cacheGroup, StackCacheBrush);
            AddBatchedGeometryPath(TrendChartCanvas, inputGroup, StackInputBrush);
            AddBatchedGeometryPath(TrendChartCanvas, outputGroup, StackOutputBrush);
            AddBatchedGeometryPath(TrendChartCanvas, thinkGroup, StackThinkBrush);
        }
        else if (effectiveMode == ChartDisplayMode.ProviderStack)
        {
            double slotW = plotW / pts.Count;
            double barW = Math.Clamp(slotW * 0.64, 3.0, 26.0);

            var stackOrder = BuildProviderStackOrder(currentSnapshot, activeMetric);
            var provGroups = new Dictionary<TokenProviderKind, GeometryGroup>(stackOrder.Count);
            foreach (var pk in stackOrder)
                provGroups[pk] = new GeometryGroup();

            for (int i = 0; i < pts.Count; i++)
            {
                double cx = padLeft + (i + 0.5) * slotW;
                double totV = pts[i].GetMetricValue(activeMetric);
                double topY = baselineY - (totV / yCeiling) * plotH;
                chartPixelPoints.Add(new Point(cx, Math.Clamp(topY, padTop, baselineY)));

                if (totV <= 0 || pts[i].Providers.Count == 0)
                    continue;

                double curBottom = baselineY;
                foreach (var pk in stackOrder)
                {
                    double sliceVal = GetSliceMetricValue(pts[i], pk, activeMetric);
                    if (sliceVal > 0)
                        AddStackSegmentGeometry(provGroups[pk], cx, barW, sliceVal, yCeiling, plotH, ref curBottom);
                }
            }

            foreach (var pk in stackOrder)
                AddBatchedGeometryPath(TrendChartCanvas, provGroups[pk], GetProviderAccentBrush(pk));
        }
        else
        {
            var activeLayers = useStackedArea
                ? BuildProviderStackOrder(currentSnapshot, activeMetric)
                    .Where(pk => currentSnapshot.Providers.Any(p => p.Provider == pk && GetProviderRowMetricValue(p, activeMetric) > 0))
                    .ToList()
                : null;

            if (activeLayers is { Count: > 0 })
            {
                int layerCount = activeLayers.Count;
                for (int k = 0; k < layerCount; k++)
                    stackedAreaLayers.Add((activeLayers[k], new List<Point>(pts.Count), new List<double>(pts.Count)));

                for (int i = 0; i < pts.Count; i++)
                {
                    double x = pts.Count == 1
                        ? padLeft + plotW / 2
                        : padLeft + (i / (double)(pts.Count - 1)) * plotW;

                    double runningVal = 0.0;
                    for (int k = 0; k < layerCount; k++)
                    {
                        double sliceVal = GetSliceMetricValue(pts[i], activeLayers[k], activeMetric);
                        runningVal += sliceVal;
                        double y = Math.Clamp(baselineY - (runningVal / yCeiling) * plotH, padTop, baselineY);
                        stackedAreaLayers[k].CumulativePoints.Add(new Point(x, y));
                        stackedAreaLayers[k].SliceValues.Add(sliceVal);
                    }

                    double totV = pts[i].GetMetricValue(activeMetric);
                    double totY = Math.Clamp(baselineY - (Math.Max(totV, runningVal) / yCeiling) * plotH, padTop, baselineY);
                    chartPixelPoints.Add(new Point(x, totY));
                }

                double[][] layerHeightsPx = new double[layerCount][];
                for (int k = 0; k < layerCount; k++)
                {
                    layerHeightsPx[k] = new double[pts.Count];
                    for (int i = 0; i < pts.Count; i++)
                        layerHeightsPx[k][i] = yCeiling > 0 ? (stackedAreaLayers[k].SliceValues[i] / yCeiling) * plotH : 0.0;
                }

                if (pts.Count >= 2)
                {
                    var ctrlByLayer = new List<(Point C1, Point C2)[]>(layerCount);
                    for (int k = 0; k < layerCount; k++)
                    {
                        var layerPts = stackedAreaLayers[k].CumulativePoints;
                        var slopes = ComputeMonotoneSlopes(layerPts);
                        var segs = new (Point C1, Point C2)[pts.Count - 1];
                        for (int i = 0; i < pts.Count - 1; i++)
                        {
                            double dx = (layerPts[i + 1].X - layerPts[i].X) / 3.0;
                            double c1y = Math.Clamp(layerPts[i].Y + slopes[i] * dx, padTop, baselineY);
                            double c2y = Math.Clamp(layerPts[i + 1].Y - slopes[i + 1] * dx, padTop, baselineY);
                            if (k > 0)
                            {
                                var lowerSeg = ctrlByLayer[k - 1][i];
                                c1y = Math.Min(c1y, lowerSeg.C1.Y);
                                c2y = Math.Min(c2y, lowerSeg.C2.Y);
                            }
                            segs[i] = (new Point(layerPts[i].X + dx, c1y), new Point(layerPts[i + 1].X - dx, c2y));
                        }
                        ctrlByLayer.Add(segs);
                    }

                    for (int k = 0; k < layerCount; k++)
                    {
                        var provColor = GetProviderAccentColor(stackedAreaLayers[k].Provider);
                        var areaGeom = BuildMonotoneBandGeometry(
                            stackedAreaLayers[k].CumulativePoints,
                            ctrlByLayer[k],
                            k > 0 ? stackedAreaLayers[k - 1].CumulativePoints : null,
                            k > 0 ? ctrlByLayer[k - 1] : null,
                            baselineY);

                        var bandBrush = new LinearGradientBrush(
                            Color.FromArgb(0x64, provColor.R, provColor.G, provColor.B),
                            Color.FromArgb(k == 0 ? (byte)0x10 : (byte)0x22, provColor.R, provColor.G, provColor.B),
                            new Point(0, 0),
                            new Point(0, 1));
                        bandBrush.Freeze();

                        TrendChartCanvas.Children.Add(new System.Windows.Shapes.Path
                        {
                            Data = areaGeom,
                            Fill = bandBrush,
                        });
                    }

                    int segCount = pts.Count - 1;
                    var topVisibleBySeg = new int[segCount];
                    var segHeightsBuf = new double[layerCount];
                    var segSlicesBuf = new double[layerCount];
                    for (int i = 0; i < segCount; i++)
                    {
                        for (int k = 0; k < layerCount; k++)
                        {
                            segHeightsBuf[k] = Math.Max(layerHeightsPx[k][i], layerHeightsPx[k][i + 1]);
                            segSlicesBuf[k] = stackedAreaLayers[k].SliceValues[i] + stackedAreaLayers[k].SliceValues[i + 1];
                        }
                        topVisibleBySeg[i] = ResolveVisibleTopLayerIndex(segHeightsBuf, segSlicesBuf);
                    }

                    var activeSegs = new bool[segCount];
                    for (int k = 0; k < layerCount; k++)
                    {
                        var layer = stackedAreaLayers[k];
                        for (int i = 0; i < segCount; i++)
                        {
                            bool hasSlice = layer.SliceValues[i] > 0 || layer.SliceValues[i + 1] > 0;
                            double maxSegH = Math.Max(layerHeightsPx[k][i], layerHeightsPx[k][i + 1]);
                            activeSegs[i] = hasSlice && (maxSegH >= MinStackedStrokeHeightPx || topVisibleBySeg[i] == k);
                        }

                        var lineGeom = BuildMonotoneMaskedStrokeGeometry(layer.CumulativePoints, ctrlByLayer[k], activeSegs);
                        if (lineGeom.IsEmpty())
                            continue;

                        var provColor = GetProviderAccentColor(layer.Provider);
                        TrendChartCanvas.Children.Add(new System.Windows.Shapes.Path
                        {
                            Data = lineGeom,
                            Stroke = Freeze(Color.FromArgb(0xEE, provColor.R, provColor.G, provColor.B)),
                            StrokeThickness = 1.6,
                            StrokeLineJoin = PenLineJoin.Round,
                            StrokeStartLineCap = PenLineCap.Round,
                            StrokeEndLineCap = PenLineCap.Round,
                        });
                    }
                }

                bool showAllDots = chartPixelPoints.Count <= 16;
                var heightsAtBucket = new double[layerCount];
                var slicesAtBucket = new double[layerCount];
                for (int i = 0; i < chartPixelPoints.Count; i++)
                {
                    bool isPeak = i == peakIdx;
                    if (!showAllDots && !isPeak)
                        continue;
                    if (pts[i].GetMetricValue(activeMetric) <= 0 && chartPixelPoints.Count > 1)
                        continue;

                    for (int k = 0; k < layerCount; k++)
                    {
                        heightsAtBucket[k] = layerHeightsPx[k][i];
                        slicesAtBucket[k] = stackedAreaLayers[k].SliceValues[i];
                    }

                    int visibleTop = ResolveVisibleTopLayerIndex(heightsAtBucket, slicesAtBucket);
                    Brush dotBrush = visibleTop >= 0
                        ? GetProviderAccentBrush(stackedAreaLayers[visibleTop].Provider)
                        : strokeBrush;
                    Point dotPoint = chartPixelPoints[i];

                    var dot = new Ellipse
                    {
                        Width = isPeak ? 6.5 : 4.5,
                        Height = isPeak ? 6.5 : 4.5,
                        Fill = dotBrush,
                    };
                    Canvas.SetLeft(dot, dotPoint.X - dot.Width / 2);
                    Canvas.SetTop(dot, dotPoint.Y - dot.Height / 2);
                    TrendChartCanvas.Children.Add(dot);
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
                        Color.FromArgb(0x3E, strokeColor.R, strokeColor.G, strokeColor.B),
                        Color.FromArgb(0x02, strokeColor.R, strokeColor.G, strokeColor.B),
                        new Point(0, 0),
                        new Point(0, 1));
                    areaFill.Freeze();

                    TrendChartCanvas.Children.Add(new System.Windows.Shapes.Path { Data = areaGeom, Fill = areaFill });

                    var lineGeom = BuildMonotoneCurveGeometry(chartPixelPoints, closeArea: false, baselineY: baselineY);
                    TrendChartCanvas.Children.Add(new System.Windows.Shapes.Path
                    {
                        Data = lineGeom,
                        Stroke = strokeBrush,
                        StrokeThickness = 2.0,
                        StrokeLineJoin = PenLineJoin.Round,
                    });
                }

                bool showAllDots = chartPixelPoints.Count <= 16;
                for (int i = 0; i < chartPixelPoints.Count; i++)
                {
                    bool isPeak = i == peakIdx;
                    if (!showAllDots && !isPeak)
                        continue;
                    if (pts[i].GetMetricValue(activeMetric) <= 0 && chartPixelPoints.Count > 1)
                        continue;

                    var p = chartPixelPoints[i];
                    var dot = new Ellipse
                    {
                        Width = isPeak ? 6.5 : 4.5,
                        Height = isPeak ? 6.5 : 4.5,
                        Fill = strokeBrush,
                    };
                    Canvas.SetLeft(dot, p.X - dot.Width / 2);
                    Canvas.SetTop(dot, p.Y - dot.Height / 2);
                    TrendChartCanvas.Children.Add(dot);
                }
            }
        }

        if (peakIdx >= 0 && maxVal > 0 && peakIdx < chartPixelPoints.Count)
        {
            var pk = chartPixelPoints[peakIdx];
            var badge = new Border
            {
                Background = Freeze(Color.FromArgb(0xDD, 0x16, 0x1B, 0x26)),
                BorderBrush = Freeze(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)),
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
            double by = Math.Max(1, pk.Y - badge.DesiredSize.Height - 6);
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
            if (chartPixelPoints[last].X - chartPixelPoints[(pts.Count - 1) / step * step].X > 44)
                DrawXAxisTick(pts[last].AxisLabel, chartPixelPoints[last].X, baselineY + 6);
        }
    }

    private static double GetProviderRowMetricValue(ProviderUsageRow p, ChartMetricKind metric) => metric switch
    {
        ChartMetricKind.InputTokens => p.InputTokens,
        ChartMetricKind.ThinkingTokens => p.ThinkingTokens,
        ChartMetricKind.OutputTokens => p.OutputTokens,
        ChartMetricKind.CacheTokens => p.CacheTokens,
        ChartMetricKind.TurnCount => p.TurnCount,
        ChartMetricKind.CostUsd => p.CostUsd,
        _ => p.TotalTokens,
    };

    private static List<TokenProviderKind> BuildProviderStackOrder(TokenDashboardSnapshot snap, ChartMetricKind metric)
    {
        var list = snap.Providers
            .OrderByDescending(p => GetProviderRowMetricValue(p, metric))
            .ThenByDescending(p => p.TotalTokens)
            .ThenByDescending(p => p.CostUsd)
            .Select(p => p.Provider)
            .ToList();

        foreach (var fallback in new[] { TokenProviderKind.Antigravity, TokenProviderKind.Claude, TokenProviderKind.Codex, TokenProviderKind.Pi })
        {
            if (!list.Contains(fallback))
                list.Add(fallback);
        }
        return list;
    }

    private void PopulateProviderStackLegend(TokenDashboardSnapshot snap, ChartMetricKind metric)
    {
        ProviderStackLegendPanel.Children.Clear();
        var ordered = snap.Providers
            .OrderByDescending(p => GetProviderRowMetricValue(p, metric))
            .ThenByDescending(p => p.TotalTokens)
            .ThenByDescending(p => p.CostUsd)
            .ToList();

        double denom = ordered.Sum(p => GetProviderRowMetricValue(p, metric));
        if (denom <= 0)
            denom = 1.0;

        foreach (var p in ordered)
        {
            var item = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
            };
            item.Children.Add(new Ellipse
            {
                Width = 6.5,
                Height = 6.5,
                Fill = GetProviderAccentBrush(p.Provider),
                Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            double pct = (GetProviderRowMetricValue(p, metric) * 100.0) / denom;
            item.Children.Add(new TextBlock
            {
                Text = $"{p.DisplayName} ({Math.Round(pct):0}%)",
                FontSize = 11.5,
                Foreground = TextSubtleBrush,
                VerticalAlignment = VerticalAlignment.Center,
            });
            ProviderStackLegendPanel.Children.Add(item);
        }
    }

    private static void AddStackSegmentGeometry(
        GeometryGroup group,
        double centerX,
        double barWidth,
        double value,
        double yCeiling,
        double plotH,
        ref double curBottomY)
    {
        if (value <= 0 || yCeiling <= 0) return;
        double segH = Math.Max(1.2, (value / yCeiling) * plotH);
        double topY = Math.Max(24, curBottomY - segH);
        double actualH = Math.Max(0, curBottomY - topY);
        if (actualH <= 0) return;

        group.Children.Add(new RectangleGeometry(
            new Rect(centerX - barWidth / 2, topY, barWidth, actualH),
            2.0,
            2.0));
        curBottomY = topY;
    }

    private static void AddBatchedGeometryPath(Canvas canvas, GeometryGroup group, Brush fill)
    {
        if (group.Children.Count == 0)
            return;
        group.Freeze();
        canvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = group,
            Fill = fill,
        });
    }

    private void DrawXAxisTick(string text, double centerX, double topY)
    {
        var lbl = new TextBlock
        {
            Text = text,
            FontSize = 11,
            Foreground = AxisLabelBrush,
        };
        lbl.SetValue(Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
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
        var effectiveMode = GetEffectiveChartMode();
        var activeMetric = effectiveMode == ChartDisplayMode.TokenStack ? ChartMetricKind.TotalTokens : selectedChartMetric;
        var strokeColor = GetChartHeadlineColor(activeMetric);
        var strokeBrush = Freeze(strokeColor);

        double h = TrendChartCanvas.ActualHeight;
        double w = TrendChartCanvas.ActualWidth;

        TrendOverlayCanvas.Children.Add(new Line
        {
            X1 = pt.X,
            X2 = pt.X,
            Y1 = 18,
            Y2 = Math.Max(18, h - 26),
            Stroke = Freeze(Color.FromArgb(0x66, strokeColor.R, strokeColor.G, strokeColor.B)),
            StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection { 3, 3 },
        });

        var dotBg = Freeze(Color.FromRgb(0x12, 0x16, 0x1F));
        bool drewStackedRings = false;
        if (stackedAreaLayers.Count > 0)
        {
            int count = stackedAreaLayers.Count;
            var slicesAtHover = new double[count];
            var ysAtHover = new double[count];
            for (int k = 0; k < count; k++)
            {
                if (nearest < stackedAreaLayers[k].CumulativePoints.Count)
                {
                    slicesAtHover[k] = stackedAreaLayers[k].SliceValues[nearest];
                    ysAtHover[k] = stackedAreaLayers[k].CumulativePoints[nearest].Y;
                }
            }

            foreach (int k in SelectNonOverlappingHoverLayerIndices(slicesAtHover, ysAtHover))
            {
                var lp = stackedAreaLayers[k].CumulativePoints[nearest];
                var ring = new Ellipse
                {
                    Width = 8.0,
                    Height = 8.0,
                    Fill = dotBg,
                    Stroke = GetProviderAccentBrush(stackedAreaLayers[k].Provider),
                    StrokeThickness = 2.0,
                };
                Canvas.SetLeft(ring, lp.X - 4.0);
                Canvas.SetTop(ring, lp.Y - 4.0);
                TrendOverlayCanvas.Children.Add(ring);
                drewStackedRings = true;
            }
        }

        if (!drewStackedRings)
        {
            var ring = new Ellipse
            {
                Width = 8.5,
                Height = 8.5,
                Fill = dotBg,
                Stroke = strokeBrush,
                StrokeThickness = 2.0,
            };
            Canvas.SetLeft(ring, pt.X - 4.25);
            Canvas.SetTop(ring, pt.Y - 4.25);
            TrendOverlayCanvas.Children.Add(ring);
        }

        var tipBox = BuildChartTooltipCard(bucket, activeMetric, strokeBrush, showProviderBreakdown: IsAllMultiProviderMode());
        tipBox.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        double tx = pt.X + 14;
        if (tx + tipBox.DesiredSize.Width > w - 8)
            tx = Math.Max(8, pt.X - tipBox.DesiredSize.Width - 14);
        double ty = Math.Clamp(pt.Y - tipBox.DesiredSize.Height / 2, 6, Math.Max(6, h - tipBox.DesiredSize.Height - 26));

        Canvas.SetLeft(tipBox, Math.Round(tx));
        Canvas.SetTop(tipBox, Math.Round(ty));
        TrendOverlayCanvas.Children.Add(tipBox);
    }

    private static FrameworkElement BuildChartTooltipCard(
        ChartBucketPoint bucket,
        ChartMetricKind activeMetric,
        Brush accentBrush,
        bool showProviderBreakdown)
    {
        var content = new StackPanel { Margin = new Thickness(11, 8, 11, 9) };

        var header = new DockPanel();
        var turnsCost = new TextBlock
        {
            Text = $"{bucket.TurnCount} ход. · {TokenPricing.FormatApproxUsd(bucket.CostUsd)}",
            FontSize = 11,
            Foreground = TextSubtleBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0),
        };
        DockPanel.SetDock(turnsCost, Dock.Right);
        header.Children.Add(turnsCost);
        header.Children.Add(new TextBlock
        {
            Text = bucket.TooltipTitle,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        content.Children.Add(header);

        var (heroVal, heroUnit) = FormatChartTooltipHero(bucket, activeMetric);
        var heroRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 3, 0, 0),
        };
        heroRow.Children.Add(new TextBlock
        {
            Text = heroVal,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = accentBrush,
            VerticalAlignment = VerticalAlignment.Bottom,
        });
        if (!string.IsNullOrEmpty(heroUnit))
        {
            heroRow.Children.Add(new TextBlock
            {
                Text = heroUnit,
                FontSize = 11,
                Foreground = TextDimBrush,
                Margin = new Thickness(6, 0, 0, 2),
                VerticalAlignment = VerticalAlignment.Bottom,
            });
        }
        content.Children.Add(heroRow);

        var dividerBrush = Freeze(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));

        if (showProviderBreakdown && bucket.Providers.Count > 0)
        {
            var sortMetric = IsSummableChartMetric(activeMetric) ? activeMetric : ChartMetricKind.TotalTokens;
            var orderedProviders = TokenUsageAggregator.OrderProviderSlicesDescending(bucket.Providers, sortMetric)
                .Where(s => s.GetMetricValue(sortMetric) > 0 || s.TotalTokens > 0)
                .ToList();

            if (orderedProviders.Count > 0)
            {
                content.Children.Add(new Border
                {
                    Height = 1,
                    Background = dividerBrush,
                    Margin = new Thickness(0, 6, 0, 5),
                });

                double denom = orderedProviders.Sum(s => s.GetMetricValue(sortMetric));
                if (denom <= 0)
                    denom = 1.0;

                foreach (var slice in orderedProviders)
                {
                    double val = slice.GetMetricValue(sortMetric);
                    double pct = (val * 100.0) / denom;
                    string rightVal = sortMetric switch
                    {
                        ChartMetricKind.CostUsd =>
                            $"{TokenPricing.FormatApproxUsd(slice.CostUsd)} ({Math.Round(pct):0}%) · {TokenPricing.FormatCompactTokens(slice.TotalTokens)}",
                        ChartMetricKind.TurnCount =>
                            $"{TokenPricing.FormatGroupedInt(slice.TurnCount)} ({Math.Round(pct):0}%) · {TokenPricing.FormatApproxUsd(slice.CostUsd)}",
                        _ =>
                            $"{TokenPricing.FormatCompactTokens((long)Math.Round(val))} ({Math.Round(pct):0}%) · {TokenPricing.FormatApproxUsd(slice.CostUsd)}",
                    };
                    AddProviderTooltipRow(content, slice.Provider, rightVal);
                }
            }
        }

        content.Children.Add(new Border
        {
            Height = 1,
            Background = dividerBrush,
            Margin = new Thickness(0, 6, 0, 6),
        });

        var tokGrid = new Grid();
        tokGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tokGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        tokGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tokGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        tokGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3) });
        tokGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        AddTooltipMetricCell(tokGrid, 0, 0, StackCacheBrush, "Кэш", TokenPricing.FormatCompactTokens(bucket.CacheTokens));
        AddTooltipMetricCell(tokGrid, 0, 2, StackInputBrush, "In", TokenPricing.FormatCompactTokens(bucket.InputTokens));
        AddTooltipMetricCell(tokGrid, 2, 0, StackOutputBrush, "Out", TokenPricing.FormatCompactTokens(bucket.OutputTokens));
        AddTooltipMetricCell(tokGrid, 2, 2, StackThinkBrush, "Thk", TokenPricing.FormatCompactTokens(bucket.ThinkingTokens));
        content.Children.Add(tokGrid);

        if (bucket.TokensPerSecond > 0)
        {
            content.Children.Add(new Border
            {
                Height = 1,
                Background = dividerBrush,
                Margin = new Thickness(0, 6, 0, 6),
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

        return WrapTooltipCard(content, minWidth: showProviderBreakdown && bucket.Providers.Count > 0 ? 252 : 224, shadowBlur: 14);
    }

    private static Grid WrapTooltipCard(UIElement content, double minWidth, double shadowBlur)
    {
        var bgBrush = Freeze(Color.FromArgb(0xF4, 0x11, 0x15, 0x1F));
        var borderBrush = Freeze(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));

        var root = new Grid
        {
            MinWidth = minWidth,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
        };

        root.Children.Add(new Border
        {
            Background = bgBrush,
            CornerRadius = new CornerRadius(8),
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = shadowBlur,
                ShadowDepth = 3,
                Direction = 270,
                Opacity = 0.55,
            },
        });

        root.Children.Add(new Border
        {
            Background = bgBrush,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = content,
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
            FontSize = 11.5,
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
            Width = 6,
            Height = 6,
            Fill = dotBrush,
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        left.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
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
            FontSize = 10,
            Foreground = TextDimBrush,
            HorizontalAlignment = align,
        });
        sp.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 12,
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
        if (!isUiReady || suppressModeEvents || StackModeRadio is null || ProviderStackModeRadio is null)
            return;

        if (ProviderStackModeRadio.IsChecked == true)
            chartMode = ChartDisplayMode.ProviderStack;
        else if (StackModeRadio.IsChecked == true)
            chartMode = ChartDisplayMode.TokenStack;
        else
            chartMode = ChartDisplayMode.Line;

        if (IsAllMultiProviderMode())
            preferredAllChartMode = chartMode;
        else if (chartMode != ChartDisplayMode.ProviderStack)
            preferredSingleChartMode = chartMode;

        if (chartMode == ChartDisplayMode.ProviderStack && !IsSummableChartMetric(selectedChartMetric))
        {
            selectedChartMetric = ChartMetricKind.TotalTokens;
            suppressFilterEvents = true;
            MetricCombo.SelectedIndex = 0;
            suppressFilterEvents = false;
        }

        if (currentSnapshot is not null)
            RenderChart();
        NotifyPreferencesChanged();
    }

    private void MetricCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!isUiReady || suppressFilterEvents)
            return;

        if (MetricCombo.SelectedItem is MetricChoice mc)
        {
            selectedChartMetric = mc.Metric;
            if (chartMode == ChartDisplayMode.ProviderStack && !IsSummableChartMetric(mc.Metric))
            {
                suppressModeEvents = true;
                chartMode = ChartDisplayMode.Line;
                if (IsAllMultiProviderMode())
                    preferredAllChartMode = ChartDisplayMode.Line;
                LineModeRadio.IsChecked = true;
                suppressModeEvents = false;
            }
            if (currentSnapshot is not null)
                RenderChart();
            NotifyPreferencesChanged();
        }
    }

    private void MixLegendItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string metricName } ||
            !Enum.TryParse<ChartMetricKind>(metricName, out var metric))
        {
            return;
        }

        if (chartMode == ChartDisplayMode.TokenStack)
            LineModeRadio.IsChecked = true;

        if (MetricCombo.ItemsSource is IList<MetricChoice> choices)
        {
            for (int i = 0; i < choices.Count; i++)
            {
                if (choices[i].Metric == metric)
                {
                    MetricCombo.SelectedIndex = i;
                    break;
                }
            }
        }
    }

    #endregion

    #region 365-Day Activity Heatmap (Render + Hover + Day Click Cross-Filter)

    private HeatmapSummary GetDisplayHeatmap(TokenDashboardSnapshot snap) =>
        isHeatmapHalfYear
            ? TokenUsageAggregator.SliceHeatmap(snap.Heatmap, 26)
            : snap.Heatmap;

    private void UpdateHeatmapSubtitle(HeatmapSummary hm)
    {
        if (hm.PeakDateLocal.HasValue && hm.PeakDayTokens > 0)
        {
            HeatmapSubtitleText.Text =
                $"{hm.ActiveDaysCount} дн. · пик {hm.PeakDateLocal.Value:dd.MM} ({TokenPricing.FormatCompactTokens(hm.PeakDayTokens)})";
        }
        else
        {
            HeatmapSubtitleText.Text = "0 акт. дн.";
        }
    }

    internal void SetHeatmapHalfYear(bool halfYear)
    {
        isHeatmapHalfYear = halfYear;
        if (isUiReady)
        {
            if (halfYear && HeatmapHalfYearRadio.IsChecked != true)
                HeatmapHalfYearRadio.IsChecked = true;
            else if (!halfYear && HeatmapYearRadio.IsChecked != true)
                HeatmapYearRadio.IsChecked = true;

            if (currentSnapshot is not null)
                UpdateHeatmapSubtitle(GetDisplayHeatmap(currentSnapshot));
            if (isInitialLoading && currentSnapshot is null)
                RenderHeatmapSkeleton();
            else
                RenderHeatmap();
            NotifyPreferencesChanged();
        }
    }

    private void HeatmapSpan_Checked(object sender, RoutedEventArgs e)
    {
        if (!isUiReady || sender is not RadioButton rb)
            return;

        isHeatmapHalfYear = ReferenceEquals(rb, HeatmapHalfYearRadio);
        if (currentSnapshot is not null)
            UpdateHeatmapSubtitle(GetDisplayHeatmap(currentSnapshot));
        if (isInitialLoading && currentSnapshot is null)
            RenderHeatmapSkeleton();
        else
            RenderHeatmap();
        NotifyPreferencesChanged();
    }

    internal static (double CellSize, double Gap, double HostHeight) ComputeHeatmapLayout(double canvasWidth, int totalWeeks)
    {
        const double padLeft = 22.0;
        const double padTop = 18.0;
        double gap = totalWeeks <= 30 ? 3.2 : 2.2;
        double availW = Math.Max(40.0, canvasWidth - padLeft - 2.0);
        int cols = Math.Max(1, totalWeeks);
        double cellSize = Math.Clamp((availW - gap * (cols - 1)) / cols, 5.0, 20.0);
        double gridH = 7.0 * cellSize + 6.0 * gap;
        double hostHeight = Math.Max(92.0, Math.Ceiling(padTop + gridH + 4.0));
        return (cellSize, gap, hostHeight);
    }

    private void RenderHeatmap()
    {
        HeatmapCanvas.Children.Clear();
        HeatmapOverlayCanvas.Children.Clear();
        heatmapHitRects.Clear();

        if (currentSnapshot is null)
            return;

        var hm = GetDisplayHeatmap(currentSnapshot);
        double w = HeatmapCanvas.ActualWidth;
        if (w < 80 || hm.TotalWeeks <= 0)
            return;

        const double padLeft = 22.0;
        const double padTop = 18.0;
        var (cellSize, gap, desiredHostHeight) = ComputeHeatmapLayout(w, hm.TotalWeeks);
        if (double.IsNaN(HeatmapHostGrid.Height) || Math.Abs(HeatmapHostGrid.Height - desiredHostHeight) > 0.5)
            HeatmapHostGrid.Height = desiredHostHeight;

        double step = cellSize + gap;
        double gridH = 7.0 * cellSize + 6.0 * gap;
        double topOffset = padTop + Math.Max(0.0, (desiredHostHeight - padTop - 4.0 - gridH) / 2.0);
        double corner = Math.Clamp(cellSize * 0.22, 1.8, 3.6);

        var dayLabels = new (int Row, string Text)[] { (0, "Пн"), (2, "Ср"), (4, "Пт") };
        foreach (var (row, txt) in dayLabels)
        {
            var lbl = new TextBlock
            {
                Text = txt,
                FontSize = 10,
                Foreground = HeatmapLabelBrush,
            };
            lbl.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(lbl, 0);
            Canvas.SetTop(lbl, topOffset + row * step + (cellSize - lbl.DesiredSize.Height) / 2);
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
                        FontSize = 10,
                        Foreground = HeatmapLabelBrush,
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

        GeometryGroup? outOfRangeGroup = null;
        GeometryGroup? emptyGroup = null;
        var activeGroups = new Dictionary<(TokenProviderKind Provider, int Level), GeometryGroup>();
        bool isAllMulti = IsAllMultiProviderMode();
        var fallbackProvider = selectedProvider ?? TokenProviderKind.Antigravity;
        Rect? selectedRect = null;

        foreach (var cell in hm.Cells)
        {
            double x = padLeft + cell.WeekIndex * step;
            double y = topOffset + cell.DayOfWeekIndex * step;
            var rect = new Rect(x, y, cellSize, cellSize);
            var geom = new RectangleGeometry(rect, corner, corner);

            if (cell.IsOutOfRange)
            {
                outOfRangeGroup ??= new GeometryGroup();
                outOfRangeGroup.Children.Add(geom);
                continue;
            }

            int lvl = Math.Clamp(cell.IntensityLevel, 0, 4);
            if (lvl == 0)
            {
                emptyGroup ??= new GeometryGroup();
                emptyGroup.Children.Add(geom);
            }
            else
            {
                var cellProvider = isAllMulti
                    ? (cell.DominantProvider ?? fallbackProvider)
                    : fallbackProvider;
                var key = (cellProvider, lvl);
                if (!activeGroups.TryGetValue(key, out var grp))
                {
                    grp = new GeometryGroup();
                    activeGroups[key] = grp;
                }
                grp.Children.Add(geom);
            }

            if (selectedSpecificDay.HasValue && selectedSpecificDay.Value.Date == cell.DateLocal.Date)
                selectedRect = rect;

            heatmapHitRects.Add((rect, cell));
        }

        if (outOfRangeGroup is not null)
            AddBatchedGeometryPath(HeatmapCanvas, outOfRangeGroup, HeatmapOutOfRangeBrush);

        if (emptyGroup is not null)
            AddBatchedGeometryPath(HeatmapCanvas, emptyGroup, HeatmapFillBrushes[0]);

        foreach (var kv in activeGroups)
        {
            var palette = GetHeatmapPalette(kv.Key.Provider);
            AddBatchedGeometryPath(HeatmapCanvas, kv.Value, palette[kv.Key.Level]);
        }

        if (selectedRect is { } sel)
        {
            var selBox = new Border
            {
                Width = sel.Width,
                Height = sel.Height,
                CornerRadius = new CornerRadius(corner),
                BorderBrush = SelectedHeatmapStroke,
                BorderThickness = new Thickness(1.6),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(selBox, sel.X);
            Canvas.SetTop(selBox, sel.Y);
            HeatmapCanvas.Children.Add(selBox);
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
            CornerRadius = new CornerRadius(2.5),
            BorderBrush = TextPrimaryBrush,
            BorderThickness = new Thickness(1.2),
        };
        Canvas.SetLeft(highlight, rect.X - 1);
        Canvas.SetTop(highlight, rect.Y - 1);
        HeatmapOverlayCanvas.Children.Add(highlight);

        var tipBox = BuildHeatmapTooltipCard(
            hit,
            showProviderBreakdown: IsAllMultiProviderMode(),
            heroBrush: selectedProvider.HasValue ? GetProviderAccentBrush(selectedProvider.Value) : AccentTextBrush);
        tipBox.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        double w = HeatmapCanvas.ActualWidth;
        double tx = Math.Clamp(rect.X + rect.Width / 2 - tipBox.DesiredSize.Width / 2, 2, Math.Max(2, w - tipBox.DesiredSize.Width - 2));
        double ty = rect.Y - tipBox.DesiredSize.Height - 8;
        if (ty < -14)
            ty = rect.Bottom + 8;

        Canvas.SetLeft(tipBox, Math.Round(tx));
        Canvas.SetTop(tipBox, Math.Round(ty));
        HeatmapOverlayCanvas.Children.Add(tipBox);
    }

    private static FrameworkElement BuildHeatmapTooltipCard(
        HeatmapDayCell hit,
        bool showProviderBreakdown,
        Brush? heroBrush = null)
    {
        string dowName = RuDayNamesShort[(int)hit.DateLocal.DayOfWeek];
        string dateLabel = $"{hit.DateLocal:dd.MM.yyyy} ({dowName})";
        bool hasActivity = hit.TotalTokens > 0;
        var dividerBrush = Freeze(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));

        var content = new StackPanel { Margin = new Thickness(10, 7, 10, 8) };

        if (!hasActivity)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock
            {
                Text = dateLabel,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
            });
            row.Children.Add(new TextBlock
            {
                Text = "· Нет активности",
                FontSize = 11,
                Foreground = TextDimBrush,
                Margin = new Thickness(7, 0, 0, 0),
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
                FontSize = 11,
                Foreground = TextSubtleBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
            };
            DockPanel.SetDock(turnsCost, Dock.Right);
            header.Children.Add(turnsCost);
            header.Children.Add(new TextBlock
            {
                Text = dateLabel,
                FontSize = 11.5,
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
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = heroBrush ?? AccentTextBrush,
                VerticalAlignment = VerticalAlignment.Bottom,
            });
            heroRow.Children.Add(new TextBlock
            {
                Text = "токенов",
                FontSize = 11,
                Foreground = TextDimBrush,
                Margin = new Thickness(6, 0, 0, 2),
                VerticalAlignment = VerticalAlignment.Bottom,
            });
            content.Children.Add(heroRow);

            if (showProviderBreakdown && hit.Providers.Count > 0)
            {
                var ordered = TokenUsageAggregator.OrderProviderSlicesDescending(hit.Providers, ChartMetricKind.TotalTokens)
                    .Where(s => s.TotalTokens > 0)
                    .ToList();

                if (ordered.Count > 0)
                {
                    content.Children.Add(new Border
                    {
                        Height = 1,
                        Background = dividerBrush,
                        Margin = new Thickness(0, 5, 0, 5),
                    });

                    var barBorder = new Border
                    {
                        Height = 4,
                        CornerRadius = new CornerRadius(2),
                        ClipToBounds = true,
                        Background = Freeze(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF)),
                        Margin = new Thickness(0, 0, 0, 5),
                    };
                    var barGrid = new Grid();
                    PopulateProviderMicroBar(
                        barGrid,
                        ordered.Select(s => (s.Provider, (double)s.TotalTokens)).ToList(),
                        gapPx: 1.5,
                        minSegmentPx: 3.0);
                    barBorder.Child = barGrid;
                    content.Children.Add(barBorder);

                    double denom = Math.Max(1.0, ordered.Sum(s => (double)s.TotalTokens));
                    foreach (var slice in ordered)
                    {
                        double pct = (slice.TotalTokens * 100.0) / denom;
                        string rightText =
                            $"{TokenPricing.FormatCompactTokens(slice.TotalTokens)} ({Math.Round(pct):0}%) · {TokenPricing.FormatApproxUsd(slice.CostUsd)}";
                        AddProviderTooltipRow(content, slice.Provider, rightText);
                    }
                }
            }

            if (hit.TokensPerSecond > 0)
            {
                content.Children.Add(new Border
                {
                    Height = 1,
                    Background = dividerBrush,
                    Margin = new Thickness(0, 5, 0, 5),
                });

                var speedGrid = new Grid();
                speedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                speedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                AddTooltipStatColumn(speedGrid, 0, "Скорость", FormatSpeedCompact(hit.TokensPerSecond), FastSpeedBrush, HorizontalAlignment.Left);
                AddTooltipStatColumn(speedGrid, 1, "TTFT", FormatTtftCompact(hit.AvgTtftSeconds), Freeze(Color.FromRgb(0xF4, 0x72, 0xB6)), HorizontalAlignment.Right);
                content.Children.Add(speedGrid);
            }
        }

        return WrapTooltipCard(
            content,
            minWidth: hasActivity ? (showProviderBreakdown && hit.Providers.Count > 0 ? 236 : 196) : 178,
            shadowBlur: 12);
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

    private void HeatmapCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (isInitialLoading && currentSnapshot is null)
            RenderHeatmapSkeleton();
        else
            RenderHeatmap();
    }

    #endregion

    #region Skeleton Loading Placeholders

    private void SetInitialLoadingState(bool loading)
    {
        isInitialLoading = loading;
        var realTextVis = loading ? Visibility.Hidden : Visibility.Visible;
        var realCtrlVis = loading ? Visibility.Collapsed : Visibility.Visible;
        var skelVis = loading ? Visibility.Visible : Visibility.Collapsed;

        HeroTotalCompactText.Visibility = realTextVis;
        CardCacheHitValueText.Visibility = realTextVis;
        KpiSpeedValueText.Visibility = realTextVis;
        KpiCostText.Visibility = realTextVis;
        KpiTokensSubText.Visibility = realTextVis;
        KpiCacheSubText.Visibility = realTextVis;
        KpiSpeedSubText.Visibility = realTextVis;
        KpiCacheSavingsText.Visibility = realTextVis;

        KpiValueSkeleton1.Visibility = skelVis;
        KpiValueSkeleton2.Visibility = skelVis;
        KpiValueSkeleton3.Visibility = skelVis;
        KpiValueSkeleton4.Visibility = skelVis;
        KpiSubSkeleton1.Visibility = skelVis;
        KpiSubSkeleton2.Visibility = skelVis;
        KpiSubSkeleton3.Visibility = skelVis;
        KpiSubSkeleton4.Visibility = skelVis;

        if (loading)
        {
            KpiTokensProviderBar.Visibility = Visibility.Collapsed;
            KpiSpeedProviderBar.Visibility = Visibility.Collapsed;
            KpiCostProviderBar.Visibility = Visibility.Collapsed;
            MixProvidersBarGrid.Visibility = Visibility.Collapsed;
            MixProvidersLegendPanel.Visibility = Visibility.Collapsed;
            MixTypesLegendGrid.Visibility = Visibility.Visible;
            ProviderStackLegendPanel.Visibility = Visibility.Collapsed;
            QuotaCapacityCardBorder.Visibility = Visibility.Collapsed;
        }

        MixBarRealGrid.Visibility = realTextVis;
        MixBarSkeleton.Visibility = skelVis;
        MixCacheValuesPanel.Visibility = realTextVis;
        MixInputValuesPanel.Visibility = realTextVis;
        MixOutputValuesPanel.Visibility = realTextVis;
        MixThinkValuesPanel.Visibility = realTextVis;
        MixLegendSkeleton1.Visibility = skelVis;
        MixLegendSkeleton2.Visibility = skelVis;
        MixLegendSkeleton3.Visibility = skelVis;
        MixLegendSkeleton4.Visibility = skelVis;

        ChartHeadlineValueText.Visibility = realTextVis;
        ChartHeadlineSkeleton.Visibility = skelVis;
        ChartSkeletonGrid.Visibility = skelVis;

        HeatmapSubtitleText.Visibility = realTextVis;
        HeatmapSubtitleSkeleton.Visibility = skelVis;

        SurfacesSkeletonPanel.Visibility = skelVis;
        bool showProvBreakdown = !loading && IsAllMultiProviderMode() && rightBreakdownShowProvidersInAll;
        ProvidersBreakdownItemsControl.Visibility = showProvBreakdown ? Visibility.Visible : Visibility.Collapsed;
        SurfacesItemsControl.Visibility = !loading && !showProvBreakdown ? Visibility.Visible : Visibility.Collapsed;

        SessionsSkeletonPanel.Visibility = skelVis;
        SessionsItemsControl.Visibility = realCtrlVis;
        ModelsSkeletonPanel.Visibility = skelVis;
        ModelsItemsControl.Visibility = realCtrlVis;
        WorkspacesSkeletonPanel.Visibility = skelVis;
        WorkspacesItemsControl.Visibility = realCtrlVis;

        if (loading)
        {
            StartSkeletonAnimation();
            RenderHeatmapSkeleton();
        }
        else
        {
            StopSkeletonAnimation();
        }
    }

    private void StartSkeletonAnimation()
    {
        if (skeletonPulseBrush is null || skeletonPulseBrush.IsFrozen || isSkeletonAnimating)
            return;

        var anim = new ColorAnimation
        {
            From = Color.FromArgb(0x16, 0x94, 0xA3, 0xB8),
            To = Color.FromArgb(0x32, 0xB0, 0xC0, 0xD8),
            Duration = TimeSpan.FromMilliseconds(950),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Timeline.SetDesiredFrameRate(anim, 24);
        skeletonPulseBrush.BeginAnimation(SolidColorBrush.ColorProperty, anim);
        isSkeletonAnimating = true;
    }

    private void StopSkeletonAnimation()
    {
        if (skeletonPulseBrush is null || !isSkeletonAnimating)
            return;

        if (!skeletonPulseBrush.IsFrozen)
            skeletonPulseBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
        isSkeletonAnimating = false;
    }

    private void RenderHeatmapSkeleton()
    {
        HeatmapCanvas.Children.Clear();
        HeatmapOverlayCanvas.Children.Clear();
        heatmapHitRects.Clear();

        if (skeletonPulseBrush is null)
            return;

        int totalWeeks = isHeatmapHalfYear ? 26 : 53;
        double w = HeatmapCanvas.ActualWidth;
        if (w < 80)
            w = HeatmapHostGrid.ActualWidth;
        if (w < 80)
            return;

        const double padLeft = 22.0;
        const double padTop = 18.0;
        var (cellSize, gap, desiredHostHeight) = ComputeHeatmapLayout(w, totalWeeks);
        if (double.IsNaN(HeatmapHostGrid.Height) || Math.Abs(HeatmapHostGrid.Height - desiredHostHeight) > 0.5)
            HeatmapHostGrid.Height = desiredHostHeight;

        double step = cellSize + gap;
        double gridH = 7.0 * cellSize + 6.0 * gap;
        double topOffset = padTop + Math.Max(0.0, (desiredHostHeight - padTop - 4.0 - gridH) / 2.0);
        double corner = Math.Clamp(cellSize * 0.22, 1.8, 3.6);

        foreach (int row in new[] { 0, 2, 4 })
        {
            var pill = new Border
            {
                Width = 14,
                Height = 8,
                CornerRadius = new CornerRadius(2.5),
                Background = skeletonPulseBrush,
                Opacity = 0.65,
            };
            Canvas.SetLeft(pill, 0);
            Canvas.SetTop(pill, topOffset + row * step + (cellSize - 8) / 2.0);
            HeatmapCanvas.Children.Add(pill);
        }

        int monthPillCount = isHeatmapHalfYear ? 6 : 11;
        int monthStep = Math.Max(1, totalWeeks / monthPillCount);
        for (int wk = 0; wk < totalWeeks; wk += monthStep)
        {
            double x = padLeft + wk * step;
            if (x + 22 > w)
                break;
            var mPill = new Border
            {
                Width = 20,
                Height = 9,
                CornerRadius = new CornerRadius(3),
                Background = skeletonPulseBrush,
                Opacity = 0.65,
            };
            Canvas.SetLeft(mPill, x);
            Canvas.SetTop(mPill, 2);
            HeatmapCanvas.Children.Add(mPill);
        }

        var group = new GeometryGroup();
        for (int wk = 0; wk < totalWeeks; wk++)
        {
            double x = padLeft + wk * step;
            for (int row = 0; row < 7; row++)
            {
                double y = topOffset + row * step;
                group.Children.Add(new RectangleGeometry(new Rect(x, y, cellSize, cellSize), corner, corner));
            }
        }
        group.Freeze();

        HeatmapCanvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = group,
            Fill = skeletonPulseBrush,
        });
    }

    private void InitSkeletonPanels()
    {
        if (skeletonPulseBrush is null)
            return;

        InitSurfacesSkeleton();
        InitSessionsSkeleton();
    }

    private void InitSurfacesSkeleton()
    {
        SurfacesSkeletonPanel.Children.Clear();
        double[] labelWidths = { 64, 58, 56, 68 };
        for (int i = 0; i < labelWidths.Length; i++)
        {
            var grid = CreateColumnGrid(
                new GridLength(108),
                new GridLength(1, GridUnitType.Star),
                new GridLength(68),
                new GridLength(48));

            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(CreateSkeletonPill(7, 7, 3.5, 0.85, HorizontalAlignment.Left, new Thickness(0, 0, 8, 0)));
            left.Children.Add(CreateSkeletonPill(labelWidths[i], 12, 4, 0.9, HorizontalAlignment.Left));
            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            var bar = CreateSkeletonPill(double.NaN, 4, 2, 0.75, HorizontalAlignment.Stretch, new Thickness(6, 0, 10, 0));
            Grid.SetColumn(bar, 1);
            grid.Children.Add(bar);

            var total = CreateSkeletonPill(42, 12, 4, 0.9, HorizontalAlignment.Right);
            Grid.SetColumn(total, 2);
            grid.Children.Add(total);

            var share = CreateSkeletonPill(32, 11, 4, 0.72, HorizontalAlignment.Right);
            Grid.SetColumn(share, 3);
            grid.Children.Add(share);

            SurfacesSkeletonPanel.Children.Add(CreateSkeletonRowBorder(grid, new Thickness(6, 6, 6, 6)));
        }
    }

    private void InitSessionsSkeleton()
    {
        SessionsSkeletonPanel.Children.Clear();
        double[] titleWidths = { 210, 185, 232, 174, 220, 196, 240, 180, 205, 190, 225, 178 };
        double[] subWidths = { 142, 124, 158, 118, 150, 134, 162, 122, 146, 130, 152, 120 };
        double[] modelWidths = { 118, 104, 126, 98, 112, 120, 108, 116, 102, 122, 110, 106 };

        for (int i = 0; i < TablePageSize; i++)
        {
            var grid = CreateColumnGrid(
                new GridLength(2.5, GridUnitType.Star),
                new GridLength(96),
                new GridLength(1.45, GridUnitType.Star),
                new GridLength(58),
                new GridLength(86),
                new GridLength(72),
                new GridLength(76),
                new GridLength(82),
                new GridLength(102));

            var titleCol = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            var titleTop = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titleTop.Children.Add(CreateSkeletonPill(8, 8, 2, 0.65, HorizontalAlignment.Left, new Thickness(0, 0, 8, 0)));
            titleTop.Children.Add(CreateSkeletonPill(titleWidths[i], 13, 4, 0.95, HorizontalAlignment.Left));
            titleCol.Children.Add(titleTop);
            titleCol.Children.Add(CreateSkeletonPill(subWidths[i], 10, 3.5, 0.65, HorizontalAlignment.Left, new Thickness(16, 5, 0, 0)));
            Grid.SetColumn(titleCol, 0);
            grid.Children.Add(titleCol);

            var surf = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            surf.Children.Add(CreateSkeletonPill(6.5, 6.5, 3.25, 0.85, HorizontalAlignment.Left, new Thickness(0, 0, 6, 0)));
            surf.Children.Add(CreateSkeletonPill(58, 12, 4, 0.85, HorizontalAlignment.Left));
            Grid.SetColumn(surf, 1);
            grid.Children.Add(surf);

            AddGridSkeletonPill(grid, 2, modelWidths[i], 12, 0.85, HorizontalAlignment.Left);
            AddGridSkeletonPill(grid, 3, 28, 12, 0.78, HorizontalAlignment.Right);
            AddGridSkeletonPill(grid, 4, 52, 13, 0.95, HorizontalAlignment.Right);
            AddGridSkeletonPill(grid, 5, 42, 12, 0.85, HorizontalAlignment.Right);
            AddGridSkeletonPill(grid, 6, 48, 12, 0.85, HorizontalAlignment.Right);
            AddGridSkeletonPill(grid, 7, 48, 12, 0.78, HorizontalAlignment.Right);
            AddGridSkeletonPill(grid, 8, 46, 12, 0.72, HorizontalAlignment.Right);

            SessionsSkeletonPanel.Children.Add(CreateSkeletonRowBorder(grid, new Thickness(10, 9, 10, 9)));
        }

        SessionsSkeletonPanel.Children.Add(CreateSkeletonFooter());
    }

    private void InitModelsSkeleton()
    {
        ModelsSkeletonPanel.Children.Clear();
        double[] nameWidths = { 164, 152, 178, 146, 170, 140, 158, 148 };
        double[] subWidths = { 112, 106, 118, 98, 110, 102, 114, 96 };

        for (int i = 0; i < 8; i++)
        {
            var grid = CreateColumnGrid(
                new GridLength(2.2, GridUnitType.Star),
                new GridLength(64),
                new GridLength(84),
                new GridLength(86),
                new GridLength(74),
                new GridLength(78),
                new GridLength(70),
                new GridLength(90),
                new GridLength(84),
                new GridLength(114));

            var nameCol = CreateColumnGrid(new GridLength(1, GridUnitType.Auto), new GridLength(1, GridUnitType.Star));
            nameCol.Margin = new Thickness(0, 0, 10, 0);
            var icon = CreateSkeletonPill(16, 16, 8, 0.9, HorizontalAlignment.Left, new Thickness(0, 0, 10, 0));
            Grid.SetColumn(icon, 0);
            nameCol.Children.Add(icon);

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            textStack.Children.Add(CreateSkeletonPill(nameWidths[i], 13, 4, 0.95, HorizontalAlignment.Left));
            textStack.Children.Add(CreateSkeletonPill(subWidths[i], 10.5, 3.5, 0.65, HorizontalAlignment.Left, new Thickness(0, 4, 0, 0)));
            Grid.SetColumn(textStack, 1);
            nameCol.Children.Add(textStack);
            Grid.SetColumn(nameCol, 0);
            grid.Children.Add(nameCol);

            AddGridSkeletonPill(grid, 1, 34, 12, 0.78, HorizontalAlignment.Right);
            AddGridSkeletonPill(grid, 2, 48, 12, 0.85, HorizontalAlignment.Right);
            AddGridSkeletonPill(grid, 3, 46, 12, 0.85, HorizontalAlignment.Right);
            AddGridSkeletonPill(grid, 4, 42, 12, 0.85, HorizontalAlignment.Right);
            AddGridSkeletonPill(grid, 5, 48, 12, 0.85, HorizontalAlignment.Right);
            AddGridSkeletonPill(grid, 6, 36, 12, 0.78, HorizontalAlignment.Right);
            AddGridSkeletonPill(grid, 7, 54, 13, 0.95, HorizontalAlignment.Right);
            AddGridSkeletonPill(grid, 8, 48, 12, 0.78, HorizontalAlignment.Right);

            var shareGrid = CreateColumnGrid(new GridLength(1, GridUnitType.Star), new GridLength(46));
            shareGrid.Margin = new Thickness(10, 0, 0, 0);
            shareGrid.VerticalAlignment = VerticalAlignment.Center;
            var bar = CreateSkeletonPill(double.NaN, 5, 2.5, 0.78, HorizontalAlignment.Stretch, new Thickness(0, 0, 6, 0));
            Grid.SetColumn(bar, 0);
            shareGrid.Children.Add(bar);
            var pct = CreateSkeletonPill(34, 12, 4, 0.78, HorizontalAlignment.Right);
            Grid.SetColumn(pct, 1);
            shareGrid.Children.Add(pct);
            Grid.SetColumn(shareGrid, 9);
            grid.Children.Add(shareGrid);

            ModelsSkeletonPanel.Children.Add(CreateSkeletonRowBorder(grid, new Thickness(10, 9, 10, 9)));
        }

        ModelsSkeletonPanel.Children.Add(CreateSkeletonFooter());
    }

    private void InitWorkspacesSkeleton()
    {
        WorkspacesSkeletonPanel.Children.Clear();
        double[] nameWidths = { 138, 162, 124, 150, 132, 174, 142, 128 };
        double[] pathWidths = { 210, 245, 190, 228, 198, 252, 218, 194 };

        for (int i = 0; i < 8; i++)
        {
            var grid = CreateColumnGrid(
                new GridLength(2.8, GridUnitType.Star),
                new GridLength(68),
                new GridLength(68),
                new GridLength(94),
                new GridLength(82),
                new GridLength(88),
                new GridLength(140));

            var nameCol = CreateColumnGrid(new GridLength(1, GridUnitType.Auto), new GridLength(1, GridUnitType.Star));
            nameCol.Margin = new Thickness(0, 0, 10, 0);
            var folderIcon = CreateSkeletonPill(15, 13, 3, 0.8, HorizontalAlignment.Left, new Thickness(0, 0, 10, 0));
            Grid.SetColumn(folderIcon, 0);
            nameCol.Children.Add(folderIcon);

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            textStack.Children.Add(CreateSkeletonPill(nameWidths[i], 13, 4, 0.95, HorizontalAlignment.Left));
            textStack.Children.Add(CreateSkeletonPill(pathWidths[i], 10.5, 3.5, 0.65, HorizontalAlignment.Left, new Thickness(0, 4, 0, 0)));
            Grid.SetColumn(textStack, 1);
            nameCol.Children.Add(textStack);
            Grid.SetColumn(nameCol, 0);
            grid.Children.Add(nameCol);

            AddGridSkeletonPill(grid, 1, 28, 12, 0.78, HorizontalAlignment.Right);
            AddGridSkeletonPill(grid, 2, 36, 12, 0.78, HorizontalAlignment.Right);
            AddGridSkeletonPill(grid, 3, 54, 13, 0.95, HorizontalAlignment.Right);
            AddGridSkeletonPill(grid, 4, 42, 12, 0.85, HorizontalAlignment.Right);
            AddGridSkeletonPill(grid, 5, 48, 12, 0.78, HorizontalAlignment.Right);

            var shareGrid = CreateColumnGrid(new GridLength(1, GridUnitType.Star), new GridLength(46));
            shareGrid.Margin = new Thickness(10, 0, 0, 0);
            shareGrid.VerticalAlignment = VerticalAlignment.Center;
            var bar = CreateSkeletonPill(double.NaN, 5, 2.5, 0.78, HorizontalAlignment.Stretch, new Thickness(0, 0, 6, 0));
            Grid.SetColumn(bar, 0);
            shareGrid.Children.Add(bar);
            var pct = CreateSkeletonPill(34, 12, 4, 0.78, HorizontalAlignment.Right);
            Grid.SetColumn(pct, 1);
            shareGrid.Children.Add(pct);
            Grid.SetColumn(shareGrid, 6);
            grid.Children.Add(shareGrid);

            WorkspacesSkeletonPanel.Children.Add(CreateSkeletonRowBorder(grid, new Thickness(10, 9, 10, 9)));
        }

        WorkspacesSkeletonPanel.Children.Add(CreateSkeletonFooter());
    }

    private static Grid CreateColumnGrid(params GridLength[] widths)
    {
        var grid = new Grid();
        foreach (var w in widths)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        return grid;
    }

    private Border CreateSkeletonPill(
        double width,
        double height,
        double radius,
        double opacity,
        HorizontalAlignment hAlign,
        Thickness margin = default)
    {
        var pill = new Border
        {
            Height = height,
            CornerRadius = new CornerRadius(radius),
            Background = skeletonPulseBrush,
            Opacity = opacity,
            HorizontalAlignment = hAlign,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = margin,
        };
        if (!double.IsNaN(width))
            pill.Width = width;
        return pill;
    }

    private void AddGridSkeletonPill(
        Grid grid,
        int column,
        double width,
        double height,
        double opacity,
        HorizontalAlignment hAlign)
    {
        var pill = CreateSkeletonPill(width, height, 4, opacity, hAlign);
        Grid.SetColumn(pill, column);
        grid.Children.Add(pill);
    }

    private static Border CreateSkeletonRowBorder(UIElement child, Thickness padding) =>
        new()
        {
            BorderBrush = SkeletonDividerBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(6),
            Padding = padding,
            Child = child,
        };

    private Grid CreateSkeletonFooter()
    {
        var footer = new Grid { Margin = new Thickness(4, 10, 4, 0), Height = 26 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = CreateSkeletonPill(88, 12, 4, 0.7, HorizontalAlignment.Left);
        Grid.SetColumn(left, 0);
        footer.Children.Add(left);

        var center = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        center.Children.Add(CreateSkeletonPill(28, 24, 6, 0.65, HorizontalAlignment.Center));
        center.Children.Add(CreateSkeletonPill(36, 12, 4, 0.72, HorizontalAlignment.Center, new Thickness(10, 0, 10, 0)));
        center.Children.Add(CreateSkeletonPill(28, 24, 6, 0.65, HorizontalAlignment.Center));
        Grid.SetColumn(center, 1);
        footer.Children.Add(center);
        return footer;
    }

    #endregion

    #region Header & Filter Controls

    private void PeriodRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (!isUiReady || sender is not RadioButton { Tag: string tag })
            return;

        selectedPeriodDays = tag == "All"
            ? null
            : int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int days)
                ? days
                : 30;
        selectedSpecificDay = null;

        if (!suppressFilterEvents && currentScan is not null && IsActiveProviderAvailable())
            RebuildDashboard(resetPages: true);
        if (!suppressFilterEvents)
            NotifyPreferencesChanged();
    }

    private void GranularityRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (!isUiReady || sender is not RadioButton { Tag: string tag })
            return;

        selectedGranularity = tag == "ByHour" ? ChartGranularity.ByHour : ChartGranularity.ByDay;

        if (!suppressFilterEvents && currentScan is not null && IsActiveProviderAvailable())
            RebuildDashboard(resetPages: false);
        if (!suppressFilterEvents)
            NotifyPreferencesChanged();
    }

    private void FilterToggleBtn_Click(object sender, RoutedEventArgs e) =>
        SetFilterDrawerOpen(!isFilterDrawerOpen);

    private void MoreMenuBtn_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        wasMoreMenuOpenBeforeClick = MoreMenuPopup.IsOpen;

    private void MoreMenuBtn_Click(object sender, RoutedEventArgs e)
    {
        if (wasMoreMenuOpenBeforeClick)
        {
            wasMoreMenuOpenBeforeClick = false;
            MoreMenuPopup.IsOpen = false;
            return;
        }
        MoreMenuPopup.IsOpen = true;
    }

    private async void RefreshBtn_Click(object sender, RoutedEventArgs e)
    {
        bool shiftHeld = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
        await RunScanAsync(forceRescan: shiftHeld);
    }

    private async void RefreshMenuItem_Click(object sender, RoutedEventArgs e)
    {
        MoreMenuPopup.IsOpen = false;
        await RunScanAsync(forceRescan: false);
    }

    private async void RescanMenuItem_Click(object sender, RoutedEventArgs e)
    {
        MoreMenuPopup.IsOpen = false;
        await RunScanAsync(forceRescan: true);
    }

    private void FilterControl_Changed(object sender, RoutedEventArgs e)
    {
        if (!isUiReady || suppressFilterEvents || currentScan is null || !IsActiveProviderAvailable())
            return;

        RebuildDashboard(resetPages: true);
        NotifyPreferencesChanged();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool empty = string.IsNullOrEmpty(SearchBox.Text);
        SearchPlaceholderText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchBtn.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;

        if (!isUiReady || suppressFilterEvents || currentScan is null || !IsActiveProviderAvailable())
            return;

        RebuildDashboard(resetPages: true);
    }

    private void ClearSearchBtn_Click(object sender, RoutedEventArgs e) =>
        SearchBox.Text = string.Empty;

    #endregion

    #region Helpers (Dropdowns, Curve, Pagination, Sorting, Formatters)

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
        FrameworkElement footerBar,
        TextBlock shownText,
        FrameworkElement pagerControls,
        TextBlock pageLabel,
        Button prevBtn,
        Button nextBtn)
    {
        int total = allItems.Count;
        if (total <= 0)
        {
            pageIndex = 0;
            footerBar.Visibility = Visibility.Collapsed;
            return Array.Empty<T>();
        }

        int totalPages = (total + TablePageSize - 1) / TablePageSize;
        pageIndex = Math.Clamp(pageIndex, 0, totalPages - 1);

        int skip = pageIndex * TablePageSize;
        var slice = allItems.Skip(skip).Take(TablePageSize).ToList();

        int from = skip + 1;
        int to = skip + slice.Count;
        shownText.Text = $"{from}–{to} из {total}";
        footerBar.Visibility = Visibility.Visible;

        if (totalPages <= 1)
        {
            pagerControls.Visibility = Visibility.Collapsed;
        }
        else
        {
            pagerControls.Visibility = Visibility.Visible;
            pageLabel.Text = $"{pageIndex + 1} / {totalPages}";
            prevBtn.IsEnabled = pageIndex > 0;
            nextBtn.IsEnabled = pageIndex < totalPages - 1;
        }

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

    private static double GetSliceMetricValue(ChartBucketPoint bucket, TokenProviderKind provider, ChartMetricKind metric)
    {
        foreach (var sl in bucket.Providers)
        {
            if (sl.Provider == provider)
                return sl.GetMetricValue(metric);
        }
        return 0.0;
    }

    private static double[] ComputeMonotoneSlopes(IReadOnlyList<Point> pts)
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

        return slopes;
    }

    private static StreamGeometry BuildMonotoneCurveGeometry(IReadOnlyList<Point> pts, bool closeArea, double baselineY)
    {
        int n = pts.Count;
        var slopes = ComputeMonotoneSlopes(pts);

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
                var c1 = new Point(pts[i].X + dx, Math.Min(baselineY, pts[i].Y + slopes[i] * dx));
                var c2 = new Point(pts[i + 1].X - dx, Math.Min(baselineY, pts[i + 1].Y - slopes[i + 1] * dx));
                ctx.BezierTo(c1, c2, pts[i + 1], isStroked: !closeArea, isSmoothJoin: true);
            }

            if (closeArea)
                ctx.LineTo(new Point(pts[n - 1].X, baselineY), isStroked: false, isSmoothJoin: false);
        }

        geom.Freeze();
        return geom;
    }

    private static StreamGeometry BuildMonotoneBandGeometry(
        IReadOnlyList<Point> upperPts,
        IReadOnlyList<(Point C1, Point C2)> upperCtrl,
        IReadOnlyList<Point>? lowerPts,
        IReadOnlyList<(Point C1, Point C2)>? lowerCtrl,
        double baselineY)
    {
        int n = upperPts.Count;
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(upperPts[0], isFilled: true, isClosed: true);
            for (int i = 0; i < n - 1; i++)
                ctx.BezierTo(upperCtrl[i].C1, upperCtrl[i].C2, upperPts[i + 1], isStroked: false, isSmoothJoin: true);

            if (lowerPts is null || lowerCtrl is null)
            {
                ctx.LineTo(new Point(upperPts[n - 1].X, baselineY), isStroked: false, isSmoothJoin: false);
                ctx.LineTo(new Point(upperPts[0].X, baselineY), isStroked: false, isSmoothJoin: false);
            }
            else
            {
                ctx.LineTo(lowerPts[n - 1], isStroked: false, isSmoothJoin: false);
                for (int i = n - 2; i >= 0; i--)
                    ctx.BezierTo(lowerCtrl[i].C2, lowerCtrl[i].C1, lowerPts[i], isStroked: false, isSmoothJoin: true);
            }
        }

        geom.Freeze();
        return geom;
    }

    internal static int ResolveVisibleTopLayerIndex(
        IReadOnlyList<double> layerHeightsPx,
        IReadOnlyList<double> sliceValues,
        double minVisiblePx = MinStackedStrokeHeightPx)
    {
        for (int k = layerHeightsPx.Count - 1; k >= 0; k--)
        {
            if (sliceValues[k] > 0 && layerHeightsPx[k] >= minVisiblePx)
                return k;
        }

        int bestIdx = -1;
        double bestSlice = 0.0;
        for (int k = 0; k < sliceValues.Count; k++)
        {
            if (sliceValues[k] > bestSlice)
            {
                bestSlice = sliceValues[k];
                bestIdx = k;
            }
        }
        return bestIdx;
    }

    internal static List<int> SelectNonOverlappingHoverLayerIndices(
        IReadOnlyList<double> sliceValues,
        IReadOnlyList<double> layerYs,
        double minSeparationPx = MinHoverRingSeparationPx)
    {
        var candidates = new List<int>(sliceValues.Count);
        for (int k = 0; k < sliceValues.Count; k++)
        {
            if (sliceValues[k] > 0)
                candidates.Add(k);
        }

        candidates.Sort((a, b) =>
        {
            int cmp = sliceValues[b].CompareTo(sliceValues[a]);
            return cmp != 0 ? cmp : a.CompareTo(b);
        });

        var selected = new List<int>(candidates.Count);
        foreach (int k in candidates)
        {
            bool tooClose = false;
            foreach (int existing in selected)
            {
                if (Math.Abs(layerYs[k] - layerYs[existing]) < minSeparationPx)
                {
                    tooClose = true;
                    break;
                }
            }
            if (!tooClose)
                selected.Add(k);
        }

        selected.Sort();
        return selected;
    }

    private static StreamGeometry BuildMonotoneMaskedStrokeGeometry(
        IReadOnlyList<Point> pts,
        IReadOnlyList<(Point C1, Point C2)> ctrl,
        IReadOnlyList<bool> activeSegments)
    {
        int n = pts.Count;
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            bool inRun = false;
            for (int i = 0; i < n - 1; i++)
            {
                if (!activeSegments[i])
                {
                    inRun = false;
                    continue;
                }

                if (!inRun)
                {
                    ctx.BeginFigure(pts[i], isFilled: false, isClosed: false);
                    inRun = true;
                }

                ctx.BezierTo(ctrl[i].C1, ctrl[i].C2, pts[i + 1], isStroked: true, isSmoothJoin: true);
            }
        }

        geom.Freeze();
        return geom;
    }

    private static Color GetProviderAccentColor(TokenProviderKind provider) => provider switch
    {
        TokenProviderKind.Codex => ProviderCxColor,
        TokenProviderKind.Claude => ProviderClColor,
        TokenProviderKind.Pi => ProviderPiColor,
        _ => ProviderAgColor,
    };

    private static SolidColorBrush GetProviderAccentBrush(TokenProviderKind provider) => provider switch
    {
        TokenProviderKind.Codex => ProviderCxBrush,
        TokenProviderKind.Claude => ProviderClBrush,
        TokenProviderKind.Pi => ProviderPiBrush,
        _ => ProviderAgBrush,
    };

    private static string GetProviderShortCode(TokenProviderKind provider) => provider switch
    {
        TokenProviderKind.Codex => "CX",
        TokenProviderKind.Claude => "CL",
        TokenProviderKind.Pi => "PI",
        _ => "AG",
    };

    private static (Brush Bg, Brush Border, Brush Fg, string Code) GetProviderBadgeStyle(TokenProviderKind provider) => provider switch
    {
        TokenProviderKind.Codex => (ProviderCxBadgeBg, ProviderCxBadgeBorder, ProviderCxBadgeFg, "CX"),
        TokenProviderKind.Claude => (ProviderClBadgeBg, ProviderClBadgeBorder, ProviderClBadgeFg, "CL"),
        TokenProviderKind.Pi => (ProviderPiBadgeBg, ProviderPiBadgeBorder, ProviderPiBadgeFg, "PI"),
        _ => (ProviderAgBadgeBg, ProviderAgBadgeBorder, ProviderAgBadgeFg, "AG"),
    };

    private static SolidColorBrush[] GetHeatmapPalette(TokenProviderKind provider) => provider switch
    {
        TokenProviderKind.Codex => HeatmapCodexBrushes,
        TokenProviderKind.Claude => HeatmapClaudeBrushes,
        TokenProviderKind.Pi => HeatmapPiBrushes,
        _ => HeatmapFillBrushes,
    };

    private static string FormatCompactProviderShares(IReadOnlyList<ProviderUsageRow> orderedProviders, bool byCost)
    {
        var parts = new List<string>(orderedProviders.Count);
        foreach (var p in orderedProviders)
        {
            double pct = byCost ? p.CostSharePercent : p.SharePercent;
            if (pct < 0.05)
                continue;
            int rounded = (int)Math.Round(pct);
            string pctText = rounded == 0 ? "<1%" : $"{rounded}%";
            parts.Add($"{GetProviderShortCode(p.Provider)} {pctText}");
        }
        return string.Join(" · ", parts);
    }

    private static void PopulateProviderMicroBar(
        Grid targetGrid,
        IReadOnlyList<(TokenProviderKind Provider, double Value)> segments,
        double gapPx,
        double minSegmentPx)
    {
        targetGrid.Children.Clear();
        targetGrid.ColumnDefinitions.Clear();

        var active = segments.Where(s => s.Value > 0).ToList();
        if (active.Count == 0)
            return;

        int colIndex = 0;
        for (int i = 0; i < active.Count; i++)
        {
            if (i > 0 && gapPx > 0)
            {
                targetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gapPx) });
                colIndex++;
            }

            targetGrid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(active[i].Value, GridUnitType.Star),
                MinWidth = minSegmentPx,
            });
            var seg = new Border { Background = GetProviderAccentBrush(active[i].Provider) };
            Grid.SetColumn(seg, colIndex);
            targetGrid.Children.Add(seg);
            colIndex++;
        }
    }

    private static void AddProviderTooltipRow(StackPanel container, TokenProviderKind provider, string rightValue)
    {
        var dp = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
        var valTxt = new TextBlock
        {
            Text = rightValue,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };
        valTxt.SetValue(Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
        DockPanel.SetDock(valTxt, Dock.Right);
        dp.Children.Add(valTxt);

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = GetProviderAccentBrush(provider),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        left.Children.Add(new TextBlock
        {
            Text = TokenUsageProviderCatalog.GetDescriptor(provider).DisplayName,
            FontSize = 11.5,
            Foreground = TextSubtleBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        dp.Children.Add(left);
        container.Children.Add(dp);
    }

    private static StackPanel BuildKpiProviderTooltip(
        string title,
        IReadOnlyList<ProviderUsageRow> orderedProviders,
        bool byCost,
        string? footerNote)
    {
        var panel = new StackPanel { MinWidth = 220 };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            Margin = new Thickness(0, 0, 0, 4),
        });

        foreach (var p in orderedProviders)
        {
            string val = byCost
                ? $"{TokenPricing.FormatApproxUsd(p.CostUsd)} ({TokenPricing.FormatPercent(p.CostSharePercent)}) · {TokenPricing.FormatCompactTokens(p.TotalTokens)}"
                : $"{TokenPricing.FormatCompactTokens(p.TotalTokens)} ({TokenPricing.FormatPercent(p.SharePercent)}) · {TokenPricing.FormatApproxUsd(p.CostUsd)}";
            AddProviderTooltipRow(panel, p.Provider, val);
        }

        if (!string.IsNullOrWhiteSpace(footerNote))
        {
            panel.Children.Add(new Border
            {
                Height = 1,
                Background = Freeze(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
                Margin = new Thickness(0, 6, 0, 4),
            });
            panel.Children.Add(new TextBlock
            {
                Text = footerNote,
                FontSize = 11,
                Foreground = GoodBrush,
            });
        }

        return panel;
    }

    #region Antigravity Quota Capacity Card

    private void BindQuotaCapacityCard()
    {
        if (isInitialLoading
            || selectedProvider != TokenProviderKind.Antigravity
            || currentQuotaCapacity is not { HasQuotaHistory: true } cap)
        {
            QuotaCapacityCardBorder.Visibility = Visibility.Collapsed;
            return;
        }

        QuotaCapacityCardBorder.Visibility = Visibility.Visible;
        suppressQuotaCapEvents = true;
        try
        {
            BuildQuotaCapTierControls(cap);

            switch (cap.Confidence)
            {
                case QuotaCalibrationConfidence.High:
                    QuotaCapConfidenceText.Text = "Высокая точность";
                    QuotaCapConfidenceText.Foreground = GoodBrush;
                    QuotaCapConfidenceBadge.Background = Freeze(Color.FromArgb(0x20, 0x34, 0xD3, 0x99));
                    QuotaCapConfidenceBadge.BorderBrush = Freeze(Color.FromArgb(0x48, 0x34, 0xD3, 0x99));
                    break;
                case QuotaCalibrationConfidence.Medium:
                    QuotaCapConfidenceText.Text = "Средняя точность";
                    QuotaCapConfidenceText.Foreground = WarnBrush;
                    QuotaCapConfidenceBadge.Background = Freeze(Color.FromArgb(0x20, 0xFB, 0xBF, 0x24));
                    QuotaCapConfidenceBadge.BorderBrush = Freeze(Color.FromArgb(0x48, 0xFB, 0xBF, 0x24));
                    break;
                default:
                    QuotaCapConfidenceText.Text = "Мало данных";
                    QuotaCapConfidenceText.Foreground = TextSubtleBrush;
                    QuotaCapConfidenceBadge.Background = Freeze(Color.FromArgb(0x18, 0x94, 0xA3, 0xB8));
                    QuotaCapConfidenceBadge.BorderBrush = Freeze(Color.FromArgb(0x32, 0x94, 0xA3, 0xB8));
                    break;
            }

            long? activeSinceMs = cap.CalibrationSinceMs ?? quotaCalibrationSinceMs;
            string? sinceLabel = activeSinceMs is { } sm && sm > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(sm).ToLocalTime().ToString("dd.MM HH:mm", CultureInfo.InvariantCulture)
                : null;

            QuotaCapClearResetBtn.Visibility = sinceLabel is not null ? Visibility.Visible : Visibility.Collapsed;
            QuotaCapResetBtn.ToolTip = sinceLabel is not null
                ? $"Перенести точку калибровки на сейчас (сейчас с {sinceLabel})"
                : "Начать калибровку с текущего момента (игнорировать прошлые данные)";

            if (cap.EstimatedWeeklyPoolUsd is { } wkUsd)
            {
                var parts = new List<string>(5)
                {
                    $"100% Week {TokenPricing.FormatApproxUsd(wkUsd)}",
                };
                if (cap.EstimatedFiveHourPoolUsd is { } h5Usd)
                    parts.Add($"5h {TokenPricing.FormatApproxUsd(h5Usd)}");
                parts.Add(cap.MixIsObserved
                    ? $"кэш {TokenPricing.FormatPercent(cap.CacheHitPercent)}"
                    : "шаблон кэша 90%");
                if (cap.ScopedAccountCount > 1)
                    parts.Add($"{cap.ScopedAccountCount} акк.");
                if (sinceLabel is not null)
                    parts.Add($"с {sinceLabel}");
                QuotaCapSummaryText.Text = string.Join(" · ", parts);
            }
            else if (cap.IsCrossAccountContaminated)
            {
                QuotaCapSummaryText.Text = "Смешаны разные тарифы без привязки";
            }
            else
            {
                QuotaCapSummaryText.Text = sinceLabel is not null
                    ? $"Накопление с {sinceLabel}"
                    : "Накопление статистики текущего цикла сброса";
            }

            bool hasActiveInScope = !string.IsNullOrWhiteSpace(cap.ActiveAccountId);
            bool showScopeToggle = cap.ScopedAccountCount > 1
                && cap.EstimatedWeeklyPoolUsd.HasValue
                && !cap.IsCrossAccountContaminated;
            QuotaCapScopeToggleBorder.Visibility = showScopeToggle ? Visibility.Visible : Visibility.Collapsed;
            if (showScopeToggle)
            {
                QuotaCapScopePoolRadio.Content = $"Пул ({cap.ScopedAccountCount})";
                QuotaCapScopeActiveRadio.IsEnabled = hasActiveInScope;
                QuotaCapScopeActiveRadio.ToolTip = hasActiveInScope
                    ? "Показать остаток только на активном аккаунте"
                    : "Активный аккаунт относится к другому тарифу";

                bool checkPool = quotaCapShowPool || !hasActiveInScope;
                QuotaCapScopePoolRadio.IsChecked = checkPool;
                QuotaCapScopeActiveRadio.IsChecked = !checkPool;
            }

            bool usePool = showScopeToggle ? (quotaCapShowPool || !hasActiveInScope) : !hasActiveInScope;

            if (cap.IsCrossAccountContaminated)
            {
                QuotaCapModelsGrid.Visibility = Visibility.Collapsed;
                QuotaCapNoticeText.Visibility = Visibility.Visible;
                QuotaCapNoticeText.Text =
                    "В текущем цикле снижались квоты сразу нескольких тарифов без привязки сессий к аккаунту — выберите общий тариф или дождитесь новых замеров Cockpit Tools.";
            }
            else if (!cap.EstimatedWeeklyPoolUsd.HasValue || cap.Models.Count < 3)
            {
                QuotaCapModelsGrid.Visibility = Visibility.Collapsed;
                QuotaCapNoticeText.Visibility = Visibility.Visible;
                QuotaCapNoticeText.Text = sinceLabel is not null
                    ? $"Точка калибровки сброшена ({sinceLabel}). Пока недостаточно новых падений квоты (Week −{cap.WeeklyDropPercent}%, 5h −{cap.FiveHourDropPercent}%) — оценка появится после следующего снижения квоты."
                    : $"Пока недостаточно падений квоты в текущем цикле (Week −{cap.WeeklyDropPercent}%, 5h −{cap.FiveHourDropPercent}%) для расчёта ёмкости в токенах.";
            }
            else
            {
                QuotaCapNoticeText.Visibility = Visibility.Collapsed;
                QuotaCapModelsGrid.Visibility = Visibility.Visible;

                BindQuotaModelTile(
                    FindQuotaModel(cap, "hydrogen") ?? cap.Models[0],
                    cap,
                    usePool,
                    QuotaCapHydrogenFullText,
                    QuotaCapHydrogenMainText,
                    QuotaCapHydrogenMainMetaText,
                    QuotaCapHydrogenSubText);

                BindQuotaModelTile(
                    FindQuotaModel(cap, "neon") ?? cap.Models[1],
                    cap,
                    usePool,
                    QuotaCapNeonFullText,
                    QuotaCapNeonMainText,
                    QuotaCapNeonMainMetaText,
                    QuotaCapNeonSubText);

                BindQuotaModelTile(
                    FindQuotaModel(cap, "carbon") ?? cap.Models[2],
                    cap,
                    usePool,
                    QuotaCapCarbonFullText,
                    QuotaCapCarbonMainText,
                    QuotaCapCarbonMainMetaText,
                    QuotaCapCarbonSubText);
            }

            QuotaCapacityCardBorder.ToolTip = null;
            QuotaCapConfidenceBadge.ToolTip = BuildQuotaCapacityTooltip(cap);
        }
        finally
        {
            suppressQuotaCapEvents = false;
        }
    }

    private void BuildQuotaCapTierControls(QuotaCapacitySnapshot cap)
    {
        QuotaCapTierPanel.Children.Clear();

        var tiers = cap.AvailableTiers;
        if (tiers.Count > 1)
        {
            var track = new Border
            {
                Style = (Style)FindResource("SegmentTrackBorderStyle"),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(2.5),
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var segStyle = (Style)FindResource("SegmentRadioStyle");

            foreach (var tier in tiers)
            {
                var rb = new RadioButton
                {
                    GroupName = "QuotaCapTierGroup",
                    Style = segStyle,
                    Padding = new Thickness(7, 2, 7, 2),
                    FontSize = 10.5,
                    Content = FormatQuotaTierLabel(tier),
                    Tag = tier,
                    IsChecked = string.Equals(tier, cap.ResolvedTier, StringComparison.OrdinalIgnoreCase),
                };
                rb.Checked += QuotaCapTierRadio_Checked;
                row.Children.Add(rb);
            }

            track.Child = row;
            QuotaCapTierPanel.Children.Add(track);
            return;
        }

        if (tiers.Count == 1 && !string.Equals(tiers[0], "unknown", StringComparison.OrdinalIgnoreCase))
        {
            QuotaCapTierPanel.Children.Add(new Border
            {
                Background = Freeze(Color.FromArgb(0x24, 0x6E, 0x8B, 0xFF)),
                BorderBrush = Freeze(Color.FromArgb(0x48, 0x6E, 0x8B, 0xFF)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 2, 6, 2),
                Child = new TextBlock
                {
                    Text = FormatQuotaTierLabel(tiers[0]),
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = AccentTextBrush,
                },
            });
        }
    }

    private static QuotaModelCapacityEstimate? FindQuotaModel(QuotaCapacitySnapshot cap, string key)
    {
        foreach (var m in cap.Models)
        {
            if (m.ModelId.Contains(key, StringComparison.OrdinalIgnoreCase))
                return m;
        }
        return null;
    }

    private static void BindQuotaModelTile(
        QuotaModelCapacityEstimate model,
        QuotaCapacitySnapshot cap,
        bool usePool,
        TextBlock fullText,
        TextBlock mainText,
        TextBlock mainMetaText,
        TextBlock subText)
    {
        fullText.Text = $"100% Week {FormatCapacityApproxTokens(model.WeeklyTokens)}";

        if (usePool)
        {
            mainText.Text = FormatCapacityApproxTokens(model.PoolRemainingWeeklyTokens);
            mainMetaText.Text = cap.HasPoolWeeklyRemaining
                ? $"{cap.ScopedAccountCount} акк. · {Math.Round(cap.PoolWeeklyRemainingFactor * 100.0):0}%"
                : "нет % пула";

            if (!string.IsNullOrWhiteSpace(cap.ActiveAccountId) && model.ActiveRemainingWeeklyTokens.HasValue)
            {
                subText.Text =
                    $"Активный ({cap.ActiveWeeklyRemainingPercent}%): {FormatCapacityApproxTokens(model.ActiveRemainingWeeklyTokens)} · 5h пул {FormatCapacityApproxTokens(model.PoolRemainingFiveHourTokens)}";
            }
            else if (cap.HasPoolFiveHourRemaining && model.PoolRemainingFiveHourTokens.HasValue)
            {
                subText.Text =
                    $"5h пул ({Math.Round(cap.PoolFiveHourRemainingFactor * 100.0):0}%): {FormatCapacityApproxTokens(model.PoolRemainingFiveHourTokens)}";
            }
            else
            {
                subText.Text = $"100% 5h {FormatCapacityApproxTokens(model.FiveHourTokens)}";
            }
        }
        else
        {
            mainText.Text = FormatCapacityApproxTokens(model.ActiveRemainingWeeklyTokens);
            mainMetaText.Text = cap.ActiveWeeklyRemainingPercent.HasValue
                ? $"ост. Week {cap.ActiveWeeklyRemainingPercent}%"
                : "нет данных %";

            if (cap.ScopedAccountCount > 1 && cap.HasPoolWeeklyRemaining)
            {
                subText.Text =
                    $"Пул {cap.ScopedAccountCount} акк. ({Math.Round(cap.PoolWeeklyRemainingFactor * 100.0):0}%): {FormatCapacityApproxTokens(model.PoolRemainingWeeklyTokens)} · 5h {FormatCapacityApproxTokens(model.ActiveRemainingFiveHourTokens)}";
            }
            else if (cap.ActiveFiveHourRemainingPercent.HasValue && model.ActiveRemainingFiveHourTokens.HasValue)
            {
                subText.Text =
                    $"5h {FormatCapacityApproxTokens(model.ActiveRemainingFiveHourTokens)} ({cap.ActiveFiveHourRemainingPercent}%)";
            }
            else
            {
                subText.Text = $"100% 5h {FormatCapacityApproxTokens(model.FiveHourTokens)}";
            }
        }
    }

    private static StackPanel BuildQuotaCapacityTooltip(QuotaCapacitySnapshot cap)
    {
        var panel = new StackPanel { MinWidth = 205 };

        var cycleStart = cap.CycleStartMs > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(cap.CycleStartMs).ToLocalTime().ToString("dd.MM HH:mm", CultureInfo.InvariantCulture)
            : "—";
        var sinceText = cap.CalibrationSinceMs is { } cs && cs > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(cs).ToLocalTime().ToString("dd.MM HH:mm", CultureInfo.InvariantCulture)
            : cycleStart;

        panel.Children.Add(new TextBlock
        {
            Text = $"Калибровка с {sinceText}",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            Margin = new Thickness(0, 0, 0, 2),
        });

        panel.Children.Add(new TextBlock
        {
            Text = $"W −{cap.WeeklyDropPercent}% · 5h −{cap.FiveHourDropPercent}% · {TokenPricing.FormatApproxUsd(cap.GeminiSpendUsd)}",
            FontSize = 11,
            Foreground = TextSubtleBrush,
            Margin = new Thickness(0, 0, 0, 5),
        });

        if (cap.Accounts.Count > 0)
        {
            panel.Children.Add(new Border
            {
                Height = 1,
                Background = Freeze(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
                Margin = new Thickness(0, 0, 0, 4),
            });

            var ordered = cap.Accounts.OrderByDescending(a => a.IsActive).ToList();
            int limit = Math.Min(5, ordered.Count);
            for (int i = 0; i < limit; i++)
            {
                var acc = ordered[i];
                string wk = acc.WeeklyRemainingPercent.HasValue ? $"{acc.WeeklyRemainingPercent}%" : "—";
                string h5 = acc.FiveHourRemainingPercent.HasValue ? $"{acc.FiveHourRemainingPercent}%" : "—";
                string prefix = acc.IsActive ? "● " : "○ ";
                int atIdx = acc.Email.IndexOf('@');
                string shortName = atIdx > 0 ? acc.Email[..atIdx] : acc.Email;

                var row = new DockPanel { Margin = new Thickness(0, 1.5, 0, 1.5) };
                var right = new TextBlock
                {
                    Text = $"W {wk} · 5h {h5}",
                    FontSize = 11,
                    Foreground = acc.IsActive ? TextPrimaryBrush : TextSubtleBrush,
                    Margin = new Thickness(12, 0, 0, 0),
                };
                right.SetValue(Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
                DockPanel.SetDock(right, Dock.Right);
                row.Children.Add(right);
                row.Children.Add(new TextBlock
                {
                    Text = prefix + shortName,
                    FontSize = 11,
                    Foreground = acc.IsActive ? AccentTextBrush : TextSubtleBrush,
                    MaxWidth = 145,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                panel.Children.Add(row);
            }

            if (ordered.Count > limit)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = $"…ещё {ordered.Count - limit}",
                    FontSize = 10.5,
                    Foreground = TextDimBrush,
                    Margin = new Thickness(0, 2, 0, 0),
                });
            }
        }

        return panel;
    }

    private static string FormatQuotaTierLabel(string tier) => tier.Trim().ToLowerInvariant() switch
    {
        "pro" => "PRO",
        "ultra" => "ULTRA",
        "free" => "FREE",
        "all" => "ВСЕ",
        _ => "ПРОЧ.",
    };

    private static string FormatCapacityApproxTokens(double? tokens)
    {
        if (!tokens.HasValue || !double.IsFinite(tokens.Value) || tokens.Value <= 0)
            return "—";

        long rounded = (long)Math.Round(tokens.Value);
        return rounded <= 0 ? "—" : $"≈ {TokenPricing.FormatCompactTokens(rounded)}";
    }

    private void QuotaCapScopeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (!isUiReady || suppressQuotaCapEvents)
            return;

        bool nextShowPool = QuotaCapScopePoolRadio.IsChecked == true;
        if (quotaCapShowPool == nextShowPool)
            return;

        quotaCapShowPool = nextShowPool;
        BindQuotaCapacityCard();
    }

    private void QuotaCapTierRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (!isUiReady || suppressQuotaCapEvents || sender is not RadioButton { Tag: string tier })
            return;

        if (string.Equals(selectedQuotaCapTier, tier, StringComparison.OrdinalIgnoreCase))
            return;

        selectedQuotaCapTier = tier;
        TriggerQuotaCapacityRecalculation();
    }

    private void QuotaCapResetBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!isUiReady || isClosed)
            return;

        quotaCalibrationSinceMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        NotifyPreferencesChanged();
        TriggerQuotaCapacityRecalculation();
    }

    private void QuotaCapClearResetBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!isUiReady || isClosed || !quotaCalibrationSinceMs.HasValue)
            return;

        quotaCalibrationSinceMs = null;
        NotifyPreferencesChanged();
        TriggerQuotaCapacityRecalculation();
    }

    private void TriggerQuotaCapacityRecalculation()
    {
        if (providerReports.TryGetValue(TokenProviderKind.Antigravity, out var agRep)
            && (quotaCapacityLoader is not null || getCockpitDataDir is not null))
        {
            var liveSnap = latestLiveOverlaySnapshot ?? getOverlaySnapshot?.Invoke();
            _ = RefreshQuotaCapacityAsync(agRep, liveSnap, selectedQuotaCapTier, quotaCalibrationSinceMs);
        }
        else
        {
            BindQuotaCapacityCard();
        }
    }

    #endregion

    private static StackPanel BuildKpiCacheTooltip(IReadOnlyList<ProviderUsageRow> orderedProviders)
    {
        var panel = new StackPanel { MinWidth = 210 };
        panel.Children.Add(new TextBlock
        {
            Text = "Кэш-хит по провайдерам",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            Margin = new Thickness(0, 0, 0, 4),
        });

        foreach (var p in orderedProviders)
        {
            string val = $"{TokenPricing.FormatPercent(p.CacheHitPercent)} · R {TokenPricing.FormatCompactTokens(p.CacheReadTokens)}";
            AddProviderTooltipRow(panel, p.Provider, val);
        }

        return panel;
    }

    private static StackPanel BuildWorkspaceProviderTooltip(
        string workspaceName,
        long totalTokens,
        double totalCostUsd,
        IReadOnlyList<ProviderMetricSlice> orderedSlices)
    {
        var panel = new StackPanel { MinWidth = 215 };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var sumTxt = new TextBlock
        {
            Text = $"{TokenPricing.FormatCompactTokens(totalTokens)} · {TokenPricing.FormatApproxUsd(totalCostUsd)}",
            FontSize = 11,
            Foreground = TextSubtleBrush,
            Margin = new Thickness(10, 0, 0, 0),
        };
        sumTxt.SetValue(Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
        DockPanel.SetDock(sumTxt, Dock.Right);
        head.Children.Add(sumTxt);
        head.Children.Add(new TextBlock
        {
            Text = workspaceName,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
        });
        panel.Children.Add(head);

        double denom = Math.Max(1.0, orderedSlices.Sum(s => (double)s.TotalTokens));
        foreach (var s in orderedSlices)
        {
            if (s.TotalTokens <= 0)
                continue;
            double pct = (s.TotalTokens * 100.0) / denom;
            string right = $"{TokenPricing.FormatCompactTokens(s.TotalTokens)} ({Math.Round(pct):0}%) · {TokenPricing.FormatApproxUsd(s.CostUsd)}";
            AddProviderTooltipRow(panel, s.Provider, right);
        }

        return panel;
    }

    private static Brush GetSurfaceDotBrush(SessionSurfaceKind surface) => surface switch
    {
        SessionSurfaceKind.Cli => CliDotBrush,
        SessionSurfaceKind.T3 => T3DotBrush,
        SessionSurfaceKind.Subagent => SubagentDotBrush,
        SessionSurfaceKind.Swarm => SwarmDotBrush,
        _ => VsCodeDotBrush,
    };

    private static Color GetMetricColor(ChartMetricKind metric) => metric switch
    {
        ChartMetricKind.InputTokens => Color.FromRgb(0x60, 0xA5, 0xFA),
        ChartMetricKind.ThinkingTokens => Color.FromRgb(0x2D, 0xD4, 0xBF),
        ChartMetricKind.OutputTokens => Color.FromRgb(0xA7, 0x8B, 0xFA),
        ChartMetricKind.CacheTokens => Color.FromRgb(0x34, 0xD3, 0x99),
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

    internal static double ComputeNiceChartCeiling(double maxVal, ChartMetricKind metric)
    {
        if (maxVal <= 0)
            return 1.0;

        if (metric == ChartMetricKind.TokensPerSecond)
        {
            double targetSpeed = maxVal * 1.12;
            if (targetSpeed <= 100.0)
                return Math.Ceiling(targetSpeed / 25.0) * 25.0;
            if (targetSpeed <= 500.0)
                return Math.Ceiling(targetSpeed / 50.0) * 50.0;
            return Math.Ceiling(targetSpeed / 100.0) * 100.0;
        }

        double target = maxVal * 1.10;
        double exp = Math.Floor(Math.Log10(target));
        double pow10 = Math.Pow(10.0, exp);
        double norm = target / pow10;

        ReadOnlySpan<double> steps = [1.0, 1.25, 1.5, 2.0, 2.5, 3.0, 4.0, 5.0, 6.0, 8.0, 10.0];
        double chosen = 10.0;
        foreach (double step in steps)
        {
            if (norm <= step + 1e-9)
            {
                chosen = step;
                break;
            }
        }

        return chosen * pow10;
    }

    internal static string FormatMetricAxisValue(double value, ChartMetricKind metric)
    {
        if (Math.Abs(value) < 1e-9)
        {
            return metric switch
            {
                ChartMetricKind.CostUsd => "$0",
                ChartMetricKind.TokensPerSecond => "0 t/s",
                ChartMetricKind.AvgTtftSeconds => "0с",
                _ => "0",
            };
        }

        return metric switch
        {
            ChartMetricKind.TurnCount => ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture),
            ChartMetricKind.CostUsd => value >= 1.0 && Math.Abs(value - Math.Round(value)) < 0.01
                ? $"${((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture)}"
                : Math.Abs(value * 10.0 - Math.Round(value * 10.0)) < 0.05
                    ? $"${value.ToString("0.#", CultureInfo.InvariantCulture)}"
                    : $"${value.ToString("F2", CultureInfo.InvariantCulture)}",
            ChartMetricKind.TokensPerSecond => $"{Math.Round(value).ToString(CultureInfo.InvariantCulture)} t/s",
            ChartMetricKind.AvgTtftSeconds => $"{value.ToString("0.#", CultureInfo.InvariantCulture)}с",
            _ => FormatAxisCompactTokens(value),
        };
    }

    private static string FormatAxisCompactTokens(double value)
    {
        if (value >= 1_000_000_000.0)
            return $"{(value / 1_000_000_000.0).ToString("0.##", CultureInfo.InvariantCulture)}B";
        if (value >= 1_000_000.0)
            return $"{(value / 1_000_000.0).ToString("0.##", CultureInfo.InvariantCulture)}M";
        if (value >= 1_000.0)
            return $"{(value / 1_000.0).ToString("0.##", CultureInfo.InvariantCulture)}K";
        return ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture);
    }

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

    private static Brush GetSpeedBrush(double tokPerSec) => tokPerSec switch
    {
        >= 180.0 => FastSpeedBrush,
        >= 90.0 => TextPrimaryBrush,
        > 0.0 => SlowSpeedBrush,
        _ => TextDimBrush,
    };

    internal static string FormatRelativeUpdatedAt(long updatedAtMs, DateTimeOffset? nowOverride = null)
    {
        if (updatedAtMs <= 0)
            return "—";

        var now = (nowOverride ?? DateTimeOffset.Now).ToLocalTime();
        var dt = DateTimeOffset.FromUnixTimeMilliseconds(updatedAtMs).ToLocalTime();
        var diff = now - dt;

        if (diff.TotalMinutes < 2.0 && diff.TotalMinutes >= -1.0)
            return "сейчас";
        if (diff.TotalMinutes >= 2.0 && diff.TotalMinutes < 60.0)
            return $"{(int)Math.Floor(diff.TotalMinutes)} мин";
        if (diff.TotalHours >= 1.0 && diff.TotalHours < 24.0 && dt.Date == now.Date)
            return $"{(int)Math.Floor(diff.TotalHours)} ч";
        if (dt.Date == now.Date.AddDays(-1))
            return "Вчера";

        return dt.Year == now.Year
            ? dt.ToString("dd.MM", CultureInfo.InvariantCulture)
            : dt.ToString("dd.MM.yy", CultureInfo.InvariantCulture);
    }

    private static string FormatUpdatedAt(long updatedAtMs)
    {
        if (updatedAtMs <= 0)
            return "—";
        var local = DateTimeOffset.FromUnixTimeMilliseconds(updatedAtMs).ToLocalTime();
        return local.Year == DateTimeOffset.Now.Year
            ? local.ToString("dd.MM, HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("dd.MM.yy, HH:mm", CultureInfo.InvariantCulture);
    }

    private static (Geometry Data, Brush? Fill, Brush? Stroke, double StrokeThickness) ResolveModelBrandIcon(
        string? modelDisplayName,
        string? providerName)
    {
        string combined = $"{modelDisplayName} {providerName}";
        if (combined.Contains("claude", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("sonnet", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("opus", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("haiku", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("anthropic", StringComparison.OrdinalIgnoreCase))
        {
            return (ClaudeSparkGeom, null, ClaudeBrandBrush, 2.0);
        }

        if (combined.Contains("gpt", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("codex", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("openai", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("o1-", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("o3-", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("o4-", StringComparison.OrdinalIgnoreCase))
        {
            return (OpenAiHexGeom, null, OpenAiBrandBrush, 1.65);
        }

        if (combined.Contains("gemini", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("argon", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("neon", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("hydrogen", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("carbon", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("google", StringComparison.OrdinalIgnoreCase))
        {
            return (GeminiStarGeom, GeminiStarBrush, null, 0.0);
        }

        if ((providerName?.StartsWith("Pi", StringComparison.OrdinalIgnoreCase) == true)
            || combined.Contains("local", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("home", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("work vpn", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("deepseek", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("qwen", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("llama", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("ollama", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("vllm", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("cyber", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("inkling", StringComparison.OrdinalIgnoreCase))
        {
            return (PiBrandGeom, null, PiBrandBrush, 1.9);
        }

        return (GeminiStarGeom, GeminiStarBrush, null, 0.0);
    }

    private static LinearGradientBrush CreateGeminiGradientBrush()
    {
        var b = new LinearGradientBrush(
            Color.FromRgb(0x4E, 0x8C, 0xFF),
            Color.FromRgb(0x9B, 0x72, 0xF2),
            new Point(0, 1),
            new Point(1, 0));
        b.Freeze();
        return b;
    }

    private static Color ParseColorOrDefault(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return fallback;
        try
        {
            if (ColorConverter.ConvertFromString(hex) is Color c)
                return c;
        }
        catch { }
        return fallback;
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Geometry FreezeGeom(string pathData)
    {
        var g = Geometry.Parse(pathData);
        g.Freeze();
        return g;
    }

    #endregion
}
