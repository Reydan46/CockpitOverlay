using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace CockpitOverlay.Core;

/// <summary>
/// Persistent user settings stored in cockpit-overlay.json alongside the executable.
/// </summary>
public sealed class OverlayConfig
{
    public const int MinPollIntervalSeconds = 5;
    public const int MaxPollIntervalSeconds = 600;
    public const int DefaultPollIntervalSeconds = 30;
    public const int MinCodexPollIntervalSeconds = 30;
    public const int MaxCodexPollIntervalSeconds = 1800;
    public const int DefaultCodexPollIntervalSeconds = 120;
    public const int MinClaudePollIntervalSeconds = 60;
    public const int MaxClaudePollIntervalSeconds = 3600;
    public const int DefaultClaudePollIntervalSeconds = 600;
    public const double MinDashboardZoom = 0.75;
    public const double MaxDashboardZoom = 1.60;
    public const double MinWidgetFontScale = 0.80;
    public const double MaxWidgetFontScale = 1.30;
    public const double DefaultWidgetFontScale = 1.0;
    public const int MinWidgetPaddingX = 4;
    public const int MaxWidgetPaddingX = 24;
    public const int DefaultWidgetPaddingX = 10;
    public const int MinWidgetGap = 4;
    public const int MaxWidgetGap = 24;
    public const int DefaultWidgetGap = 10;
    public const int MinWidgetBarWidth = 28;
    public const int MaxWidgetBarWidth = 96;
    public const int DefaultWidgetBarWidth = 46;
    public const double MinWidgetBarHeight = 3.0;
    public const double MaxWidgetBarHeight = 9.0;
    public const double DefaultWidgetBarHeight = 4.5;
    public const int MinWidgetIconSize = 12;
    public const int MaxWidgetIconSize = 24;
    public const int DefaultWidgetIconSize = 17;
    public const string WidgetStyleClassic = "classic";
    public const string WidgetStyleBars = "bars";
    public const string BarTimeAlignLeft = "left";
    public const string BarTimeAlignCenter = "center";
    public const string BarTimeAlignRight = "right";
    public const string PopupBlurAcrylic = "acrylic";
    public const string PopupBlurSimple = "blur";
    public const string PopupBlurOff = "off";
    public const string DashboardProviderAll = "all";
    public const string DashboardProviderAntigravity = "antigravity";
    public const string DashboardProviderCodex = "codex";
    public const string DashboardProviderClaude = "claude";
    public const string DashboardProviderPi = "pi";
    public const int MinPopupOpacity = 20;
    public const int MaxPopupOpacity = 100;
    public const int DefaultPopupOpacity = 55;
    public const string UpdateModeAuto = "auto";
    public const string UpdateModeNotify = "notify";
    public const string UpdateModeOff = "off";
    public const int MinUpdateCheckIntervalMinutes = 15;
    public const int MaxUpdateCheckIntervalMinutes = 1440;
    public const int DefaultUpdateCheckIntervalMinutes = 120;
    public static readonly string[] WidgetFontPresets =
    [
        "Segoe UI Variable Text",
        "Segoe UI",
        "Cascadia Mono",
        "Consolas",
        "Bahnschrift",
        "Calibri",
        "Arial",
    ];
    private const string StartupRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "CockpitOverlay";

    public bool WidgetEnabled { get; set; } = true;
    public int WidgetOffset { get; set; } = 0;
    public List<string>? WidgetDisplays { get; set; } = null;
    public Dictionary<string, int>? WidgetDisplayOffsets { get; set; } = null;
    public bool WidgetPinned { get; set; } = false;
    public bool WidgetFixedPosition { get; set; } = false;
    public string WidgetStyle { get; set; } = WidgetStyleClassic;
    public bool WidgetShowIcon { get; set; } = false;
    public bool WidgetShowBarLabels { get; set; } = true;
    public bool WidgetShowBarPercent { get; set; } = false;
    public string WidgetBarTimeAlign { get; set; } = BarTimeAlignLeft;
    public string? WidgetFont { get; set; } = null;
    public double WidgetFontScale { get; set; } = DefaultWidgetFontScale;
    public int WidgetPaddingX { get; set; } = DefaultWidgetPaddingX;
    public int WidgetGap { get; set; } = DefaultWidgetGap;
    public int WidgetBarWidth { get; set; } = DefaultWidgetBarWidth;
    public double WidgetBarHeight { get; set; } = DefaultWidgetBarHeight;
    public int WidgetIconSize { get; set; } = DefaultWidgetIconSize;
    public bool ColorLevels { get; set; } = true;
    public bool ContextBar { get; set; } = true;
    public int PollIntervalSeconds { get; set; } = DefaultPollIntervalSeconds;
    public string? CockpitDataDir { get; set; } = null;
    public string SwitchPlatform { get; set; } = CockpitProtocol.AntigravityIdePlatform;
    public string? AntigravityDataDir { get; set; } = null;
    public string? AntigravityCliDataDir { get; set; } = null;
    public string? CodexDataDir { get; set; } = null;
    public string? ClaudeDataDir { get; set; } = null;
    public string? PiDataDir { get; set; } = null;
    public string DashboardProvider { get; set; } = DashboardProviderAll;
    public double DashboardZoom { get; set; } = 1.0;
    public DashboardPreferences Dashboard { get; set; } = new();
    public string PopupBlurMode { get; set; } = PopupBlurAcrylic;
    public int PopupOpacity { get; set; } = DefaultPopupOpacity;
    public bool PopupOthersExpanded { get; set; } = false;
    public bool AntigravityEnabled { get; set; } = true;
    public bool CodexEnabled { get; set; } = true;
    public bool ClaudeEnabled { get; set; } = true;
    public bool WidgetAntigravityEnabled { get; set; } = true;
    public bool WidgetCodexEnabled { get; set; } = true;
    public bool WidgetClaudeEnabled { get; set; } = true;
    public int CodexPollIntervalSeconds { get; set; } = DefaultCodexPollIntervalSeconds;
    public int ClaudePollIntervalSeconds { get; set; } = DefaultClaudePollIntervalSeconds;
    public string? CodexCliPath { get; set; } = null;
    public string? ClaudeCliPath { get; set; } = null;
    public string UpdateMode { get; set; } = UpdateModeAuto;
    public int UpdateCheckIntervalMinutes { get; set; } = DefaultUpdateCheckIntervalMinutes;
    public string? UpdateRepo { get; set; } = null;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static OverlayConfig Load(string path)
    {
        if (!File.Exists(path))
        {
            var created = new OverlayConfig();
            created.Save(path);
            return created;
        }

        try
        {
            var raw = File.ReadAllText(path);
            var cfg = JsonSerializer.Deserialize<OverlayConfig>(raw, JsonOptions) ?? new OverlayConfig();
            cfg.Normalize();
            return cfg;
        }
        catch
        {
            return new OverlayConfig();
        }
    }

    public static string NormalizeWidgetStyle(string? value)
    {
        if (string.Equals(value?.Trim(), WidgetStyleBars, StringComparison.OrdinalIgnoreCase))
            return WidgetStyleBars;
        return WidgetStyleClassic;
    }

    public static string NormalizeBarTimeAlign(string? value)
    {
        var trimmed = value?.Trim();
        if (string.Equals(trimmed, BarTimeAlignCenter, StringComparison.OrdinalIgnoreCase))
            return BarTimeAlignCenter;
        if (string.Equals(trimmed, BarTimeAlignRight, StringComparison.OrdinalIgnoreCase))
            return BarTimeAlignRight;
        return BarTimeAlignLeft;
    }

    public static string NormalizePopupBlurMode(string? value)
    {
        var trimmed = value?.Trim();
        if (string.Equals(trimmed, PopupBlurSimple, StringComparison.OrdinalIgnoreCase))
            return PopupBlurSimple;
        if (string.Equals(trimmed, PopupBlurOff, StringComparison.OrdinalIgnoreCase))
            return PopupBlurOff;
        return PopupBlurAcrylic;
    }

    public static string NormalizeDashboardProvider(string? value)
    {
        var trimmed = value?.Trim();
        if (string.Equals(trimmed, DashboardProviderAntigravity, StringComparison.OrdinalIgnoreCase))
            return DashboardProviderAntigravity;
        if (string.Equals(trimmed, DashboardProviderCodex, StringComparison.OrdinalIgnoreCase))
            return DashboardProviderCodex;
        if (string.Equals(trimmed, DashboardProviderClaude, StringComparison.OrdinalIgnoreCase))
            return DashboardProviderClaude;
        if (string.Equals(trimmed, DashboardProviderPi, StringComparison.OrdinalIgnoreCase))
            return DashboardProviderPi;
        return DashboardProviderAll;
    }

    public static string NormalizeUpdateMode(string? value)
    {
        var trimmed = value?.Trim();
        if (string.Equals(trimmed, UpdateModeNotify, StringComparison.OrdinalIgnoreCase))
            return UpdateModeNotify;
        if (string.Equals(trimmed, UpdateModeOff, StringComparison.OrdinalIgnoreCase))
            return UpdateModeOff;
        return UpdateModeAuto;
    }

    public static TokenProviderKind? ParseDashboardProvider(string? value) => NormalizeDashboardProvider(value) switch
    {
        DashboardProviderAntigravity => TokenProviderKind.Antigravity,
        DashboardProviderCodex => TokenProviderKind.Codex,
        DashboardProviderClaude => TokenProviderKind.Claude,
        DashboardProviderPi => TokenProviderKind.Pi,
        _ => null,
    };

    public static string FormatDashboardProvider(TokenProviderKind? provider) => provider switch
    {
        TokenProviderKind.Antigravity => DashboardProviderAntigravity,
        TokenProviderKind.Codex => DashboardProviderCodex,
        TokenProviderKind.Claude => DashboardProviderClaude,
        TokenProviderKind.Pi => DashboardProviderPi,
        _ => DashboardProviderAll,
    };

    public void Normalize()
    {
        if (WidgetOffset < 0) WidgetOffset = 0;
        WidgetStyle = NormalizeWidgetStyle(WidgetStyle);
        WidgetBarTimeAlign = NormalizeBarTimeAlign(WidgetBarTimeAlign);
        WidgetFont = string.IsNullOrWhiteSpace(WidgetFont) ? null : WidgetFont.Trim();
        if (double.IsNaN(WidgetFontScale) || double.IsInfinity(WidgetFontScale) || WidgetFontScale <= 0)
            WidgetFontScale = DefaultWidgetFontScale;
        WidgetFontScale = Math.Round(Math.Clamp(WidgetFontScale, MinWidgetFontScale, MaxWidgetFontScale), 2);
        WidgetPaddingX = Math.Clamp(WidgetPaddingX, MinWidgetPaddingX, MaxWidgetPaddingX);
        WidgetGap = Math.Clamp(WidgetGap, MinWidgetGap, MaxWidgetGap);
        WidgetBarWidth = Math.Clamp(WidgetBarWidth, MinWidgetBarWidth, MaxWidgetBarWidth);
        if (double.IsNaN(WidgetBarHeight) || double.IsInfinity(WidgetBarHeight) || WidgetBarHeight <= 0)
            WidgetBarHeight = DefaultWidgetBarHeight;
        WidgetBarHeight = Math.Round(Math.Clamp(WidgetBarHeight, MinWidgetBarHeight, MaxWidgetBarHeight), 1);
        WidgetIconSize = Math.Clamp(WidgetIconSize, MinWidgetIconSize, MaxWidgetIconSize);
        PopupBlurMode = NormalizePopupBlurMode(PopupBlurMode);
        PopupOpacity = Math.Clamp(PopupOpacity, MinPopupOpacity, MaxPopupOpacity);
        if (WidgetDisplays is not null)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var cleaned = new List<string>(WidgetDisplays.Count);
            foreach (var raw in WidgetDisplays)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var trimmed = raw.Trim();
                if (seen.Add(trimmed))
                    cleaned.Add(trimmed);
            }
            WidgetDisplays = cleaned;
        }

        if (WidgetDisplayOffsets is not null)
        {
            var cleaned = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in WidgetDisplayOffsets)
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                cleaned[key.Trim()] = Math.Max(0, value);
            }
            WidgetDisplayOffsets = cleaned.Count > 0 ? cleaned : null;
        }

        PollIntervalSeconds = Math.Clamp(PollIntervalSeconds, MinPollIntervalSeconds, MaxPollIntervalSeconds);
        if (double.IsNaN(DashboardZoom) || double.IsInfinity(DashboardZoom) || DashboardZoom <= 0)
            DashboardZoom = 1.0;
        DashboardZoom = Math.Round(Math.Clamp(DashboardZoom, MinDashboardZoom, MaxDashboardZoom), 2);
        CockpitDataDir = string.IsNullOrWhiteSpace(CockpitDataDir) ? null : CockpitDataDir.Trim();
        AntigravityDataDir = string.IsNullOrWhiteSpace(AntigravityDataDir) ? null : AntigravityDataDir.Trim();
        AntigravityCliDataDir = string.IsNullOrWhiteSpace(AntigravityCliDataDir) ? null : AntigravityCliDataDir.Trim();
        CodexDataDir = string.IsNullOrWhiteSpace(CodexDataDir) ? null : CodexDataDir.Trim();
        ClaudeDataDir = string.IsNullOrWhiteSpace(ClaudeDataDir) ? null : ClaudeDataDir.Trim();
        PiDataDir = string.IsNullOrWhiteSpace(PiDataDir) ? null : PiDataDir.Trim();
        DashboardProvider = NormalizeDashboardProvider(DashboardProvider);
        Dashboard ??= new DashboardPreferences();
        Dashboard.Normalize();
        CodexPollIntervalSeconds = Math.Clamp(CodexPollIntervalSeconds, MinCodexPollIntervalSeconds, MaxCodexPollIntervalSeconds);
        ClaudePollIntervalSeconds = Math.Clamp(ClaudePollIntervalSeconds, MinClaudePollIntervalSeconds, MaxClaudePollIntervalSeconds);
        CodexCliPath = string.IsNullOrWhiteSpace(CodexCliPath) ? null : CodexCliPath.Trim();
        ClaudeCliPath = string.IsNullOrWhiteSpace(ClaudeCliPath) ? null : ClaudeCliPath.Trim();
        UpdateMode = NormalizeUpdateMode(UpdateMode);
        UpdateCheckIntervalMinutes = Math.Clamp(
            UpdateCheckIntervalMinutes,
            MinUpdateCheckIntervalMinutes,
            MaxUpdateCheckIntervalMinutes);
        UpdateRepo = string.IsNullOrWhiteSpace(UpdateRepo) ? null : UpdateRepo.Trim();
        SwitchPlatform = string.IsNullOrWhiteSpace(SwitchPlatform)
            ? CockpitProtocol.AntigravityIdePlatform
            : SwitchPlatform.Trim();
    }

    /// <summary>
    /// Returns whether the taskbar widget should be shown on the given display.
    /// When <see cref="WidgetDisplays"/> is null (legacy/default), only the primary display is enabled.
    /// </summary>
    public bool IsDisplayEnabled(string deviceName, bool isPrimary)
    {
        if (WidgetDisplays is null)
            return isPrimary;

        if (string.IsNullOrWhiteSpace(deviceName))
            return false;

        foreach (var item in WidgetDisplays)
        {
            if (string.Equals(item, deviceName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Enables or disables a specific display. If <see cref="WidgetDisplays"/> was still in default
    /// (null) mode, it is first materialized from the currently available primary displays.
    /// </summary>
    public void SetDisplayEnabled(
        string deviceName,
        bool enabled,
        IEnumerable<(string DeviceName, bool IsPrimary)> availableDisplays)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
            return;

        if (WidgetDisplays is null)
        {
            WidgetDisplays = new List<string>();
            foreach (var (dev, isPrimary) in availableDisplays)
            {
                if (isPrimary && !string.IsNullOrWhiteSpace(dev))
                    WidgetDisplays.Add(dev.Trim());
            }
        }

        var trimmed = deviceName.Trim();
        WidgetDisplays.RemoveAll(d => string.Equals(d, trimmed, StringComparison.OrdinalIgnoreCase));
        if (enabled)
            WidgetDisplays.Add(trimmed);
    }

    /// <summary>
    /// Returns the horizontal offset (in DIPs from the right anchor) for the given display.
    /// Falls back to legacy <see cref="WidgetOffset"/> for the primary display.
    /// </summary>
    public int GetDisplayOffset(string deviceName, bool isPrimary)
    {
        if (!string.IsNullOrWhiteSpace(deviceName) && WidgetDisplayOffsets is not null)
        {
            foreach (var (key, value) in WidgetDisplayOffsets)
            {
                if (string.Equals(key, deviceName, StringComparison.OrdinalIgnoreCase))
                    return Math.Max(0, value);
            }
        }

        return isPrimary ? Math.Max(0, WidgetOffset) : 0;
    }

    /// <summary>
    /// Persists the horizontal offset for the given display (and mirrors primary offset to legacy <see cref="WidgetOffset"/>).
    /// </summary>
    public void SetDisplayOffset(string deviceName, bool isPrimary, int offset)
    {
        int clamped = Math.Max(0, offset);
        if (isPrimary)
            WidgetOffset = clamped;

        if (string.IsNullOrWhiteSpace(deviceName))
            return;

        WidgetDisplayOffsets ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string? existingKey = null;
        foreach (var key in WidgetDisplayOffsets.Keys)
        {
            if (string.Equals(key, deviceName, StringComparison.OrdinalIgnoreCase))
            {
                existingKey = key;
                break;
            }
        }

        WidgetDisplayOffsets[existingKey ?? deviceName.Trim()] = clamped;
    }

    public void ResetWidgetAppearance()
    {
        WidgetStyle = WidgetStyleClassic;
        WidgetShowIcon = false;
        WidgetShowBarLabels = true;
        WidgetShowBarPercent = false;
        WidgetBarTimeAlign = BarTimeAlignLeft;
        WidgetFont = null;
        ColorLevels = true;
        ContextBar = true;
        WidgetFontScale = DefaultWidgetFontScale;
        WidgetPaddingX = DefaultWidgetPaddingX;
        WidgetGap = DefaultWidgetGap;
        WidgetBarWidth = DefaultWidgetBarWidth;
        WidgetBarHeight = DefaultWidgetBarHeight;
        WidgetIconSize = DefaultWidgetIconSize;
        PopupBlurMode = PopupBlurAcrylic;
        PopupOpacity = DefaultPopupOpacity;
    }

    public void Save(string path)
    {
        Normalize();
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }

    public static bool IsAutostartEnabled(string? executablePath = null)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRegistryPath, writable: false);
            var value = key?.GetValue(StartupValueName) as string;
            return MatchesAutostartValue(value, executablePath ?? Environment.ProcessPath);
        }
        catch
        {
            return false;
        }
    }

    public static bool MatchesAutostartValue(string? registryValue, string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(registryValue) || string.IsNullOrWhiteSpace(executablePath))
            return false;

        var trimmed = registryValue.Trim();
        string registeredExe;
        if (trimmed.StartsWith('"'))
        {
            var endQuote = trimmed.IndexOf('"', 1);
            if (endQuote <= 1) return false;
            registeredExe = trimmed[1..endQuote];
        }
        else
        {
            registeredExe = trimmed;
        }

        try
        {
            var left = Path.GetFullPath(registeredExe);
            var right = Path.GetFullPath(executablePath.Trim());
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetAutostart(bool enabled, string? executablePath = null)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(StartupRegistryPath);
            if (key is null) return false;

            if (!enabled)
            {
                key.DeleteValue(StartupValueName, throwOnMissingValue: false);
                return true;
            }

            var exe = executablePath ?? Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe)) return false;

            key.SetValue(StartupValueName, $"\"{exe}\"");
            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Persistent UI state for the Token Usage Dashboard window across restarts.
/// </summary>
public sealed class DashboardPreferences : IEquatable<DashboardPreferences>
{
    public const string Period7d = "7";
    public const string Period14d = "14";
    public const string Period30d = "30";
    public const string Period90d = "90";
    public const string PeriodAll = "all";

    public const string GranularityDay = "day";
    public const string GranularityHour = "hour";

    public const string ChartModeLine = "line";
    public const string ChartModeTokenStack = "tokenStack";
    public const string ChartModeProviderStack = "providerStack";

    public const string MetricTotalTokens = "totalTokens";
    public const string MetricCacheTokens = "cacheTokens";
    public const string MetricInputTokens = "inputTokens";
    public const string MetricOutputTokens = "outputTokens";
    public const string MetricThinkingTokens = "thinkingTokens";
    public const string MetricCostUsd = "costUsd";
    public const string MetricTurnCount = "turnCount";
    public const string MetricTokensPerSecond = "tokensPerSecond";
    public const string MetricAvgTtftSeconds = "avgTtftSeconds";

    public const string HeatmapSpan6m = "6m";
    public const string HeatmapSpan1y = "1y";

    public const string BreakdownProviders = "providers";
    public const string BreakdownSurfaces = "surfaces";

    public const string DetailTabSessions = "sessions";
    public const string DetailTabModels = "models";
    public const string DetailTabWorkspaces = "workspaces";

    public const int MinWindowWidth = 960;
    public const int MaxWindowWidth = 3840;
    public const int MinWindowHeight = 620;
    public const int MaxWindowHeight = 2160;

    private static readonly string[] AllowedSessionsSortCols =
        ["Title", "Surface", "Model", "Turns", "Total", "CacheHit", "Speed", "Cost", "Updated"];

    private static readonly string[] AllowedModelsSortCols =
        ["Name", "Turns", "Input", "GenOut", "CacheHit", "Speed", "Ttft", "Total", "Cost", "Share"];

    private static readonly string[] AllowedWorkspacesSortCols =
        ["Name", "Sessions", "Turns", "Total", "CacheHit", "Cost", "Share"];

    public string Period { get; set; } = Period30d;
    public string Granularity { get; set; } = GranularityDay;
    public string ChartModeAll { get; set; } = ChartModeProviderStack;
    public string ChartModeSingle { get; set; } = ChartModeLine;
    public string ChartMetric { get; set; } = MetricTotalTokens;
    public bool MixShowProviders { get; set; } = true;
    public string HeatmapSpan { get; set; } = HeatmapSpan6m;
    public string RightBreakdown { get; set; } = BreakdownProviders;
    public string DetailTab { get; set; } = DetailTabSessions;
    public bool HideEmptySessions { get; set; } = true;
    public bool GroupSubagents { get; set; } = true;
    public string SessionsSortCol { get; set; } = "Updated";
    public bool SessionsSortDesc { get; set; } = true;
    public string ModelsSortCol { get; set; } = "Total";
    public bool ModelsSortDesc { get; set; } = true;
    public string WorkspacesSortCol { get; set; } = "Total";
    public bool WorkspacesSortDesc { get; set; } = true;
    public int? WindowWidth { get; set; }
    public int? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    public long? QuotaCalibrationSinceMs { get; set; }

    public DashboardPreferences Clone()
    {
        var copy = new DashboardPreferences
        {
            Period = Period,
            Granularity = Granularity,
            ChartModeAll = ChartModeAll,
            ChartModeSingle = ChartModeSingle,
            ChartMetric = ChartMetric,
            MixShowProviders = MixShowProviders,
            HeatmapSpan = HeatmapSpan,
            RightBreakdown = RightBreakdown,
            DetailTab = DetailTab,
            HideEmptySessions = HideEmptySessions,
            GroupSubagents = GroupSubagents,
            SessionsSortCol = SessionsSortCol,
            SessionsSortDesc = SessionsSortDesc,
            ModelsSortCol = ModelsSortCol,
            ModelsSortDesc = ModelsSortDesc,
            WorkspacesSortCol = WorkspacesSortCol,
            WorkspacesSortDesc = WorkspacesSortDesc,
            WindowWidth = WindowWidth,
            WindowHeight = WindowHeight,
            WindowMaximized = WindowMaximized,
            QuotaCalibrationSinceMs = QuotaCalibrationSinceMs,
        };
        copy.Normalize();
        return copy;
    }

    public void Normalize()
    {
        Period = NormalizePeriod(Period);
        Granularity = NormalizeGranularity(Granularity);
        ChartModeAll = NormalizeChartMode(ChartModeAll, allowProviderStack: true);
        ChartModeSingle = NormalizeChartMode(ChartModeSingle, allowProviderStack: false);
        ChartMetric = NormalizeChartMetric(ChartMetric);
        HeatmapSpan = NormalizeHeatmapSpan(HeatmapSpan);
        RightBreakdown = NormalizeRightBreakdown(RightBreakdown);
        DetailTab = NormalizeDetailTab(DetailTab);
        SessionsSortCol = NormalizeAllowedColumn(SessionsSortCol, AllowedSessionsSortCols, "Updated");
        ModelsSortCol = NormalizeAllowedColumn(ModelsSortCol, AllowedModelsSortCols, "Total");
        WorkspacesSortCol = NormalizeAllowedColumn(WorkspacesSortCol, AllowedWorkspacesSortCols, "Total");
        WindowWidth = WindowWidth is { } w && w > 0 ? Math.Clamp(w, MinWindowWidth, MaxWindowWidth) : null;
        WindowHeight = WindowHeight is { } h && h > 0 ? Math.Clamp(h, MinWindowHeight, MaxWindowHeight) : null;
        QuotaCalibrationSinceMs = QuotaCalibrationSinceMs is { } ms && ms > 0 ? ms : null;
    }

    public static string NormalizePeriod(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        Period7d => Period7d,
        Period14d => Period14d,
        Period90d => Period90d,
        PeriodAll => PeriodAll,
        _ => Period30d,
    };

    public static int? ParsePeriodDays(string? value) => NormalizePeriod(value) switch
    {
        Period7d => 7,
        Period14d => 14,
        Period90d => 90,
        PeriodAll => null,
        _ => 30,
    };

    public static string FormatPeriodDays(int? days) => days switch
    {
        7 => Period7d,
        14 => Period14d,
        90 => Period90d,
        null => PeriodAll,
        _ => Period30d,
    };

    public static string NormalizeGranularity(string? value) =>
        string.Equals(value?.Trim(), GranularityHour, StringComparison.OrdinalIgnoreCase)
            ? GranularityHour
            : GranularityDay;

    public static ChartGranularity ParseGranularity(string? value) =>
        NormalizeGranularity(value) == GranularityHour ? ChartGranularity.ByHour : ChartGranularity.ByDay;

    public static string FormatGranularity(ChartGranularity granularity) =>
        granularity == ChartGranularity.ByHour ? GranularityHour : GranularityDay;

    public static string NormalizeChartMode(string? value, bool allowProviderStack)
    {
        var trimmed = value?.Trim();
        if (string.Equals(trimmed, ChartModeTokenStack, StringComparison.OrdinalIgnoreCase))
            return ChartModeTokenStack;
        if (allowProviderStack && string.Equals(trimmed, ChartModeProviderStack, StringComparison.OrdinalIgnoreCase))
            return ChartModeProviderStack;
        if (string.Equals(trimmed, ChartModeLine, StringComparison.OrdinalIgnoreCase))
            return ChartModeLine;
        return allowProviderStack ? ChartModeProviderStack : ChartModeLine;
    }

    public static string NormalizeChartMetric(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "cachetokens" => MetricCacheTokens,
        "inputtokens" => MetricInputTokens,
        "outputtokens" => MetricOutputTokens,
        "thinkingtokens" => MetricThinkingTokens,
        "costusd" => MetricCostUsd,
        "turncount" => MetricTurnCount,
        "tokenspersecond" => MetricTokensPerSecond,
        "avgttftseconds" => MetricAvgTtftSeconds,
        _ => MetricTotalTokens,
    };

    public static ChartMetricKind ParseChartMetric(string? value) => NormalizeChartMetric(value) switch
    {
        MetricCacheTokens => ChartMetricKind.CacheTokens,
        MetricInputTokens => ChartMetricKind.InputTokens,
        MetricOutputTokens => ChartMetricKind.OutputTokens,
        MetricThinkingTokens => ChartMetricKind.ThinkingTokens,
        MetricCostUsd => ChartMetricKind.CostUsd,
        MetricTurnCount => ChartMetricKind.TurnCount,
        MetricTokensPerSecond => ChartMetricKind.TokensPerSecond,
        MetricAvgTtftSeconds => ChartMetricKind.AvgTtftSeconds,
        _ => ChartMetricKind.TotalTokens,
    };

    public static string FormatChartMetric(ChartMetricKind metric) => metric switch
    {
        ChartMetricKind.CacheTokens => MetricCacheTokens,
        ChartMetricKind.InputTokens => MetricInputTokens,
        ChartMetricKind.OutputTokens => MetricOutputTokens,
        ChartMetricKind.ThinkingTokens => MetricThinkingTokens,
        ChartMetricKind.CostUsd => MetricCostUsd,
        ChartMetricKind.TurnCount => MetricTurnCount,
        ChartMetricKind.TokensPerSecond => MetricTokensPerSecond,
        ChartMetricKind.AvgTtftSeconds => MetricAvgTtftSeconds,
        _ => MetricTotalTokens,
    };

    public static string NormalizeHeatmapSpan(string? value) =>
        string.Equals(value?.Trim(), HeatmapSpan1y, StringComparison.OrdinalIgnoreCase)
            ? HeatmapSpan1y
            : HeatmapSpan6m;

    public static string NormalizeRightBreakdown(string? value) =>
        string.Equals(value?.Trim(), BreakdownSurfaces, StringComparison.OrdinalIgnoreCase)
            ? BreakdownSurfaces
            : BreakdownProviders;

    public static string NormalizeDetailTab(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        DetailTabModels => DetailTabModels,
        DetailTabWorkspaces => DetailTabWorkspaces,
        _ => DetailTabSessions,
    };

    public static string ToDetailTabTag(string? value) => NormalizeDetailTab(value) switch
    {
        DetailTabModels => "Models",
        DetailTabWorkspaces => "Workspaces",
        _ => "Sessions",
    };

    public static string FromDetailTabTag(string? tabTag) => NormalizeDetailTab(tabTag);

    private static string NormalizeAllowedColumn(string? value, string[] allowed, string fallback)
    {
        var trimmed = value?.Trim();
        if (!string.IsNullOrEmpty(trimmed))
        {
            foreach (var col in allowed)
            {
                if (string.Equals(trimmed, col, StringComparison.OrdinalIgnoreCase))
                    return col;
            }
        }
        return fallback;
    }

    public bool Equals(DashboardPreferences? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return string.Equals(Period, other.Period, StringComparison.Ordinal)
            && string.Equals(Granularity, other.Granularity, StringComparison.Ordinal)
            && string.Equals(ChartModeAll, other.ChartModeAll, StringComparison.Ordinal)
            && string.Equals(ChartModeSingle, other.ChartModeSingle, StringComparison.Ordinal)
            && string.Equals(ChartMetric, other.ChartMetric, StringComparison.Ordinal)
            && MixShowProviders == other.MixShowProviders
            && string.Equals(HeatmapSpan, other.HeatmapSpan, StringComparison.Ordinal)
            && string.Equals(RightBreakdown, other.RightBreakdown, StringComparison.Ordinal)
            && string.Equals(DetailTab, other.DetailTab, StringComparison.Ordinal)
            && HideEmptySessions == other.HideEmptySessions
            && GroupSubagents == other.GroupSubagents
            && string.Equals(SessionsSortCol, other.SessionsSortCol, StringComparison.Ordinal)
            && SessionsSortDesc == other.SessionsSortDesc
            && string.Equals(ModelsSortCol, other.ModelsSortCol, StringComparison.Ordinal)
            && ModelsSortDesc == other.ModelsSortDesc
            && string.Equals(WorkspacesSortCol, other.WorkspacesSortCol, StringComparison.Ordinal)
            && WorkspacesSortDesc == other.WorkspacesSortDesc
            && WindowWidth == other.WindowWidth
            && WindowHeight == other.WindowHeight
            && WindowMaximized == other.WindowMaximized
            && QuotaCalibrationSinceMs == other.QuotaCalibrationSinceMs;
    }

    public override bool Equals(object? obj) => Equals(obj as DashboardPreferences);

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(Period);
        hc.Add(Granularity);
        hc.Add(ChartModeAll);
        hc.Add(ChartModeSingle);
        hc.Add(ChartMetric);
        hc.Add(MixShowProviders);
        hc.Add(HeatmapSpan);
        hc.Add(RightBreakdown);
        hc.Add(DetailTab);
        hc.Add(HideEmptySessions);
        hc.Add(GroupSubagents);
        hc.Add(SessionsSortCol);
        hc.Add(SessionsSortDesc);
        hc.Add(ModelsSortCol);
        hc.Add(ModelsSortDesc);
        hc.Add(WorkspacesSortCol);
        hc.Add(WorkspacesSortDesc);
        hc.Add(WindowWidth);
        hc.Add(WindowHeight);
        hc.Add(WindowMaximized);
        hc.Add(QuotaCalibrationSinceMs);
        return hc.ToHashCode();
    }
}
