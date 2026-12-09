using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CockpitOverlay.Core;

public enum ChartGranularity
{
    ByDay = 0,
    ByHour = 1,
}

public enum ChartMetricKind
{
    TotalTokens = 0,
    InputTokens = 1,
    ThinkingTokens = 2,
    OutputTokens = 3,
    CacheTokens = 4,
    TurnCount = 5,
    CostUsd = 6,
    TokensPerSecond = 7,
    AvgTtftSeconds = 8,
}

public sealed record TokenDashboardFilter
{
    public TokenProviderKind? Provider { get; init; } = null;
    public int? PeriodDays { get; init; } = 30;
    public DateTime? SpecificDayLocal { get; init; } = null;
    public ChartGranularity Granularity { get; init; } = ChartGranularity.ByDay;
    public SessionSurfaceKind? Surface { get; init; } = null;
    public string? ModelDisplayName { get; init; } = null;
    public string? WorkspaceKey { get; init; } = null;
    public bool HideEmptySessions { get; init; } = true;
    public bool GroupSubagents { get; init; } = true;
    public string? SearchQuery { get; init; } = null;
}

public sealed record WorkspaceOption(string Key, string Label);

public sealed record ProviderMetricSlice(
    TokenProviderKind Provider,
    long InputTokens,
    long ThinkingTokens,
    long OutputTokens,
    long CacheTokens,
    int TurnCount,
    double CostUsd)
{
    public long TotalTokens => InputTokens + ThinkingTokens + OutputTokens + CacheTokens;

    public double GetMetricValue(ChartMetricKind metric) => metric switch
    {
        ChartMetricKind.InputTokens => InputTokens,
        ChartMetricKind.ThinkingTokens => ThinkingTokens,
        ChartMetricKind.OutputTokens => OutputTokens,
        ChartMetricKind.CacheTokens => CacheTokens,
        ChartMetricKind.TurnCount => TurnCount,
        ChartMetricKind.CostUsd => CostUsd,
        _ => TotalTokens,
    };
}

public sealed record ProviderUsageRow(
    TokenProviderKind Provider,
    string DisplayName,
    int SessionCount,
    int TurnCount,
    long InputTokens,
    long ThinkingTokens,
    long OutputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    long TotalTokens,
    double CostUsd,
    double SharePercent,
    double CostSharePercent,
    double CacheHitPercent,
    bool HasSpeedData = false)
{
    public long CacheTokens => CacheReadTokens + CacheWriteTokens;
}

public sealed record ChartBucketPoint(
    DateTime BucketStartLocal,
    string AxisLabel,
    string TooltipTitle,
    long InputTokens,
    long ThinkingTokens,
    long OutputTokens,
    long CacheTokens,
    int TurnCount,
    double CostUsd,
    long TtftMs = 0,
    long StreamDurationMs = 0,
    int TimedCallCount = 0,
    long TimedGeneratedTokens = 0,
    TokenProviderKind Provider = TokenProviderKind.Antigravity,
    IReadOnlyList<ProviderMetricSlice>? ProviderBreakdown = null)
{
    public long TotalTokens => InputTokens + ThinkingTokens + OutputTokens + CacheTokens;
    public double TokensPerSecond => TokenUsageAggregator.ComputeStreamTokensPerSec(TimedGeneratedTokens, StreamDurationMs);
    public double E2ETokensPerSecond => TokenUsageAggregator.ComputeE2ETokensPerSec(TimedGeneratedTokens, TtftMs, StreamDurationMs);
    public double AvgTtftSeconds => TokenUsageAggregator.ComputeAvgTtftSeconds(TtftMs, TimedCallCount);
    public IReadOnlyList<ProviderMetricSlice> Providers => ProviderBreakdown ?? Array.Empty<ProviderMetricSlice>();

    public double GetMetricValue(ChartMetricKind metric) => metric switch
    {
        ChartMetricKind.InputTokens => InputTokens,
        ChartMetricKind.ThinkingTokens => ThinkingTokens,
        ChartMetricKind.OutputTokens => OutputTokens,
        ChartMetricKind.CacheTokens => CacheTokens,
        ChartMetricKind.TurnCount => TurnCount,
        ChartMetricKind.CostUsd => CostUsd,
        ChartMetricKind.TokensPerSecond => TokensPerSecond,
        ChartMetricKind.AvgTtftSeconds => AvgTtftSeconds,
        _ => TotalTokens,
    };
}

public sealed record HeatmapDayCell(
    DateTime DateLocal,
    int WeekIndex,
    int DayOfWeekIndex,
    bool IsOutOfRange,
    long TotalTokens,
    int TurnCount,
    double CostUsd,
    int IntensityLevel,
    double TokensPerSecond = 0.0,
    double AvgTtftSeconds = 0.0,
    TokenProviderKind? DominantProvider = null,
    IReadOnlyList<ProviderMetricSlice>? ProviderBreakdown = null)
{
    public IReadOnlyList<ProviderMetricSlice> Providers => ProviderBreakdown ?? Array.Empty<ProviderMetricSlice>();
}

public sealed record HeatmapSummary(
    int ActiveDaysCount,
    int TotalWeeks,
    DateTime? PeakDateLocal,
    long PeakDayTokens,
    IReadOnlyList<HeatmapDayCell> Cells);

public sealed record ModelUsageRow(
    string ModelDisplayName,
    string ProviderName,
    int SessionCount,
    int TurnCount,
    long InputTokens,
    long ThinkingTokens,
    long OutputTokens,
    long CacheTokens,
    long TotalTokens,
    double CostUsd,
    double SharePercent,
    double TokensPerSecond = 0.0,
    double E2ETokensPerSecond = 0.0,
    double AvgTtftSeconds = 0.0,
    long StreamDurationMs = 0,
    long TtftMs = 0,
    double CacheHitPercent = 0.0);

public sealed record WorkspaceUsageRow(
    string Key,
    string Name,
    string FullPath,
    int SessionCount,
    int TurnCount,
    long InputTokens,
    long ThinkingTokens,
    long OutputTokens,
    long CacheTokens,
    long TotalTokens,
    double CostUsd,
    double SharePercent,
    double CacheHitPercent = 0.0,
    IReadOnlyList<ProviderMetricSlice>? ProviderBreakdown = null)
{
    public IReadOnlyList<ProviderMetricSlice> Providers => ProviderBreakdown ?? Array.Empty<ProviderMetricSlice>();
}

public sealed record SurfaceUsageRow(
    SessionSurfaceKind Surface,
    string Label,
    int SessionCount,
    int TurnCount,
    long InputTokens,
    long ThinkingTokens,
    long OutputTokens,
    long CacheTokens,
    long TotalTokens,
    double CostUsd,
    double SharePercent);

public sealed record SessionModelBreakdownRow(
    string ModelDisplayName,
    int TurnCount,
    long InputTokens,
    long ThinkingTokens,
    long OutputTokens,
    long CacheTokens,
    long TotalTokens,
    double CostUsd,
    double SharePercent,
    double TokensPerSecond = 0.0,
    double E2ETokensPerSecond = 0.0,
    double AvgTtftSeconds = 0.0,
    long TtftMs = 0,
    long StreamDurationMs = 0,
    int TimedCallCount = 0,
    long TimedGeneratedTokens = 0,
    TokenProviderKind Provider = TokenProviderKind.Antigravity);

public sealed record SessionUsageRow(
    string ConversationId,
    string ShortId,
    string Title,
    string WorkspaceKey,
    string WorkspaceName,
    string WorkspacePath,
    SessionSurfaceKind Surface,
    string SurfaceLabel,
    SessionDataState DataState,
    string? AgentName,
    string? ParentConversationId,
    int StepCount,
    string PrimaryModelLabel,
    string ModelsTooltip,
    int TurnCount,
    long InputTokens,
    long ThinkingTokens,
    long OutputTokens,
    long CacheTokens,
    long TotalTokens,
    double CacheHitPercent,
    double CostUsd,
    long CreatedAtMs,
    long UpdatedAtMs,
    IReadOnlyList<SessionModelBreakdownRow> ModelBreakdowns,
    long CacheReadTokens = 0,
    int OwnTurnCount = 0,
    long OwnTotalTokens = 0,
    double OwnCostUsd = 0.0,
    IReadOnlyList<SessionUsageRow>? Children = null,
    double TokensPerSecond = 0.0,
    double E2ETokensPerSecond = 0.0,
    double AvgTtftSeconds = 0.0,
    long TtftMs = 0,
    long StreamDurationMs = 0,
    int TimedCallCount = 0,
    long TimedGeneratedTokens = 0,
    TokenProviderKind Provider = TokenProviderKind.Antigravity)
{
    public IReadOnlyList<SessionUsageRow> ChildSessions => Children ?? Array.Empty<SessionUsageRow>();
    public int ChildCount => ChildSessions.Count;
}

public sealed record TokenDashboardSnapshot(
    TokenScanReport Scan,
    TokenDashboardFilter AppliedFilter,
    long TotalTokens,
    long InputTokens,
    long ThinkingTokens,
    long OutputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    double CacheHitPercent,
    int MatchingSessionCount,
    int TotalTurnCount,
    int ActiveDaysCount,
    long AvgTokensPerActiveDay,
    double TotalCostUsd,
    double AvgCostPerTurnUsd,
    IReadOnlyList<string> AvailableModels,
    IReadOnlyList<WorkspaceOption> AvailableWorkspaces,
    IReadOnlyList<ChartBucketPoint> ChartPoints,
    HeatmapSummary Heatmap,
    IReadOnlyList<ModelUsageRow> Models,
    IReadOnlyList<WorkspaceUsageRow> Workspaces,
    IReadOnlyList<SurfaceUsageRow> Surfaces,
    int TotalSessionsBeforeSearch,
    IReadOnlyList<SessionUsageRow> Sessions,
    double AvgTokensPerSecond = 0.0,
    double AvgE2ETokensPerSecond = 0.0,
    double AvgTtftSeconds = 0.0,
    long TotalStreamDurationMs = 0,
    long TotalTtftMs = 0,
    double CacheSavingsUsd = 0.0,
    IReadOnlyList<ProviderUsageRow>? ProviderRows = null)
{
    public IReadOnlyList<ProviderUsageRow> Providers => ProviderRows ?? Array.Empty<ProviderUsageRow>();
}

public static class TokenUsageAggregator
{
    public static IReadOnlyList<ProviderMetricSlice> OrderProviderSlicesDescending(
        IReadOnlyList<ProviderMetricSlice> slices,
        ChartMetricKind metric = ChartMetricKind.TotalTokens)
    {
        if (slices.Count <= 1)
            return slices;

        var sortMetric = metric is ChartMetricKind.TokensPerSecond or ChartMetricKind.AvgTtftSeconds
            ? ChartMetricKind.TotalTokens
            : metric;

        return slices
            .OrderByDescending(s => s.GetMetricValue(sortMetric))
            .ThenByDescending(s => s.TotalTokens)
            .ThenByDescending(s => s.CostUsd)
            .ThenBy(s => (int)s.Provider)
            .ToList();
    }
    public static double ComputeStreamTokensPerSec(long timedGeneratedTokens, long streamDurationMs) =>
        streamDurationMs > 0 && timedGeneratedTokens > 0
            ? (timedGeneratedTokens * 1000.0) / streamDurationMs
            : 0.0;

    public static double ComputeE2ETokensPerSec(long timedGeneratedTokens, long ttftMs, long streamDurationMs)
    {
        long totalMs = ttftMs + streamDurationMs;
        return totalMs > 0 && timedGeneratedTokens > 0
            ? (timedGeneratedTokens * 1000.0) / totalMs
            : 0.0;
    }

    public static double ComputeAvgTtftSeconds(long ttftMs, int timedCallCount) =>
        timedCallCount > 0 && ttftMs > 0
            ? (ttftMs / 1000.0) / timedCallCount
            : 0.0;
    public static string GetSurfaceLabel(SessionSurfaceKind surface) =>
        GetSurfaceLabel(surface, provider: null);

    public static string GetSurfaceLabel(SessionSurfaceKind surface, TokenProviderKind? provider) => surface switch
    {
        SessionSurfaceKind.VsCode => "VS Code",
        SessionSurfaceKind.Cli => provider switch
        {
            TokenProviderKind.Antigravity => "CLI (agy)",
            TokenProviderKind.Codex => "CLI (codex)",
            TokenProviderKind.Claude => "CLI (claude)",
            TokenProviderKind.Pi => "CLI (pi)",
            _ => "CLI",
        },
        SessionSurfaceKind.T3 => "T3 Code",
        SessionSurfaceKind.Subagent => "Субагент",
        SessionSurfaceKind.Swarm => "Рой (Swarm)",
        _ => "Другое",
    };

    public static string GetWorkspaceKey(SessionUsageEntry s) =>
        !string.IsNullOrWhiteSpace(s.WorkspacePath) ? s.WorkspacePath : s.WorkspaceName;

    public static (string DisplayName, bool IsWorktree) FormatWorkspaceDisplay(string name, string fullPath)
    {
        if (!string.IsNullOrWhiteSpace(fullPath))
        {
            string[] segments = fullPath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < segments.Length; i++)
            {
                if (!segments[i].Equals("worktrees", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (i + 2 < segments.Length)
                {
                    bool isT3Worktree = (i > 0 && segments[i - 1].Equals(".t3", StringComparison.OrdinalIgnoreCase))
                        || segments[^1].StartsWith("t3-", StringComparison.OrdinalIgnoreCase);
                    if (isT3Worktree)
                        return (segments[i + 1], true);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(name))
            return (name, false);

        if (!string.IsNullOrWhiteSpace(fullPath))
        {
            string[] tail = fullPath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (tail.Length > 0)
                return (tail[^1], false);
        }

        return (fullPath ?? string.Empty, false);
    }

    public static TokenDashboardSnapshot Build(
        TokenScanReport scan,
        TokenDashboardFilter filter,
        DateTimeOffset? nowOverride = null)
    {
        var nowLocal = (nowOverride ?? DateTimeOffset.Now).ToLocalTime();
        long cutoffMs = 0;
        long upperBoundExclusiveMs = long.MaxValue;
        DateTime windowStartLocalDate = nowLocal.Date;

        DateTime? specificDay = filter.SpecificDayLocal?.Date;
        if (specificDay.HasValue)
        {
            windowStartLocalDate = specificDay.Value;
            var dayStartDto = new DateTimeOffset(specificDay.Value, TimeZoneInfo.Local.GetUtcOffset(specificDay.Value));
            var nextDay = specificDay.Value.AddDays(1);
            var dayEndDto = new DateTimeOffset(nextDay, TimeZoneInfo.Local.GetUtcOffset(nextDay));
            cutoffMs = dayStartDto.ToUnixTimeMilliseconds();
            upperBoundExclusiveMs = dayEndDto.ToUnixTimeMilliseconds();
        }
        else if (filter.PeriodDays is { } days && days > 0)
        {
            windowStartLocalDate = nowLocal.Date.AddDays(-(days - 1));
            var startOffset = new DateTimeOffset(windowStartLocalDate, TimeZoneInfo.Local.GetUtcOffset(windowStartLocalDate));
            cutoffMs = startOffset.ToUnixTimeMilliseconds();
        }

        // 365-day heatmap cutoff (always last 365 calendar days ending todayLocal)
        DateTime heatmapStartDate = nowLocal.Date.AddDays(-364);
        var heatmapStartDto = new DateTimeOffset(heatmapStartDate, TimeZoneInfo.Local.GetUtcOffset(heatmapStartDate));
        long heatmapCutoffMs = heatmapStartDto.ToUnixTimeMilliseconds();
        var heatmapDailyAcc = new Dictionary<DateTime, HeatmapDailyAcc>();

        // Collect available filter choices across period
        long dropdownCutoffMs = 0;
        if (filter.PeriodDays is { } pDaysDropdown && pDaysDropdown > 0)
        {
            var dStart = nowLocal.Date.AddDays(-(pDaysDropdown - 1));
            dropdownCutoffMs = new DateTimeOffset(dStart, TimeZoneInfo.Local.GetUtcOffset(dStart)).ToUnixTimeMilliseconds();
        }

        var modelSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var workspaceMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var s in scan.Sessions)
        {
            if (filter.Provider.HasValue && s.Provider != filter.Provider.Value)
                continue;

            bool anyInDropdownWindow = false;
            foreach (var b in s.Buckets)
            {
                if (dropdownCutoffMs <= 0 || b.TimestampMs >= dropdownCutoffMs)
                {
                    anyInDropdownWindow = true;
                    modelSet.Add(b.ModelDisplayName);
                }
            }

            if (anyInDropdownWindow || (!filter.HideEmptySessions && (dropdownCutoffMs <= 0 || s.LastModifiedAtMs >= dropdownCutoffMs)))
            {
                var wk = GetWorkspaceKey(s);
                if (!workspaceMap.ContainsKey(wk))
                    workspaceMap[wk] = s.WorkspaceName;
            }
        }

        var availableModels = modelSet.OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToList();
        var availableWorkspaces = workspaceMap
            .Select(kv => new WorkspaceOption(kv.Key, kv.Value))
            .OrderBy(w => w.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(w => w.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Effective chart granularity: if a single day is selected via heatmap, zoom into hourly!
        var effectiveGranularity = specificDay.HasValue ? ChartGranularity.ByHour : filter.Granularity;

        long totalIn = 0, totalThink = 0, totalOut = 0, totalCacheR = 0, totalCacheW = 0;
        long totalTtftMs = 0, totalStreamMs = 0, totalTimedGenTokens = 0;
        int totalTurns = 0, totalTimedCalls = 0;
        double totalCost = 0.0;
        double totalCacheSavingsUsd = 0.0;
        int matchingSessionsCount = 0;

        var activeDays = new HashSet<DateTime>();
        var modelAggs = new Dictionary<string, ModelAccumulator>(StringComparer.OrdinalIgnoreCase);
        var workspaceAggs = new Dictionary<string, WorkspaceAccumulator>(StringComparer.OrdinalIgnoreCase);
        var providerAggs = new Dictionary<TokenProviderKind, ProviderAccumulator>();
        var surfaceAggs = new Dictionary<SessionSurfaceKind, SurfaceAccumulator>
        {
            [SessionSurfaceKind.VsCode] = new(),
            [SessionSurfaceKind.Cli] = new(),
            [SessionSurfaceKind.T3] = new(),
            [SessionSurfaceKind.Subagent] = new(),
            [SessionSurfaceKind.Swarm] = new(),
        };

        var chartBuckets = new Dictionary<DateTime, ChartAccumulator>();
        DateTime? earliestBucketLocal = null;
        var sessionRowsAll = new List<SessionUsageRow>();

        foreach (var s in scan.Sessions)
        {
            if (filter.Provider.HasValue && s.Provider != filter.Provider.Value)
                continue;

            if (filter.Surface.HasValue && s.Surface != filter.Surface.Value)
                continue;

            var wkKey = GetWorkspaceKey(s);
            if (!string.IsNullOrWhiteSpace(filter.WorkspaceKey)
                && !string.Equals(wkKey, filter.WorkspaceKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            long sIn = 0, sThink = 0, sOut = 0, sCacheR = 0, sCacheW = 0;
            long sTtftMs = 0, sStreamMs = 0, sTimedGenTokens = 0;
            int sTurns = 0, sTimedCalls = 0;
            double sCost = 0.0;
            long sLatestBucketMs = 0;
            var perSessionModels = new Dictionary<string, SessionModelAcc>(StringComparer.OrdinalIgnoreCase);

            foreach (var b in s.Buckets)
            {
                if (!string.IsNullOrWhiteSpace(filter.ModelDisplayName)
                    && !string.Equals(b.ModelDisplayName, filter.ModelDisplayName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                long effectiveTs = b.TimestampMs > 0 ? b.TimestampMs : s.LastModifiedAtMs;
                var (bCost, bCacheSavings) = b.RecordedCostUsd.HasValue
                    ? (Math.Max(0.0, b.RecordedCostUsd.Value), Math.Max(0.0, b.RecordedCacheSavingsUsd ?? 0.0))
                    : TokenPricing.EstimateCostAndSavingsUsd(
                        b.ModelDisplayName,
                        b.ProviderName,
                        b.InputTokens,
                        b.ThinkingTokens,
                        b.OutputTokens,
                        b.CacheReadTokens,
                        b.CacheWriteTokens,
                        timestampMs: effectiveTs > 0 ? effectiveTs : null);

                // Always feed 365-day heatmap (independent of PeriodDays / SpecificDayLocal)
                if (effectiveTs >= heatmapCutoffMs)
                {
                    var hmDate = DateTimeOffset.FromUnixTimeMilliseconds(effectiveTs).ToLocalTime().Date;
                    if (hmDate <= nowLocal.Date)
                    {
                        if (!heatmapDailyAcc.TryGetValue(hmDate, out var curHm))
                        {
                            curHm = new HeatmapDailyAcc();
                            heatmapDailyAcc[hmDate] = curHm;
                        }
                        curHm.Tokens += b.TotalTokens;
                        curHm.Turns += b.CallCount;
                        curHm.Cost += bCost;
                        curHm.TtftMs += b.TtftMs;
                        curHm.StreamDurationMs += b.StreamDurationMs;
                        curHm.TimedCallCount += b.TimedCallCount;
                        curHm.TimedGeneratedTokens += b.TimedGeneratedTokens;
                        curHm.AddProvider(s.Provider, b.InputTokens, b.ThinkingTokens, b.OutputTokens, b.TotalCacheTokens, b.CallCount, bCost);
                    }
                }

                // Period / SpecificDay window check
                if (cutoffMs > 0 && effectiveTs < cutoffMs)
                    continue;
                if (effectiveTs >= upperBoundExclusiveMs)
                    continue;

                sIn += b.InputTokens;
                sThink += b.ThinkingTokens;
                sOut += b.OutputTokens;
                sCacheR += b.CacheReadTokens;
                sCacheW += b.CacheWriteTokens;
                sTurns += b.CallCount;
                sCost += bCost;
                totalCacheSavingsUsd += bCacheSavings;
                sTtftMs += b.TtftMs;
                sStreamMs += b.StreamDurationMs;
                sTimedCalls += b.TimedCallCount;
                sTimedGenTokens += b.TimedGeneratedTokens;
                if (b.TimestampMs > sLatestBucketMs)
                    sLatestBucketMs = b.TimestampMs;

                if (!perSessionModels.TryGetValue(b.ModelDisplayName, out var sma))
                {
                    sma = new SessionModelAcc(b.ModelDisplayName);
                    perSessionModels[b.ModelDisplayName] = sma;
                }
                sma.TurnCount += b.CallCount;
                sma.InputTokens += b.InputTokens;
                sma.ThinkingTokens += b.ThinkingTokens;
                sma.OutputTokens += b.OutputTokens;
                sma.CacheTokens += b.TotalCacheTokens;
                sma.CostUsd += bCost;
                sma.TtftMs += b.TtftMs;
                sma.StreamDurationMs += b.StreamDurationMs;
                sma.TimedCallCount += b.TimedCallCount;
                sma.TimedGeneratedTokens += b.TimedGeneratedTokens;

                // Model accumulator
                if (!modelAggs.TryGetValue(b.ModelDisplayName, out var ma))
                {
                    ma = new ModelAccumulator(b.ModelDisplayName, b.ProviderName);
                    modelAggs[b.ModelDisplayName] = ma;
                }
                ma.SessionIds.Add(s.ConversationId);
                ma.TurnCount += b.CallCount;
                ma.InputTokens += b.InputTokens;
                ma.ThinkingTokens += b.ThinkingTokens;
                ma.OutputTokens += b.OutputTokens;
                ma.CacheTokens += b.TotalCacheTokens;
                ma.CacheReadTokens += b.CacheReadTokens;
                ma.CostUsd += bCost;
                ma.TtftMs += b.TtftMs;
                ma.StreamDurationMs += b.StreamDurationMs;
                ma.TimedCallCount += b.TimedCallCount;
                ma.TimedGeneratedTokens += b.TimedGeneratedTokens;

                if (effectiveTs > 0)
                {
                    var localDt = DateTimeOffset.FromUnixTimeMilliseconds(effectiveTs).ToLocalTime().DateTime;
                    activeDays.Add(localDt.Date);

                    var chartKey = effectiveGranularity == ChartGranularity.ByHour
                        ? new DateTime(localDt.Year, localDt.Month, localDt.Day, localDt.Hour, 0, 0)
                        : localDt.Date;

                    if (earliestBucketLocal is null || chartKey < earliestBucketLocal.Value)
                        earliestBucketLocal = chartKey;

                    if (!chartBuckets.TryGetValue(chartKey, out var ca))
                    {
                        ca = new ChartAccumulator();
                        chartBuckets[chartKey] = ca;
                    }
                    ca.InputTokens += b.InputTokens;
                    ca.ThinkingTokens += b.ThinkingTokens;
                    ca.OutputTokens += b.OutputTokens;
                    ca.CacheTokens += b.TotalCacheTokens;
                    ca.TurnCount += b.CallCount;
                    ca.CostUsd += bCost;
                    ca.TtftMs += b.TtftMs;
                    ca.StreamDurationMs += b.StreamDurationMs;
                    ca.TimedCallCount += b.TimedCallCount;
                    ca.TimedGeneratedTokens += b.TimedGeneratedTokens;
                    ca.AddProvider(s.Provider, b.InputTokens, b.ThinkingTokens, b.OutputTokens, b.TotalCacheTokens, b.CallCount, bCost);
                }
            }

            bool hasTurns = sTurns > 0;
            if (!hasTurns)
            {
                if (filter.HideEmptySessions)
                    continue;
                if (!string.IsNullOrWhiteSpace(filter.ModelDisplayName))
                    continue;
                if (cutoffMs > 0 && s.LastModifiedAtMs < cutoffMs)
                    continue;
                if (s.LastModifiedAtMs >= upperBoundExclusiveMs)
                    continue;
            }

            matchingSessionsCount++;
            totalIn += sIn;
            totalThink += sThink;
            totalOut += sOut;
            totalCacheR += sCacheR;
            totalCacheW += sCacheW;
            totalTurns += sTurns;
            totalCost += sCost;
            totalTtftMs += sTtftMs;
            totalStreamMs += sStreamMs;
            totalTimedCalls += sTimedCalls;
            totalTimedGenTokens += sTimedGenTokens;

            long sTotalCache = sCacheR + sCacheW;
            long sTotalTokens = sIn + sThink + sOut + sTotalCache;
            long sPromptDenom = sCacheR + sIn + sCacheW;
            double sCacheHit = sPromptDenom > 0 ? (sCacheR * 100.0) / sPromptDenom : 0.0;

            // Workspace accumulator
            if (!workspaceAggs.TryGetValue(wkKey, out var wa))
            {
                wa = new WorkspaceAccumulator(wkKey, s.WorkspaceName, s.WorkspacePath);
                workspaceAggs[wkKey] = wa;
            }
            wa.SessionCount++;
            wa.TurnCount += sTurns;
            wa.InputTokens += sIn;
            wa.ThinkingTokens += sThink;
            wa.OutputTokens += sOut;
            wa.CacheTokens += sTotalCache;
            wa.CacheReadTokens += sCacheR;
            wa.CostUsd += sCost;
            wa.AddProvider(s.Provider, sIn, sThink, sOut, sTotalCache, sTurns, sCost);

            // Provider accumulator
            if (!providerAggs.TryGetValue(s.Provider, out var pa))
            {
                pa = new ProviderAccumulator(s.Provider);
                providerAggs[s.Provider] = pa;
            }
            pa.SessionCount++;
            pa.TurnCount += sTurns;
            pa.InputTokens += sIn;
            pa.ThinkingTokens += sThink;
            pa.OutputTokens += sOut;
            pa.CacheReadTokens += sCacheR;
            pa.CacheWriteTokens += sCacheW;
            pa.CostUsd += sCost;
            if (sStreamMs > 0 && sTimedGenTokens > 0)
                pa.HasSpeedData = true;

            // Surface accumulator
            var sa = surfaceAggs[s.Surface];
            sa.SessionCount++;
            sa.TurnCount += sTurns;
            sa.InputTokens += sIn;
            sa.ThinkingTokens += sThink;
            sa.OutputTokens += sOut;
            sa.CacheTokens += sTotalCache;
            sa.CostUsd += sCost;

            var modelBreakdowns = perSessionModels.Values
                .Select(x =>
                {
                    long mt = x.InputTokens + x.ThinkingTokens + x.OutputTokens + x.CacheTokens;
                    double mpct = sTotalTokens > 0 ? (mt * 100.0) / sTotalTokens : 0.0;
                    return new SessionModelBreakdownRow(
                        ModelDisplayName: x.ModelDisplayName,
                        TurnCount: x.TurnCount,
                        InputTokens: x.InputTokens,
                        ThinkingTokens: x.ThinkingTokens,
                        OutputTokens: x.OutputTokens,
                        CacheTokens: x.CacheTokens,
                        TotalTokens: mt,
                        CostUsd: x.CostUsd,
                        SharePercent: mpct,
                        TokensPerSecond: ComputeStreamTokensPerSec(x.TimedGeneratedTokens, x.StreamDurationMs),
                        E2ETokensPerSecond: ComputeE2ETokensPerSec(x.TimedGeneratedTokens, x.TtftMs, x.StreamDurationMs),
                        AvgTtftSeconds: ComputeAvgTtftSeconds(x.TtftMs, x.TimedCallCount),
                        TtftMs: x.TtftMs,
                        StreamDurationMs: x.StreamDurationMs,
                        TimedCallCount: x.TimedCallCount,
                        TimedGeneratedTokens: x.TimedGeneratedTokens);
                })
                .OrderByDescending(x => x.TotalTokens)
                .ThenBy(x => x.ModelDisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var (primaryModelLabel, modelsTooltip) = FormatSessionModels(modelBreakdowns, s.DataState);
            long updatedMs = Math.Max(s.LastModifiedAtMs, sLatestBucketMs);

            sessionRowsAll.Add(new SessionUsageRow(
                ConversationId: s.ConversationId,
                ShortId: TokenUsageScanner.ShortConversationId(s.ConversationId),
                Title: s.Title,
                WorkspaceKey: wkKey,
                WorkspaceName: s.WorkspaceName,
                WorkspacePath: s.WorkspacePath,
                Surface: s.Surface,
                SurfaceLabel: GetSurfaceLabel(s.Surface, s.Provider),
                DataState: s.DataState,
                AgentName: s.AgentName,
                ParentConversationId: s.ParentConversationId,
                StepCount: s.StepCount,
                PrimaryModelLabel: primaryModelLabel,
                ModelsTooltip: modelsTooltip,
                TurnCount: sTurns,
                InputTokens: sIn,
                ThinkingTokens: sThink,
                OutputTokens: sOut,
                CacheTokens: sTotalCache,
                TotalTokens: sTotalTokens,
                CacheHitPercent: sCacheHit,
                CostUsd: sCost,
                CreatedAtMs: s.CreatedAtMs,
                UpdatedAtMs: updatedMs,
                ModelBreakdowns: modelBreakdowns,
                CacheReadTokens: sCacheR,
                OwnTurnCount: sTurns,
                OwnTotalTokens: sTotalTokens,
                OwnCostUsd: sCost,
                TokensPerSecond: ComputeStreamTokensPerSec(sTimedGenTokens, sStreamMs),
                E2ETokensPerSecond: ComputeE2ETokensPerSec(sTimedGenTokens, sTtftMs, sStreamMs),
                AvgTtftSeconds: ComputeAvgTtftSeconds(sTtftMs, sTimedCalls),
                TtftMs: sTtftMs,
                StreamDurationMs: sStreamMs,
                TimedCallCount: sTimedCalls,
                TimedGeneratedTokens: sTimedGenTokens,
                Provider: s.Provider));
        }

        long grandTotalTokens = totalIn + totalThink + totalOut + totalCacheR + totalCacheW;
        long grandPromptDenom = totalCacheR + totalIn + totalCacheW;
        double grandCacheHitPct = grandPromptDenom > 0 ? (totalCacheR * 100.0) / grandPromptDenom : 0.0;
        double avgCostPerTurn = totalTurns > 0 ? totalCost / totalTurns : 0.0;
        double avgTokPerSec = ComputeStreamTokensPerSec(totalTimedGenTokens, totalStreamMs);
        double avgE2ETokPerSec = ComputeE2ETokensPerSec(totalTimedGenTokens, totalTtftMs, totalStreamMs);
        double avgTtftSec = ComputeAvgTtftSeconds(totalTtftMs, totalTimedCalls);

        var modelRows = modelAggs.Values
            .Select(m =>
            {
                long tot = m.InputTokens + m.ThinkingTokens + m.OutputTokens + m.CacheTokens;
                double pct = grandTotalTokens > 0 ? (tot * 100.0) / grandTotalTokens : 0.0;
                long promptDenom = m.InputTokens + m.CacheTokens;
                double cacheHitPct = promptDenom > 0 ? (m.CacheReadTokens * 100.0) / promptDenom : 0.0;
                return new ModelUsageRow(
                    ModelDisplayName: m.DisplayName,
                    ProviderName: m.ProviderName,
                    SessionCount: m.SessionIds.Count,
                    TurnCount: m.TurnCount,
                    InputTokens: m.InputTokens,
                    ThinkingTokens: m.ThinkingTokens,
                    OutputTokens: m.OutputTokens,
                    CacheTokens: m.CacheTokens,
                    TotalTokens: tot,
                    CostUsd: m.CostUsd,
                    SharePercent: pct,
                    TokensPerSecond: ComputeStreamTokensPerSec(m.TimedGeneratedTokens, m.StreamDurationMs),
                    E2ETokensPerSecond: ComputeE2ETokensPerSec(m.TimedGeneratedTokens, m.TtftMs, m.StreamDurationMs),
                    AvgTtftSeconds: ComputeAvgTtftSeconds(m.TtftMs, m.TimedCallCount),
                    StreamDurationMs: m.StreamDurationMs,
                    TtftMs: m.TtftMs,
                    CacheHitPercent: cacheHitPct);
            })
            .OrderByDescending(m => m.TotalTokens)
            .ThenByDescending(m => m.TurnCount)
            .ThenBy(m => m.ModelDisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var workspaceRows = workspaceAggs.Values
            .Select(w =>
            {
                long tot = w.InputTokens + w.ThinkingTokens + w.OutputTokens + w.CacheTokens;
                double pct = grandTotalTokens > 0 ? (tot * 100.0) / grandTotalTokens : 0.0;
                long promptDenom = w.InputTokens + w.CacheTokens;
                double cacheHitPct = promptDenom > 0 ? (w.CacheReadTokens * 100.0) / promptDenom : 0.0;
                return new WorkspaceUsageRow(
                    Key: w.Key,
                    Name: w.Name,
                    FullPath: w.FullPath,
                    SessionCount: w.SessionCount,
                    TurnCount: w.TurnCount,
                    InputTokens: w.InputTokens,
                    ThinkingTokens: w.ThinkingTokens,
                    OutputTokens: w.OutputTokens,
                    CacheTokens: w.CacheTokens,
                    TotalTokens: tot,
                    CostUsd: w.CostUsd,
                    SharePercent: pct,
                    CacheHitPercent: cacheHitPct,
                    ProviderBreakdown: BuildProviderSlices(w.ProviderMap));
            })
            .OrderByDescending(w => w.TotalTokens)
            .ThenByDescending(w => w.SessionCount)
            .ThenBy(w => w.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var providerRows = providerAggs.Values
            .Select(p =>
            {
                long cacheTot = p.CacheReadTokens + p.CacheWriteTokens;
                long tot = p.InputTokens + p.ThinkingTokens + p.OutputTokens + cacheTot;
                double sharePct = grandTotalTokens > 0 ? (tot * 100.0) / grandTotalTokens : 0.0;
                double costSharePct = totalCost > 0 ? (p.CostUsd * 100.0) / totalCost : 0.0;
                long promptDenom = p.InputTokens + cacheTot;
                double cacheHitPct = promptDenom > 0 ? (p.CacheReadTokens * 100.0) / promptDenom : 0.0;
                return new ProviderUsageRow(
                    Provider: p.Provider,
                    DisplayName: TokenUsageProviderCatalog.GetDescriptor(p.Provider).DisplayName,
                    SessionCount: p.SessionCount,
                    TurnCount: p.TurnCount,
                    InputTokens: p.InputTokens,
                    ThinkingTokens: p.ThinkingTokens,
                    OutputTokens: p.OutputTokens,
                    CacheReadTokens: p.CacheReadTokens,
                    CacheWriteTokens: p.CacheWriteTokens,
                    TotalTokens: tot,
                    CostUsd: p.CostUsd,
                    SharePercent: sharePct,
                    CostSharePercent: costSharePct,
                    CacheHitPercent: cacheHitPct,
                    HasSpeedData: p.HasSpeedData);
            })
            .Where(p => p.TotalTokens > 0 || p.SessionCount > 0)
            .OrderByDescending(p => p.TotalTokens)
            .ThenByDescending(p => p.CostUsd)
            .ThenByDescending(p => p.SessionCount)
            .ThenBy(p => (int)p.Provider)
            .ToList();

        var orderedSurfaces = new[]
        {
            SessionSurfaceKind.VsCode,
            SessionSurfaceKind.Cli,
            SessionSurfaceKind.T3,
            SessionSurfaceKind.Subagent,
            SessionSurfaceKind.Swarm,
        };
        var surfaceRows = orderedSurfaces
            .Select(sk =>
            {
                var sa = surfaceAggs[sk];
                long tot = sa.InputTokens + sa.ThinkingTokens + sa.OutputTokens + sa.CacheTokens;
                double pct = grandTotalTokens > 0 ? (tot * 100.0) / grandTotalTokens : 0.0;
                return new SurfaceUsageRow(
                    Surface: sk,
                    Label: GetSurfaceLabel(sk, filter.Provider),
                    SessionCount: sa.SessionCount,
                    TurnCount: sa.TurnCount,
                    InputTokens: sa.InputTokens,
                    ThinkingTokens: sa.ThinkingTokens,
                    OutputTokens: sa.OutputTokens,
                    CacheTokens: sa.CacheTokens,
                    TotalTokens: tot,
                    CostUsd: sa.CostUsd,
                    SharePercent: pct);
            })
            .ToList();

        bool shouldGroup = filter.GroupSubagents
            && filter.Surface is not (SessionSurfaceKind.Subagent or SessionSurfaceKind.Swarm);
        var displayedSessions = shouldGroup
            ? GroupSubagentSessions(sessionRowsAll)
            : sessionRowsAll;

        displayedSessions.Sort((a, b) => b.UpdatedAtMs.CompareTo(a.UpdatedAtMs));
        int totalBeforeSearch = displayedSessions.Count;

        IReadOnlyList<SessionUsageRow> filteredSessions = displayedSessions;
        if (!string.IsNullOrWhiteSpace(filter.SearchQuery))
        {
            var q = filter.SearchQuery!.Trim();
            filteredSessions = displayedSessions
                .Where(r => MatchesSearch(r, q) || r.ChildSessions.Any(c => MatchesSearch(c, q)))
                .ToList();
        }

        var chartPoints = BuildChartSeries(
            chartBuckets,
            effectiveGranularity,
            filter.PeriodDays,
            specificDay,
            windowStartLocalDate,
            earliestBucketLocal,
            nowLocal.DateTime);

        var heatmap = BuildHeatmap365(heatmapDailyAcc, heatmapStartDate, nowLocal.Date);

        int activeDayCount = activeDays.Count;
        long avgPerActiveDay = activeDayCount > 0 ? grandTotalTokens / activeDayCount : 0;

        return new TokenDashboardSnapshot(
            Scan: scan,
            AppliedFilter: filter,
            TotalTokens: grandTotalTokens,
            InputTokens: totalIn,
            ThinkingTokens: totalThink,
            OutputTokens: totalOut,
            CacheReadTokens: totalCacheR,
            CacheWriteTokens: totalCacheW,
            CacheHitPercent: grandCacheHitPct,
            MatchingSessionCount: matchingSessionsCount,
            TotalTurnCount: totalTurns,
            ActiveDaysCount: activeDayCount,
            AvgTokensPerActiveDay: avgPerActiveDay,
            TotalCostUsd: totalCost,
            AvgCostPerTurnUsd: avgCostPerTurn,
            AvailableModels: availableModels,
            AvailableWorkspaces: availableWorkspaces,
            ChartPoints: chartPoints,
            Heatmap: heatmap,
            Models: modelRows,
            Workspaces: workspaceRows,
            Surfaces: surfaceRows,
            TotalSessionsBeforeSearch: totalBeforeSearch,
            Sessions: filteredSessions,
            AvgTokensPerSecond: avgTokPerSec,
            AvgE2ETokensPerSecond: avgE2ETokPerSec,
            AvgTtftSeconds: avgTtftSec,
            TotalStreamDurationMs: totalStreamMs,
            TotalTtftMs: totalTtftMs,
            CacheSavingsUsd: totalCacheSavingsUsd,
            ProviderRows: providerRows);
    }

    private static bool MatchesSearch(SessionUsageRow r, string q)
    {
        return r.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
            || r.ConversationId.Contains(q, StringComparison.OrdinalIgnoreCase)
            || r.WorkspaceName.Contains(q, StringComparison.OrdinalIgnoreCase)
            || r.WorkspacePath.Contains(q, StringComparison.OrdinalIgnoreCase)
            || r.PrimaryModelLabel.Contains(q, StringComparison.OrdinalIgnoreCase)
            || r.ModelsTooltip.Contains(q, StringComparison.OrdinalIgnoreCase)
            || r.SurfaceLabel.Contains(q, StringComparison.OrdinalIgnoreCase)
            || TokenUsageProviderCatalog.GetDescriptor(r.Provider).DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(r.AgentName) && r.AgentName!.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    private static List<SessionUsageRow> GroupSubagentSessions(List<SessionUsageRow> flatRows)
    {
        if (flatRows.Count <= 1)
            return flatRows;

        var byId = new Dictionary<string, SessionUsageRow>(flatRows.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var row in flatRows)
            byId[row.ConversationId] = row;

        var childrenByRoot = new Dictionary<string, List<SessionUsageRow>>(StringComparer.OrdinalIgnoreCase);
        var attachedChildIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in flatRows)
        {
            if (string.IsNullOrWhiteSpace(row.ParentConversationId))
                continue;

            // Walk ancestor chain with cycle protection to find the highest ancestor present in byId
            string? resolvedRootId = null;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { row.ConversationId };
            var curParentId = row.ParentConversationId;

            while (!string.IsNullOrWhiteSpace(curParentId) && visited.Add(curParentId!))
            {
                if (!byId.TryGetValue(curParentId!, out var parentRow))
                    break;

                resolvedRootId = parentRow.ConversationId;
                curParentId = parentRow.ParentConversationId;
            }

            if (resolvedRootId is null)
                continue;

            if (!childrenByRoot.TryGetValue(resolvedRootId, out var list))
            {
                list = new List<SessionUsageRow>();
                childrenByRoot[resolvedRootId] = list;
            }

            list.Add(row);
            attachedChildIds.Add(row.ConversationId);
        }

        if (attachedChildIds.Count == 0)
            return flatRows;

        var result = new List<SessionUsageRow>(flatRows.Count - attachedChildIds.Count);
        foreach (var row in flatRows)
        {
            if (attachedChildIds.Contains(row.ConversationId))
                continue;

            if (!childrenByRoot.TryGetValue(row.ConversationId, out var children) || children.Count == 0)
            {
                result.Add(row);
                continue;
            }

            children.Sort((a, b) =>
            {
                int cmp = b.TotalTokens.CompareTo(a.TotalTokens);
                return cmp != 0 ? cmp : b.UpdatedAtMs.CompareTo(a.UpdatedAtMs);
            });

            int sumTurns = row.TurnCount;
            int sumSteps = row.StepCount;
            long sumIn = row.InputTokens;
            long sumThink = row.ThinkingTokens;
            long sumOut = row.OutputTokens;
            long sumCache = row.CacheTokens;
            long sumCacheR = row.CacheReadTokens;
            long sumTotal = row.TotalTokens;
            double sumCost = row.CostUsd;
            long maxUpdated = row.UpdatedAtMs;
            long sumTtftMs = row.TtftMs;
            long sumStreamMs = row.StreamDurationMs;
            int sumTimedCalls = row.TimedCallCount;
            long sumTimedGenTokens = row.TimedGeneratedTokens;

            var mergedModels = new Dictionary<string, SessionModelAcc>(StringComparer.OrdinalIgnoreCase);
            void AccumulateModels(IReadOnlyList<SessionModelBreakdownRow> list)
            {
                foreach (var mb in list)
                {
                    if (!mergedModels.TryGetValue(mb.ModelDisplayName, out var acc))
                    {
                        acc = new SessionModelAcc(mb.ModelDisplayName);
                        mergedModels[mb.ModelDisplayName] = acc;
                    }
                    acc.TurnCount += mb.TurnCount;
                    acc.InputTokens += mb.InputTokens;
                    acc.ThinkingTokens += mb.ThinkingTokens;
                    acc.OutputTokens += mb.OutputTokens;
                    acc.CacheTokens += mb.CacheTokens;
                    acc.CostUsd += mb.CostUsd;
                    acc.TtftMs += mb.TtftMs;
                    acc.StreamDurationMs += mb.StreamDurationMs;
                    acc.TimedCallCount += mb.TimedCallCount;
                    acc.TimedGeneratedTokens += mb.TimedGeneratedTokens;
                }
            }

            AccumulateModels(row.ModelBreakdowns);

            foreach (var child in children)
            {
                sumTurns += child.TurnCount;
                sumSteps += child.StepCount;
                sumIn += child.InputTokens;
                sumThink += child.ThinkingTokens;
                sumOut += child.OutputTokens;
                sumCache += child.CacheTokens;
                sumCacheR += child.CacheReadTokens;
                sumTotal += child.TotalTokens;
                sumCost += child.CostUsd;
                sumTtftMs += child.TtftMs;
                sumStreamMs += child.StreamDurationMs;
                sumTimedCalls += child.TimedCallCount;
                sumTimedGenTokens += child.TimedGeneratedTokens;
                if (child.UpdatedAtMs > maxUpdated)
                    maxUpdated = child.UpdatedAtMs;
                AccumulateModels(child.ModelBreakdowns);
            }

            long promptDenom = sumIn + sumCache;
            double mergedCacheHit = promptDenom > 0 ? (sumCacheR * 100.0) / promptDenom : 0.0;

            var mergedBreakdowns = mergedModels.Values
                .Select(x =>
                {
                    long mt = x.InputTokens + x.ThinkingTokens + x.OutputTokens + x.CacheTokens;
                    double mpct = sumTotal > 0 ? (mt * 100.0) / sumTotal : 0.0;
                    return new SessionModelBreakdownRow(
                        ModelDisplayName: x.ModelDisplayName,
                        TurnCount: x.TurnCount,
                        InputTokens: x.InputTokens,
                        ThinkingTokens: x.ThinkingTokens,
                        OutputTokens: x.OutputTokens,
                        CacheTokens: x.CacheTokens,
                        TotalTokens: mt,
                        CostUsd: x.CostUsd,
                        SharePercent: mpct,
                        TokensPerSecond: ComputeStreamTokensPerSec(x.TimedGeneratedTokens, x.StreamDurationMs),
                        E2ETokensPerSecond: ComputeE2ETokensPerSec(x.TimedGeneratedTokens, x.TtftMs, x.StreamDurationMs),
                        AvgTtftSeconds: ComputeAvgTtftSeconds(x.TtftMs, x.TimedCallCount),
                        TtftMs: x.TtftMs,
                        StreamDurationMs: x.StreamDurationMs,
                        TimedCallCount: x.TimedCallCount,
                        TimedGeneratedTokens: x.TimedGeneratedTokens);
                })
                .OrderByDescending(x => x.TotalTokens)
                .ThenBy(x => x.ModelDisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var (primaryLabel, modelsTooltip) = FormatSessionModels(mergedBreakdowns, row.DataState);

            result.Add(row with
            {
                StepCount = sumSteps,
                PrimaryModelLabel = primaryLabel,
                ModelsTooltip = modelsTooltip,
                TurnCount = sumTurns,
                InputTokens = sumIn,
                ThinkingTokens = sumThink,
                OutputTokens = sumOut,
                CacheTokens = sumCache,
                CacheReadTokens = sumCacheR,
                TotalTokens = sumTotal,
                CacheHitPercent = mergedCacheHit,
                CostUsd = sumCost,
                UpdatedAtMs = maxUpdated,
                ModelBreakdowns = mergedBreakdowns,
                Children = children,
                TokensPerSecond = ComputeStreamTokensPerSec(sumTimedGenTokens, sumStreamMs),
                E2ETokensPerSecond = ComputeE2ETokensPerSec(sumTimedGenTokens, sumTtftMs, sumStreamMs),
                AvgTtftSeconds = ComputeAvgTtftSeconds(sumTtftMs, sumTimedCalls),
                TtftMs = sumTtftMs,
                StreamDurationMs = sumStreamMs,
                TimedCallCount = sumTimedCalls,
                TimedGeneratedTokens = sumTimedGenTokens,
            });
        }

        return result;
    }

    private static HeatmapSummary BuildHeatmap365(
        Dictionary<DateTime, HeatmapDailyAcc> dailyMap,
        DateTime startDate,
        DateTime todayDate)
    {
        long peakTokens = 0;
        DateTime? peakDate = null;
        int activeDays = 0;

        foreach (var kv in dailyMap)
        {
            if (kv.Key < startDate || kv.Key > todayDate || kv.Value.Tokens <= 0)
                continue;
            activeDays++;
            if (kv.Value.Tokens > peakTokens || (kv.Value.Tokens == peakTokens && (peakDate is null || kv.Key > peakDate.Value)))
            {
                peakTokens = kv.Value.Tokens;
                peakDate = kv.Key;
            }
        }

        // Align grid start to Monday of startDate's week, and end to Sunday of todayDate's week
        int startDow = ((int)startDate.DayOfWeek + 6) % 7; // Monday = 0 .. Sunday = 6
        DateTime gridStart = startDate.AddDays(-startDow);
        int endDow = ((int)todayDate.DayOfWeek + 6) % 7;
        DateTime gridEnd = todayDate.AddDays(6 - endDow);

        int totalDays = (int)(gridEnd - gridStart).TotalDays + 1;
        int totalWeeks = totalDays / 7;
        var cells = new List<HeatmapDayCell>(totalDays);

        for (int i = 0; i < totalDays; i++)
        {
            var d = gridStart.AddDays(i);
            int weekIdx = i / 7;
            int dowIdx = i % 7;
            bool outOfRange = d < startDate || d > todayDate;

            long tokens = 0;
            int turns = 0;
            double cost = 0.0;
            double tokPerSec = 0.0;
            double avgTtftSec = 0.0;
            TokenProviderKind? dominantProvider = null;
            IReadOnlyList<ProviderMetricSlice>? providerBreakdown = null;
            if (!outOfRange && dailyMap.TryGetValue(d, out var entry))
            {
                tokens = entry.Tokens;
                turns = entry.Turns;
                cost = entry.Cost;
                tokPerSec = ComputeStreamTokensPerSec(entry.TimedGeneratedTokens, entry.StreamDurationMs);
                avgTtftSec = ComputeAvgTtftSeconds(entry.TtftMs, entry.TimedCallCount);
                if (tokens > 0 && entry.ProviderMap is { Count: > 0 })
                {
                    providerBreakdown = BuildProviderSlices(entry.ProviderMap);
                    if (providerBreakdown.Count > 0)
                        dominantProvider = providerBreakdown[0].Provider;
                }
            }

            int level = ComputeIntensityLevel(tokens, peakTokens);
            cells.Add(new HeatmapDayCell(
                DateLocal: d,
                WeekIndex: weekIdx,
                DayOfWeekIndex: dowIdx,
                IsOutOfRange: outOfRange,
                TotalTokens: tokens,
                TurnCount: turns,
                CostUsd: cost,
                IntensityLevel: level,
                TokensPerSecond: tokPerSec,
                AvgTtftSeconds: avgTtftSec,
                DominantProvider: dominantProvider,
                ProviderBreakdown: providerBreakdown));
        }

        return new HeatmapSummary(
            ActiveDaysCount: activeDays,
            TotalWeeks: totalWeeks,
            PeakDateLocal: peakDate,
            PeakDayTokens: peakTokens,
            Cells: cells);
    }

    public static HeatmapSummary SliceHeatmap(HeatmapSummary full, int maxWeeks)
    {
        if (maxWeeks <= 0 || full.TotalWeeks <= maxWeeks || full.Cells.Count == 0)
            return full;

        int startWeek = full.TotalWeeks - maxWeeks;
        long peakTokens = 0;
        DateTime? peakDate = null;
        int activeDays = 0;

        foreach (var c in full.Cells)
        {
            if (c.WeekIndex < startWeek || c.IsOutOfRange || c.TotalTokens <= 0)
                continue;
            activeDays++;
            if (c.TotalTokens > peakTokens || (c.TotalTokens == peakTokens && (peakDate is null || c.DateLocal > peakDate.Value)))
            {
                peakTokens = c.TotalTokens;
                peakDate = c.DateLocal;
            }
        }

        var slicedCells = new List<HeatmapDayCell>(maxWeeks * 7);
        foreach (var c in full.Cells)
        {
            if (c.WeekIndex < startWeek)
                continue;

            int level = c.IsOutOfRange ? 0 : ComputeIntensityLevel(c.TotalTokens, peakTokens);
            slicedCells.Add(c with
            {
                WeekIndex = c.WeekIndex - startWeek,
                IntensityLevel = level,
            });
        }

        return new HeatmapSummary(
            ActiveDaysCount: activeDays,
            TotalWeeks: maxWeeks,
            PeakDateLocal: peakDate,
            PeakDayTokens: peakTokens,
            Cells: slicedCells);
    }

    private static int ComputeIntensityLevel(long tokens, long peakTokens)
    {
        if (tokens <= 0 || peakTokens <= 0)
            return 0;

        double r = tokens / (double)peakTokens;
        if (r <= 0.12) return 1;
        if (r <= 0.35) return 2;
        if (r <= 0.68) return 3;
        return 4;
    }

    private static (string Label, string Tooltip) FormatSessionModels(
        IReadOnlyList<SessionModelBreakdownRow> breakdowns,
        SessionDataState state)
    {
        if (breakdowns.Count == 0)
        {
            return state switch
            {
                SessionDataState.EmptySession => ("— (пустая)", "0 вызовов модели"),
                SessionDataState.LegacyProtobuf => ("— (архив .pb)", "Старый формат .pb"),
                _ => ("— (нет БД)", "Файл .db не найден"),
            };
        }

        var primary = breakdowns[0].ModelDisplayName;
        if (breakdowns.Count == 1)
            return (primary, primary);

        var lines = breakdowns.Select(b => $"{b.ModelDisplayName}: {TokenPricing.FormatCompactTokens(b.TotalTokens)} ({b.TurnCount} ход.)");
        return ($"{primary} (+{breakdowns.Count - 1})", string.Join("\n", lines));
    }

    private static IReadOnlyList<ChartBucketPoint> BuildChartSeries(
        Dictionary<DateTime, ChartAccumulator> map,
        ChartGranularity granularity,
        int? periodDays,
        DateTime? specificDay,
        DateTime windowStartLocalDate,
        DateTime? earliestBucketLocal,
        DateTime nowLocal)
    {
        var list = new List<ChartBucketPoint>();

        if (specificDay.HasValue)
        {
            // Show all 24 hours of the selected day
            var day = specificDay.Value.Date;
            for (int hr = 0; hr < 24; hr++)
            {
                var cur = new DateTime(day.Year, day.Month, day.Day, hr, 0, 0);
                map.TryGetValue(cur, out var acc);
                list.Add(new ChartBucketPoint(
                    BucketStartLocal: cur,
                    AxisLabel: cur.ToString("HH:00", CultureInfo.InvariantCulture),
                    TooltipTitle: cur.ToString("dd.MM.yyyy HH:00", CultureInfo.InvariantCulture),
                    InputTokens: acc?.InputTokens ?? 0,
                    ThinkingTokens: acc?.ThinkingTokens ?? 0,
                    OutputTokens: acc?.OutputTokens ?? 0,
                    CacheTokens: acc?.CacheTokens ?? 0,
                    TurnCount: acc?.TurnCount ?? 0,
                    CostUsd: acc?.CostUsd ?? 0.0,
                    TtftMs: acc?.TtftMs ?? 0,
                    StreamDurationMs: acc?.StreamDurationMs ?? 0,
                    TimedCallCount: acc?.TimedCallCount ?? 0,
                    TimedGeneratedTokens: acc?.TimedGeneratedTokens ?? 0,
                    ProviderBreakdown: BuildProviderSlices(acc?.ProviderMap)));
            }
            return list;
        }

        if (granularity == ChartGranularity.ByHour)
        {
            DateTime endHour = new DateTime(nowLocal.Year, nowLocal.Month, nowLocal.Day, nowLocal.Hour, 0, 0);
            DateTime startHour;
            if (periodDays is { } days && days > 0)
            {
                int cappedDays = Math.Min(days, 14);
                var baseDate = nowLocal.Date.AddDays(-(cappedDays - 1));
                startHour = new DateTime(baseDate.Year, baseDate.Month, baseDate.Day, 0, 0, 0);
            }
            else if (earliestBucketLocal.HasValue)
            {
                var minAllowed = endHour.AddDays(-14);
                startHour = earliestBucketLocal.Value < minAllowed ? minAllowed : earliestBucketLocal.Value;
            }
            else
            {
                startHour = endHour.AddHours(-23);
            }

            for (var cur = startHour; cur <= endHour; cur = cur.AddHours(1))
            {
                map.TryGetValue(cur, out var acc);
                list.Add(new ChartBucketPoint(
                    BucketStartLocal: cur,
                    AxisLabel: cur.Hour == 0 ? cur.ToString("dd.MM", CultureInfo.InvariantCulture) : cur.ToString("HH:00", CultureInfo.InvariantCulture),
                    TooltipTitle: cur.ToString("dd.MM.yyyy HH:00", CultureInfo.InvariantCulture),
                    InputTokens: acc?.InputTokens ?? 0,
                    ThinkingTokens: acc?.ThinkingTokens ?? 0,
                    OutputTokens: acc?.OutputTokens ?? 0,
                    CacheTokens: acc?.CacheTokens ?? 0,
                    TurnCount: acc?.TurnCount ?? 0,
                    CostUsd: acc?.CostUsd ?? 0.0,
                    TtftMs: acc?.TtftMs ?? 0,
                    StreamDurationMs: acc?.StreamDurationMs ?? 0,
                    TimedCallCount: acc?.TimedCallCount ?? 0,
                    TimedGeneratedTokens: acc?.TimedGeneratedTokens ?? 0,
                    ProviderBreakdown: BuildProviderSlices(acc?.ProviderMap)));
            }

            return list;
        }

        DateTime endDay = nowLocal.Date;
        DateTime startDay;
        if (periodDays is { } pDays && pDays > 0)
        {
            startDay = windowStartLocalDate;
        }
        else if (earliestBucketLocal.HasValue)
        {
            startDay = earliestBucketLocal.Value.Date;
            if ((endDay - startDay).TotalDays > 365)
                startDay = endDay.AddDays(-365);
        }
        else
        {
            startDay = endDay.AddDays(-29);
        }

        if (startDay > endDay)
            startDay = endDay;

        for (var cur = startDay; cur <= endDay; cur = cur.AddDays(1))
        {
            map.TryGetValue(cur, out var acc);
            list.Add(new ChartBucketPoint(
                BucketStartLocal: cur,
                AxisLabel: cur.ToString("dd.MM", CultureInfo.InvariantCulture),
                TooltipTitle: cur.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
                InputTokens: acc?.InputTokens ?? 0,
                ThinkingTokens: acc?.ThinkingTokens ?? 0,
                OutputTokens: acc?.OutputTokens ?? 0,
                CacheTokens: acc?.CacheTokens ?? 0,
                TurnCount: acc?.TurnCount ?? 0,
                CostUsd: acc?.CostUsd ?? 0.0,
                TtftMs: acc?.TtftMs ?? 0,
                StreamDurationMs: acc?.StreamDurationMs ?? 0,
                TimedCallCount: acc?.TimedCallCount ?? 0,
                TimedGeneratedTokens: acc?.TimedGeneratedTokens ?? 0,
                ProviderBreakdown: BuildProviderSlices(acc?.ProviderMap)));
        }

        return list;
    }

    private static IReadOnlyList<ProviderMetricSlice> BuildProviderSlices(
        Dictionary<TokenProviderKind, ProviderSliceAcc>? map)
    {
        if (map is null || map.Count == 0)
            return Array.Empty<ProviderMetricSlice>();

        var list = new List<ProviderMetricSlice>(map.Count);
        foreach (var kv in map)
        {
            var a = kv.Value;
            long total = a.InputTokens + a.ThinkingTokens + a.OutputTokens + a.CacheTokens;
            if (total <= 0 && a.TurnCount <= 0 && a.CostUsd <= 0.0)
                continue;

            list.Add(new ProviderMetricSlice(
                Provider: kv.Key,
                InputTokens: a.InputTokens,
                ThinkingTokens: a.ThinkingTokens,
                OutputTokens: a.OutputTokens,
                CacheTokens: a.CacheTokens,
                TurnCount: a.TurnCount,
                CostUsd: a.CostUsd));
        }

        if (list.Count > 1)
        {
            list.Sort(static (x, y) =>
            {
                int cmp = y.TotalTokens.CompareTo(x.TotalTokens);
                if (cmp != 0) return cmp;
                cmp = y.CostUsd.CompareTo(x.CostUsd);
                if (cmp != 0) return cmp;
                cmp = y.TurnCount.CompareTo(x.TurnCount);
                if (cmp != 0) return cmp;
                return ((int)x.Provider).CompareTo((int)y.Provider);
            });
        }

        return list;
    }

    private sealed class ProviderSliceAcc
    {
        public long InputTokens { get; set; }
        public long ThinkingTokens { get; set; }
        public long OutputTokens { get; set; }
        public long CacheTokens { get; set; }
        public int TurnCount { get; set; }
        public double CostUsd { get; set; }
    }

    private sealed class ProviderAccumulator
    {
        public TokenProviderKind Provider { get; }
        public int SessionCount { get; set; }
        public int TurnCount { get; set; }
        public long InputTokens { get; set; }
        public long ThinkingTokens { get; set; }
        public long OutputTokens { get; set; }
        public long CacheReadTokens { get; set; }
        public long CacheWriteTokens { get; set; }
        public double CostUsd { get; set; }
        public bool HasSpeedData { get; set; }

        public ProviderAccumulator(TokenProviderKind provider) => Provider = provider;
    }

    private sealed class HeatmapDailyAcc
    {
        public long Tokens { get; set; }
        public int Turns { get; set; }
        public double Cost { get; set; }
        public long TtftMs { get; set; }
        public long StreamDurationMs { get; set; }
        public int TimedCallCount { get; set; }
        public long TimedGeneratedTokens { get; set; }
        public Dictionary<TokenProviderKind, ProviderSliceAcc>? ProviderMap { get; private set; }

        public void AddProvider(
            TokenProviderKind provider,
            long input,
            long thinking,
            long output,
            long cache,
            int turns,
            double costUsd)
        {
            ProviderMap ??= new Dictionary<TokenProviderKind, ProviderSliceAcc>(4);
            if (!ProviderMap.TryGetValue(provider, out var acc))
            {
                acc = new ProviderSliceAcc();
                ProviderMap[provider] = acc;
            }
            acc.InputTokens += input;
            acc.ThinkingTokens += thinking;
            acc.OutputTokens += output;
            acc.CacheTokens += cache;
            acc.TurnCount += turns;
            acc.CostUsd += costUsd;
        }
    }

    private sealed class SessionModelAcc
    {
        public string ModelDisplayName { get; }
        public int TurnCount { get; set; }
        public long InputTokens { get; set; }
        public long ThinkingTokens { get; set; }
        public long OutputTokens { get; set; }
        public long CacheTokens { get; set; }
        public double CostUsd { get; set; }
        public long TtftMs { get; set; }
        public long StreamDurationMs { get; set; }
        public int TimedCallCount { get; set; }
        public long TimedGeneratedTokens { get; set; }

        public SessionModelAcc(string modelDisplayName) => ModelDisplayName = modelDisplayName;
    }

    private sealed class ModelAccumulator
    {
        public string DisplayName { get; }
        public string ProviderName { get; }
        public HashSet<string> SessionIds { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int TurnCount { get; set; }
        public long InputTokens { get; set; }
        public long ThinkingTokens { get; set; }
        public long OutputTokens { get; set; }
        public long CacheTokens { get; set; }
        public long CacheReadTokens { get; set; }
        public double CostUsd { get; set; }
        public long TtftMs { get; set; }
        public long StreamDurationMs { get; set; }
        public int TimedCallCount { get; set; }
        public long TimedGeneratedTokens { get; set; }

        public ModelAccumulator(string displayName, string providerName)
        {
            DisplayName = displayName;
            ProviderName = providerName;
        }
    }

    private sealed class WorkspaceAccumulator
    {
        public string Key { get; }
        public string Name { get; }
        public string FullPath { get; }
        public int SessionCount { get; set; }
        public int TurnCount { get; set; }
        public long InputTokens { get; set; }
        public long ThinkingTokens { get; set; }
        public long OutputTokens { get; set; }
        public long CacheTokens { get; set; }
        public long CacheReadTokens { get; set; }
        public double CostUsd { get; set; }
        public Dictionary<TokenProviderKind, ProviderSliceAcc>? ProviderMap { get; private set; }

        public WorkspaceAccumulator(string key, string name, string fullPath)
        {
            Key = key;
            Name = name;
            FullPath = fullPath;
        }

        public void AddProvider(
            TokenProviderKind provider,
            long input,
            long thinking,
            long output,
            long cache,
            int turns,
            double costUsd)
        {
            ProviderMap ??= new Dictionary<TokenProviderKind, ProviderSliceAcc>(4);
            if (!ProviderMap.TryGetValue(provider, out var acc))
            {
                acc = new ProviderSliceAcc();
                ProviderMap[provider] = acc;
            }
            acc.InputTokens += input;
            acc.ThinkingTokens += thinking;
            acc.OutputTokens += output;
            acc.CacheTokens += cache;
            acc.TurnCount += turns;
            acc.CostUsd += costUsd;
        }
    }

    private sealed class SurfaceAccumulator
    {
        public int SessionCount { get; set; }
        public int TurnCount { get; set; }
        public long InputTokens { get; set; }
        public long ThinkingTokens { get; set; }
        public long OutputTokens { get; set; }
        public long CacheTokens { get; set; }
        public double CostUsd { get; set; }
    }

    private sealed class ChartAccumulator
    {
        public long InputTokens { get; set; }
        public long ThinkingTokens { get; set; }
        public long OutputTokens { get; set; }
        public long CacheTokens { get; set; }
        public int TurnCount { get; set; }
        public double CostUsd { get; set; }
        public long TtftMs { get; set; }
        public long StreamDurationMs { get; set; }
        public int TimedCallCount { get; set; }
        public long TimedGeneratedTokens { get; set; }
        public Dictionary<TokenProviderKind, ProviderSliceAcc>? ProviderMap { get; private set; }

        public void AddProvider(
            TokenProviderKind provider,
            long input,
            long thinking,
            long output,
            long cache,
            int turns,
            double costUsd)
        {
            ProviderMap ??= new Dictionary<TokenProviderKind, ProviderSliceAcc>(4);
            if (!ProviderMap.TryGetValue(provider, out var acc))
            {
                acc = new ProviderSliceAcc();
                ProviderMap[provider] = acc;
            }
            acc.InputTokens += input;
            acc.ThinkingTokens += thinking;
            acc.OutputTokens += output;
            acc.CacheTokens += cache;
            acc.TurnCount += turns;
            acc.CostUsd += costUsd;
        }
    }
}
