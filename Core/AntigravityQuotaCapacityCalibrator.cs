using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CockpitOverlay.Native;

namespace CockpitOverlay.Core;

public enum QuotaCalibrationConfidence
{
    Low = 0,
    Medium = 1,
    High = 2,
}

public sealed record QuotaModelCapacityEstimate(
    string ModelId,
    string DisplayName,
    double BlendedUsdPerMillion,
    double? WeeklyTokens,
    double? FiveHourTokens,
    double? ActiveRemainingWeeklyTokens,
    double? ActiveRemainingFiveHourTokens,
    double? PoolRemainingWeeklyTokens,
    double? PoolRemainingFiveHourTokens);

public sealed record QuotaCalibratedAccountSummary(
    string AccountId,
    string Email,
    string Tier,
    bool IsActive,
    int? WeeklyRemainingPercent,
    int? FiveHourRemainingPercent,
    long WeeklyDrop,
    long FiveHourDrop,
    long LatestObservedAtMs);

public sealed record QuotaCapacitySnapshot(
    bool HasQuotaHistory,
    string ResolvedTier,
    IReadOnlyList<string> AvailableTiers,
    string AttributionMode,
    QuotaCalibrationConfidence Confidence,
    bool IsCrossAccountContaminated,
    bool MixIsObserved,
    double CacheHitPercent,
    long WeeklyDropPercent,
    long FiveHourDropPercent,
    double GeminiSpendUsd,
    double? EstimatedWeeklyPoolUsd,
    double? EstimatedFiveHourPoolUsd,
    int ScopedAccountCount,
    string? ActiveAccountId,
    string? ActiveAccountEmail,
    int? ActiveWeeklyRemainingPercent,
    int? ActiveFiveHourRemainingPercent,
    double PoolWeeklyRemainingFactor,
    double PoolFiveHourRemainingFactor,
    bool HasPoolWeeklyRemaining,
    bool HasPoolFiveHourRemaining,
    long CycleStartMs,
    long CycleEndMs,
    IReadOnlyList<QuotaModelCapacityEstimate> Models,
    IReadOnlyList<QuotaCalibratedAccountSummary> Accounts,
    long? CalibrationSinceMs = null);

/// <summary>
/// Strictly read-only Antigravity quota capacity calibrator.
/// Correlates quota percentage drops in Cockpit Tools' platform-quota-history-v1.sqlite
/// with local Antigravity token spend (with optional account_usage_attribution.json mapping)
/// to estimate total pool capacity and remaining tokens per model (Hydrogen / Neon / Carbon).
/// </summary>
public static class AntigravityQuotaCapacityCalibrator
{
    internal const long WeeklyBucketSec = 3_600;
    internal const long FiveHourBucketSec = 600;
    internal const long ResetTimeJumpThresholdMs = 12L * 3_600 * 1_000;
    internal const int ResetRemJumpThresholdPct = 20;
    internal const long ResetClusterWindowMs = 90L * 60 * 1_000;
    internal const long EraPreBufferMs = 5L * 60 * 1_000;
    internal const long MinObservedMixTokens = 500_000;
    internal const long MaxCalibrationLookbackMs = 180L * 86_400 * 1_000;
    internal const int MaxObservationsPerAccount = 25_000;
    private const long BaselineLookbackBeforeSinceMs = 24L * 3_600 * 1_000;
    private const long NegligibleOutOfScopeMaxWeeklyDropPct = 3;
    private const long NegligibleOutOfScopeMaxFiveHourDropPct = 5;
    private const long NegligibleOutOfScopeMaxShareDenominator = 20;

    private static readonly string[] TierPriorityOrder = ["ultra", "pro", "free", "unknown"];
    private static readonly string[] AutoTierOrder = ["pro", "ultra", "free", "unknown"];

    private static readonly (string ModelId, string DisplayName)[] ReferenceModels =
    [
        ("gemini-4-hydrogen", "Gemini 4 Hydrogen"),
        ("gemini-4-neon", "Gemini 4 Neon"),
        ("gemini-4-carbon", "Gemini 4 Carbon"),
    ];

    internal readonly record struct QuotaObservationPoint(long ObservedAtMs, int Remaining, long? ResetAtMs);

    internal sealed class AccountObservationSeries
    {
        public List<QuotaObservationPoint> Weekly { get; } = new();
        public List<QuotaObservationPoint> FiveHour { get; } = new();
        public List<QuotaObservationPoint> ThirdParty { get; } = new();
    }

    internal sealed record CalibrationAccountMeta(
        string AccountId,
        string Email,
        long CreatedAt,
        string? TierHint,
        bool IsActive,
        int? LiveWeeklyRemaining,
        int? LiveFiveHourRemaining);

    internal readonly record struct AttributionSpan(string AccountId, long FromMs, long ToMs);

    private readonly record struct ResetEvent(long StartMs, long EndMs, long BufferStartMs, int AccountCount);

    private sealed record ResolvedAccountInfo(
        string AccountId,
        string Email,
        string Tier,
        bool IsActive,
        int? WeeklyRemaining,
        int? FiveHourRemaining,
        long LatestObservedAtMs);

    private readonly record struct WindowTurnBucket(
        string SourceRootDir,
        long TimestampMs,
        GenerationTurnBucket Bucket);

    public static QuotaCapacitySnapshot? Analyze(
        TokenScanReport? antigravityReport,
        string? overrideCockpitDataDir = null,
        OverlaySnapshot? liveOverlaySnapshot = null,
        string? requestedTier = null,
        DateTimeOffset? nowOverride = null,
        long? calibrationSinceMs = null)
    {
        try
        {
            var cockpitDir = ServerDiscovery.ResolveDataDirectory(overrideCockpitDataDir);
            if (string.IsNullOrWhiteSpace(cockpitDir))
                return null;

            var historyPath = Path.Combine(cockpitDir, ServerDiscovery.QuotaHistoryDbFile);
            if (!File.Exists(historyPath))
                return null;

            long nowMs = (nowOverride ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
            var accountsMeta = LoadAccountMetas(cockpitDir, historyPath, liveOverlaySnapshot);
            if (accountsMeta.Count == 0)
                return null;

            var (hasHistory, obsByAcc) = LoadQuotaObservations(historyPath, accountsMeta, nowMs);
            if (!hasHistory)
                return null;

            var spans = LoadAttributionSpans(Path.Combine(cockpitDir, "account_usage_attribution.json"));
            var sessions = antigravityReport?.Sessions ?? Array.Empty<SessionUsageEntry>();

            return Compute(accountsMeta, obsByAcc, sessions, spans, requestedTier, nowMs, calibrationSinceMs);
        }
        catch
        {
            return null;
        }
    }

    internal static QuotaCapacitySnapshot Compute(
        IReadOnlyList<CalibrationAccountMeta> accountsMeta,
        IReadOnlyDictionary<string, AccountObservationSeries> obsByAcc,
        IReadOnlyList<SessionUsageEntry> antigravitySessions,
        IReadOnlyDictionary<string, List<AttributionSpan>>? attributionSpans,
        string? requestedTier = null,
        long? nowOverrideMs = null,
        long? calibrationSinceMs = null)
    {
        long nowMs = nowOverrideMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long? sinceMs = calibrationSinceMs is { } rawSince && rawSince > 0 ? rawSince : null;

        var allAccounts = new List<ResolvedAccountInfo>(accountsMeta.Count);
        foreach (var meta in accountsMeta)
        {
            obsByAcc.TryGetValue(meta.AccountId, out var obs);
            var wLast = obs is { Weekly.Count: > 0 } ? obs.Weekly[^1] : (QuotaObservationPoint?)null;
            var h5Last = obs is { FiveHour.Count: > 0 } ? obs.FiveHour[^1] : (QuotaObservationPoint?)null;
            var p3Last = obs is { ThirdParty.Count: > 0 } ? obs.ThirdParty[^1] : (QuotaObservationPoint?)null;

            long latestObs = 0;
            if (wLast.HasValue && wLast.Value.ObservedAtMs > latestObs) latestObs = wLast.Value.ObservedAtMs;
            if (h5Last.HasValue && h5Last.Value.ObservedAtMs > latestObs) latestObs = h5Last.Value.ObservedAtMs;
            if (p3Last.HasValue && p3Last.Value.ObservedAtMs > latestObs) latestObs = p3Last.Value.ObservedAtMs;

            string tier = string.IsNullOrWhiteSpace(meta.TierHint) ? "unknown" : meta.TierHint!;
            int? weeklyRem = meta.LiveWeeklyRemaining ?? wLast?.Remaining;
            int? h5Rem = meta.LiveFiveHourRemaining ?? h5Last?.Remaining;

            allAccounts.Add(new ResolvedAccountInfo(
                AccountId: meta.AccountId,
                Email: meta.Email,
                Tier: tier,
                IsActive: meta.IsActive,
                WeeklyRemaining: weeklyRem,
                FiveHourRemaining: h5Rem,
                LatestObservedAtMs: latestObs));
        }

        IReadOnlyDictionary<string, AccountObservationSeries> effectiveObsByAcc = sinceMs.HasValue
            ? SliceObservationsFrom(obsByAcc, sinceMs.Value)
            : obsByAcc;

        var tierSet = new HashSet<string>(allAccounts.Select(a => a.Tier), StringComparer.OrdinalIgnoreCase);
        var availableTiers = TierPriorityOrder.Where(tierSet.Contains).ToList();

        string resolvedTier = ResolveTargetTier(requestedTier, allAccounts, tierSet, effectiveObsByAcc);
        var scopedAccounts = string.Equals(resolvedTier, "all", StringComparison.OrdinalIgnoreCase)
            ? allAccounts
            : allAccounts.Where(a => string.Equals(a.Tier, resolvedTier, StringComparison.OrdinalIgnoreCase)).ToList();

        if (scopedAccounts.Count == 0)
            scopedAccounts = allAccounts;

        var scopedIds = scopedAccounts.Select(a => a.AccountId).ToList();
        var scopedIdSet = new HashSet<string>(scopedIds, StringComparer.OrdinalIgnoreCase);

        int minResetAccounts = scopedIds.Count >= 2 ? 2 : 1;
        var resetEvents = DetectResetEvents(scopedIds, effectiveObsByAcc, minResetAccounts);
        var (t0Ms, t1Ms) = ResolveCurrentCycleWindow(scopedIds, effectiveObsByAcc, resetEvents, nowMs);
        if (sinceMs.HasValue)
        {
            if (t0Ms < sinceMs.Value)
                t0Ms = sinceMs.Value;
            if (t1Ms < t0Ms + 60_000L)
                t1Ms = t0Ms + 60_000L;
        }

        double spanHours = Math.Max(0.1, Math.Max(1L, t1Ms - t0Ms) / 3_600_000.0);
        bool allowShort = spanHours <= 24.0;

        long totWk = 0;
        long tot5h = 0;
        var accountSummaries = new List<QuotaCalibratedAccountSummary>(scopedAccounts.Count);

        foreach (var acc in scopedAccounts)
        {
            effectiveObsByAcc.TryGetValue(acc.AccountId, out var series);
            IReadOnlyList<QuotaObservationPoint> wPts = series is not null ? FilterWindowPoints(series.Weekly, t0Ms, t1Ms) : Array.Empty<QuotaObservationPoint>();
            IReadOnlyList<QuotaObservationPoint> h5Pts = series is not null ? FilterWindowPoints(series.FiveHour, t0Ms, t1Ms) : Array.Empty<QuotaObservationPoint>();

            long dw = CalcSeriesDrop(wPts, WeeklyBucketSec, 4, allowShort);
            long d5 = CalcSeriesDrop(h5Pts, FiveHourBucketSec, 3, allowShort);
            totWk += dw;
            tot5h += d5;

            accountSummaries.Add(new QuotaCalibratedAccountSummary(
                AccountId: acc.AccountId,
                Email: acc.Email,
                Tier: acc.Tier,
                IsActive: acc.IsActive,
                WeeklyRemainingPercent: acc.WeeklyRemaining,
                FiveHourRemainingPercent: acc.FiveHourRemaining,
                WeeklyDrop: dw,
                FiveHourDrop: d5,
                LatestObservedAtMs: acc.LatestObservedAtMs));
        }

        // Collect all Antigravity turn buckets in the current cycle window
        var windowTurns = new List<WindowTurnBucket>();
        foreach (var session in antigravitySessions)
        {
            if (session.Provider != TokenProviderKind.Antigravity || session.Buckets.Count == 0)
                continue;

            var rootDir = NormalizeAttributionRootPath(session.SourceRootDir);
            foreach (var b in session.Buckets)
            {
                long ts = b.TimestampMs > 0 ? b.TimestampMs : session.LastModifiedAtMs;
                if (ts < t0Ms || ts > t1Ms)
                    continue;

                windowTurns.Add(new WindowTurnBucket(rootDir, ts, b));
            }
        }

        bool useAttributed = attributionSpans is { Count: > 0 }
            && ShouldUseAttributedTurns(attributionSpans, windowTurns);
        string attributionMode = useAttributed ? "attributed" : "local_pool";

        long totalInput = 0;
        long totalOutputAndThinking = 0;
        long totalCacheRead = 0;
        long totalCacheWrite = 0;
        double geminiSpendUsd = 0.0;

        foreach (var item in windowTurns)
        {
            if (useAttributed)
            {
                if (string.IsNullOrEmpty(item.SourceRootDir)
                    || !attributionSpans!.TryGetValue(item.SourceRootDir, out var rootSpans))
                {
                    continue;
                }

                long to = item.TimestampMs;
                long from = item.Bucket.CallCount > 1 ? (to / 60_000L) * 60_000L : to;
                var owner = OwnerAt(rootSpans, from, to);
                if (owner is null || !scopedIdSet.Contains(owner))
                    continue;
            }

            var b = item.Bucket;
            if (IsThirdPartyModel(b.ModelDisplayName, b.ModelKey, b.ProviderName))
                continue;
            if (!IsGeminiPoolModel(b.ModelDisplayName, b.ModelKey, b.ProviderName))
                continue;

            long effectiveTs = b.TimestampMs > 0 ? b.TimestampMs : item.TimestampMs;
            double costUsd = TokenPricing.EstimateCostUsd(
                b.ModelDisplayName,
                b.ProviderName,
                b.InputTokens,
                b.ThinkingTokens,
                b.OutputTokens,
                b.CacheReadTokens,
                b.CacheWriteTokens,
                timestampMs: effectiveTs > 0 ? effectiveTs : null);

            totalInput += b.InputTokens;
            totalOutputAndThinking += b.ThinkingTokens + b.OutputTokens;
            totalCacheRead += b.CacheReadTokens;
            totalCacheWrite += b.CacheWriteTokens;
            geminiSpendUsd += costUsd;
        }

        long totalTokens = totalInput + totalOutputAndThinking + totalCacheRead + totalCacheWrite;
        long cacheDenom = totalCacheRead + totalInput;
        double cacheHitPct = cacheDenom > 0 ? Math.Round(totalCacheRead * 100.0 / cacheDenom, 2) : 0.0;

        bool crossAccountContaminated = !useAttributed
            && IsCrossAccountContaminated(
                resolvedTier,
                allAccounts,
                scopedIdSet,
                effectiveObsByAcc,
                t0Ms,
                t1Ms,
                allowShort,
                totWk,
                tot5h);

        double? estWeeklyUsd = !crossAccountContaminated && totWk > 0 && geminiSpendUsd > 0
            ? RoundUsd2(geminiSpendUsd / totWk * 100.0)
            : null;
        double? est5hUsd = !crossAccountContaminated && tot5h > 0 && geminiSpendUsd > 0
            ? RoundUsd2(geminiSpendUsd / tot5h * 100.0)
            : null;

        double? bestWeeklyUsd = crossAccountContaminated
            ? null
            : totWk >= 10
                ? estWeeklyUsd
                : (tot5h >= 15 && est5hUsd.HasValue ? RoundUsd2(est5hUsd.Value * 4.0) : estWeeklyUsd);

        double? best5hUsd = crossAccountContaminated
            ? null
            : (est5hUsd ?? (estWeeklyUsd.HasValue ? RoundUsd2(estWeeklyUsd.Value / 4.0) : null));

        bool mixIsObserved = totalTokens >= MinObservedMixTokens;
        double wIn, wOut, wCr, wCw;
        if (mixIsObserved)
        {
            double denom = totalTokens;
            wIn = totalInput / denom;
            wOut = totalOutputAndThinking / denom;
            wCr = totalCacheRead / denom;
            wCw = totalCacheWrite / denom;
        }
        else
        {
            wIn = 0.09;
            wOut = 0.01;
            wCr = 0.90;
            wCw = 0.0;
        }

        // Resolve active account in scope (prefer explicit active account, fallback to first scoped account)
        var activeAcc = scopedAccounts.FirstOrDefault(a => a.IsActive)
            ?? (scopedAccounts.Count == 1 ? scopedAccounts[0] : null);

        double poolWeeklyFactor = 0.0;
        double pool5hFactor = 0.0;
        bool hasPoolWeeklyRem = false;
        bool hasPool5hRem = false;

        foreach (var acc in scopedAccounts)
        {
            if (acc.WeeklyRemaining is { } wr)
            {
                hasPoolWeeklyRem = true;
                poolWeeklyFactor += Math.Clamp(wr, 0, 100) / 100.0;
            }
            if (acc.FiveHourRemaining is { } hr)
            {
                hasPool5hRem = true;
                pool5hFactor += Math.Clamp(hr, 0, 100) / 100.0;
            }
        }

        double? activeWeeklyFactor = activeAcc?.WeeklyRemaining is { } awr
            ? Math.Clamp(awr, 0, 100) / 100.0
            : null;
        double? active5hFactor = activeAcc?.FiveHourRemaining is { } ahr
            ? Math.Clamp(ahr, 0, 100) / 100.0
            : null;

        var models = new List<QuotaModelCapacityEstimate>(ReferenceModels.Length);
        foreach (var (modelId, displayName) in ReferenceModels)
        {
            var rate = TokenPricing.GetRate(displayName, "Google Gemini", nowMs);
            double blended =
                wIn * rate.InputPerMillion +
                wOut * rate.OutputPerMillion +
                wCr * rate.CacheReadPerMillion +
                wCw * rate.CacheWritePerMillion;

            double? weeklyTokens = bestWeeklyUsd.HasValue && blended > 0
                ? (bestWeeklyUsd.Value / blended) * 1_000_000.0
                : null;
            double? h5Tokens = best5hUsd.HasValue && blended > 0
                ? (best5hUsd.Value / blended) * 1_000_000.0
                : null;

            double? activeRemWk = weeklyTokens.HasValue && activeWeeklyFactor.HasValue
                ? weeklyTokens.Value * activeWeeklyFactor.Value
                : null;
            double? activeRem5h = h5Tokens.HasValue && active5hFactor.HasValue
                ? h5Tokens.Value * active5hFactor.Value
                : null;

            double? poolRemWk = weeklyTokens.HasValue && hasPoolWeeklyRem
                ? weeklyTokens.Value * poolWeeklyFactor
                : null;
            double? poolRem5h = h5Tokens.HasValue && hasPool5hRem
                ? h5Tokens.Value * pool5hFactor
                : null;

            models.Add(new QuotaModelCapacityEstimate(
                ModelId: modelId,
                DisplayName: displayName,
                BlendedUsdPerMillion: RoundUsd4(blended),
                WeeklyTokens: weeklyTokens,
                FiveHourTokens: h5Tokens,
                ActiveRemainingWeeklyTokens: activeRemWk,
                ActiveRemainingFiveHourTokens: activeRem5h,
                PoolRemainingWeeklyTokens: poolRemWk,
                PoolRemainingFiveHourTokens: poolRem5h));
        }

        QuotaCalibrationConfidence confidence;
        if (crossAccountContaminated)
            confidence = QuotaCalibrationConfidence.Low;
        else if (totWk >= 40)
            confidence = QuotaCalibrationConfidence.High;
        else if (totWk >= 10 || tot5h >= 40)
            confidence = QuotaCalibrationConfidence.Medium;
        else
            confidence = QuotaCalibrationConfidence.Low;

        return new QuotaCapacitySnapshot(
            HasQuotaHistory: true,
            ResolvedTier: resolvedTier,
            AvailableTiers: availableTiers,
            AttributionMode: attributionMode,
            Confidence: confidence,
            IsCrossAccountContaminated: crossAccountContaminated,
            MixIsObserved: mixIsObserved,
            CacheHitPercent: cacheHitPct,
            WeeklyDropPercent: totWk,
            FiveHourDropPercent: tot5h,
            GeminiSpendUsd: RoundUsd2(geminiSpendUsd),
            EstimatedWeeklyPoolUsd: bestWeeklyUsd,
            EstimatedFiveHourPoolUsd: best5hUsd,
            ScopedAccountCount: scopedAccounts.Count,
            ActiveAccountId: activeAcc?.AccountId,
            ActiveAccountEmail: activeAcc?.Email,
            ActiveWeeklyRemainingPercent: activeAcc?.WeeklyRemaining,
            ActiveFiveHourRemainingPercent: activeAcc?.FiveHourRemaining,
            PoolWeeklyRemainingFactor: poolWeeklyFactor,
            PoolFiveHourRemainingFactor: pool5hFactor,
            HasPoolWeeklyRemaining: hasPoolWeeklyRem,
            HasPoolFiveHourRemaining: hasPool5hRem,
            CycleStartMs: t0Ms,
            CycleEndMs: t1Ms,
            Models: models,
            Accounts: accountSummaries,
            CalibrationSinceMs: sinceMs);
    }

    private static string ResolveTargetTier(
        string? requestedTier,
        List<ResolvedAccountInfo> allAccounts,
        HashSet<string> tierSet,
        IReadOnlyDictionary<string, AccountObservationSeries> obsByAcc)
    {
        if (!string.IsNullOrWhiteSpace(requestedTier))
        {
            var norm = requestedTier.Trim().ToLowerInvariant();
            if (norm == "all")
                return "all";
            if (norm is "ultra" or "pro" or "free" or "unknown" && tierSet.Contains(norm))
                return norm;
        }

        // Auto: pick tier with highest observed weekly drop; break ties with active account tier, then priority
        var activeTier = allAccounts.FirstOrDefault(a => a.IsActive)?.Tier;
        string? bestTier = null;
        long bestDrop = -1;
        int bestPriority = int.MinValue;

        for (int idx = 0; idx < AutoTierOrder.Length; idx++)
        {
            var candidate = AutoTierOrder[idx];
            if (!tierSet.Contains(candidate))
                continue;

            long tierDrop = 0;
            foreach (var acc in allAccounts)
            {
                if (!string.Equals(acc.Tier, candidate, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (obsByAcc.TryGetValue(acc.AccountId, out var series))
                    tierDrop += CalcSeriesDrop(series.Weekly, WeeklyBucketSec, 4, allowShortSlice: false);
            }

            int priority = -idx;
            if (tierDrop == 0 && string.Equals(candidate, activeTier, StringComparison.OrdinalIgnoreCase))
                priority += 100;

            if (tierDrop > bestDrop || (tierDrop == bestDrop && priority > bestPriority))
            {
                bestDrop = tierDrop;
                bestPriority = priority;
                bestTier = candidate;
            }
        }

        return bestTier ?? "all";
    }

    internal static IReadOnlyList<QuotaObservationPoint> CleanSpikePoints(IReadOnlyList<QuotaObservationPoint> pts)
    {
        if (pts.Count < 5)
            return pts;

        var vals = new int[pts.Count];
        for (int i = 0; i < pts.Count; i++)
            vals[i] = pts[i].Remaining;
        Array.Sort(vals);
        int median = vals[vals.Length / 2];
        if (median >= 95)
            return pts;

        var cleaned = new List<QuotaObservationPoint>(pts.Count);
        for (int i = 0; i < pts.Count; i++)
        {
            var pt = pts[i];
            if (pt.Remaining >= 99 && i > 0 && i + 1 < pts.Count)
            {
                var prev = pts[i - 1];
                var next = pts[i + 1];
                bool sameResetCycle = !prev.ResetAtMs.HasValue
                    || !pt.ResetAtMs.HasValue
                    || Math.Abs(pt.ResetAtMs.Value - prev.ResetAtMs.Value) <= ResetTimeJumpThresholdMs;
                if (sameResetCycle && prev.Remaining < 95 && next.Remaining < 95)
                    continue;
            }

            cleaned.Add(pt);
        }

        return cleaned;
    }

    internal static long CalcSeriesDrop(
        IReadOnlyList<QuotaObservationPoint> pts,
        long bucketSec,
        int minPtsPerBucket,
        bool allowShortSlice)
    {
        if (pts.Count == 0)
            return 0;

        var byBucket = new Dictionary<long, List<QuotaObservationPoint>>();
        foreach (var pt in pts)
        {
            long bKey = pt.ResetAtMs.HasValue
                ? (long)Math.Round((pt.ResetAtMs.Value / 1000.0) / bucketSec, MidpointRounding.AwayFromZero) * bucketSec
                : 0L;
            if (!byBucket.TryGetValue(bKey, out var list))
            {
                list = new List<QuotaObservationPoint>();
                byBucket[bKey] = list;
            }
            list.Add(pt);
        }

        var orderedBuckets = byBucket.Values
            .OrderBy(b => b[0].ObservedAtMs)
            .ToList();

        long totalDrop = 0;
        foreach (var bucket in orderedBuckets)
        {
            var cleaned = CleanSpikePoints(bucket);
            if (cleaned.Count < minPtsPerBucket && !allowShortSlice)
                continue;
            if (cleaned.Count < 2)
                continue;

            int floor = cleaned[0].Remaining;
            for (int i = 1; i < cleaned.Count; i++)
            {
                int rem = cleaned[i].Remaining;
                if (rem < floor)
                {
                    totalDrop += floor - rem;
                    floor = rem;
                }
            }
        }

        return totalDrop;
    }

    private static List<ResetEvent> DetectResetEvents(
        IReadOnlyList<string> accountIds,
        IReadOnlyDictionary<string, AccountObservationSeries> obsByAcc,
        int minAccounts)
    {
        var transitions = new List<(long TsMs, string AccountId)>();
        foreach (var aid in accountIds)
        {
            if (!obsByAcc.TryGetValue(aid, out var series))
                continue;

            var pts = CleanSpikePoints(series.Weekly);
            if (pts.Count < 2)
                continue;

            int prevRem = pts[0].Remaining;
            long? prevRst = pts[0].ResetAtMs;
            for (int i = 1; i < pts.Count; i++)
            {
                var (ts, rem, rst) = pts[i];
                bool rstJump = rst.HasValue && prevRst.HasValue && (rst.Value - prevRst.Value > ResetTimeJumpThresholdMs);
                bool remJump = (rem - prevRem) >= ResetRemJumpThresholdPct;
                if (rstJump && remJump)
                    transitions.Add((ts, aid));

                if (rst.HasValue)
                    prevRst = rst;
                prevRem = rem;
            }
        }

        if (transitions.Count == 0)
            return new List<ResetEvent>();

        transitions.Sort((a, b) => a.TsMs.CompareTo(b.TsMs));

        var clusters = new List<List<(long TsMs, string AccountId)>>();
        foreach (var item in transitions)
        {
            if (clusters.Count > 0 && (item.TsMs - clusters[^1][^1].TsMs) <= ResetClusterWindowMs)
                clusters[^1].Add(item);
            else
                clusters.Add(new List<(long, string)> { item });
        }

        int required = Math.Max(1, minAccounts);
        var events = new List<ResetEvent>();
        foreach (var cluster in clusters)
        {
            var unique = new HashSet<string>(cluster.Select(x => x.AccountId), StringComparer.OrdinalIgnoreCase);
            if (unique.Count < required)
                continue;

            long tMin = cluster.Min(x => x.TsMs);
            long tMax = cluster.Max(x => x.TsMs);
            events.Add(new ResetEvent(
                StartMs: tMin,
                EndMs: tMax,
                BufferStartMs: tMin - EraPreBufferMs,
                AccountCount: unique.Count));
        }

        return events;
    }

    private static (long StartMs, long EndMs) ResolveCurrentCycleWindow(
        IReadOnlyList<string> accountIds,
        IReadOnlyDictionary<string, AccountObservationSeries> obsByAcc,
        List<ResetEvent> resetEvents,
        long nowMs)
    {
        long firstTs = long.MaxValue;
        long lastTs = 0;

        foreach (var aid in accountIds)
        {
            if (!obsByAcc.TryGetValue(aid, out var series))
                continue;

            foreach (var pt in series.Weekly)
            {
                if (pt.ObservedAtMs < firstTs) firstTs = pt.ObservedAtMs;
                if (pt.ObservedAtMs > lastTs) lastTs = pt.ObservedAtMs;
            }
        }

        if (firstTs == long.MaxValue)
        {
            foreach (var aid in accountIds)
            {
                if (!obsByAcc.TryGetValue(aid, out var series))
                    continue;
                foreach (var pt in series.FiveHour)
                {
                    if (pt.ObservedAtMs < firstTs) firstTs = pt.ObservedAtMs;
                    if (pt.ObservedAtMs > lastTs) lastTs = pt.ObservedAtMs;
                }
            }
        }

        if (firstTs == long.MaxValue)
            firstTs = nowMs;

        long startMs = resetEvents.Count > 0
            ? Math.Max(firstTs, resetEvents[^1].BufferStartMs)
            : firstTs;
        long endMs = Math.Max(Math.Max(lastTs, nowMs), startMs) + 60_000L;
        return (startMs, endMs);
    }

    private static Dictionary<string, AccountObservationSeries> SliceObservationsFrom(
        IReadOnlyDictionary<string, AccountObservationSeries> obsByAcc,
        long sinceMs)
    {
        var sliced = new Dictionary<string, AccountObservationSeries>(obsByAcc.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in obsByAcc)
        {
            var src = kv.Value;
            var dst = new AccountObservationSeries();
            dst.Weekly.AddRange(SlicePointsFrom(src.Weekly, sinceMs));
            dst.FiveHour.AddRange(SlicePointsFrom(src.FiveHour, sinceMs));
            dst.ThirdParty.AddRange(SlicePointsFrom(src.ThirdParty, sinceMs));
            sliced[kv.Key] = dst;
        }
        return sliced;
    }

    private static List<QuotaObservationPoint> SlicePointsFrom(
        List<QuotaObservationPoint> pts,
        long sinceMs)
    {
        var result = new List<QuotaObservationPoint>();
        if (pts.Count == 0)
            return result;

        QuotaObservationPoint? baseline = null;
        int firstAfterIdx = pts.Count;
        for (int i = 0; i < pts.Count; i++)
        {
            if (pts[i].ObservedAtMs < sinceMs)
            {
                baseline = pts[i];
            }
            else
            {
                firstAfterIdx = i;
                break;
            }
        }

        if (baseline is { } b && (sinceMs - b.ObservedAtMs) <= BaselineLookbackBeforeSinceMs)
            result.Add(new QuotaObservationPoint(sinceMs, b.Remaining, b.ResetAtMs));

        for (int i = firstAfterIdx; i < pts.Count; i++)
            result.Add(pts[i]);

        return result;
    }

    private static List<QuotaObservationPoint> FilterWindowPoints(
        List<QuotaObservationPoint> pts,
        long t0Ms,
        long t1Ms)
    {
        var result = new List<QuotaObservationPoint>(pts.Count);
        foreach (var pt in pts)
        {
            if (pt.ObservedAtMs >= t0Ms && pt.ObservedAtMs <= t1Ms)
                result.Add(pt);
        }
        return result;
    }

    private static int GetTierRank(string? tier) => tier?.Trim().ToLowerInvariant() switch
    {
        "ultra" => 3,
        "pro" => 2,
        "free" => 1,
        _ => 2,
    };

    private static bool IsCrossAccountContaminated(
        string resolvedTier,
        List<ResolvedAccountInfo> allAccounts,
        HashSet<string> scopedIdSet,
        IReadOnlyDictionary<string, AccountObservationSeries> obsByAcc,
        long t0Ms,
        long t1Ms,
        bool allowShort,
        long inScopeWeeklyDrop,
        long inScopeFiveHourDrop)
    {
        int targetRank = GetTierRank(resolvedTier);
        long outWkTotal = 0;
        long out5hTotal = 0;
        bool higherTierDropped = false;

        foreach (var acc in allAccounts)
        {
            if (scopedIdSet.Contains(acc.AccountId))
                continue;
            if (!obsByAcc.TryGetValue(acc.AccountId, out var series))
                continue;

            var wPts = FilterWindowPoints(series.Weekly, t0Ms, t1Ms);
            long dw = CalcSeriesDrop(wPts, WeeklyBucketSec, 4, allowShort);

            var h5Pts = FilterWindowPoints(series.FiveHour, t0Ms, t1Ms);
            long d5 = CalcSeriesDrop(h5Pts, FiveHourBucketSec, 3, allowShort);

            if (dw == 0 && d5 == 0)
                continue;

            outWkTotal += dw;
            out5hTotal += d5;
            if (GetTierRank(acc.Tier) > targetRank)
                higherTierDropped = true;
        }

        if (outWkTotal == 0 && out5hTotal == 0)
            return false;

        if (higherTierDropped)
            return true;

        if (inScopeWeeklyDrop < 20 && inScopeFiveHourDrop < 40)
            return true;

        if (outWkTotal > NegligibleOutOfScopeMaxWeeklyDropPct
            || out5hTotal > NegligibleOutOfScopeMaxFiveHourDropPct)
        {
            return true;
        }

        if (outWkTotal > 0 && outWkTotal * NegligibleOutOfScopeMaxShareDenominator > inScopeWeeklyDrop)
            return true;
        if (out5hTotal > 0 && out5hTotal * NegligibleOutOfScopeMaxShareDenominator > inScopeFiveHourDrop)
            return true;

        return false;
    }

    private static bool ShouldUseAttributedTurns(
        IReadOnlyDictionary<string, List<AttributionSpan>> spans,
        List<WindowTurnBucket> windowTurns)
    {
        if (spans.Count == 0 || windowTurns.Count == 0)
            return false;

        int total = 0;
        int attributed = 0;
        foreach (var item in windowTurns)
        {
            if (item.TimestampMs <= 0)
                continue;

            total++;
            if (string.IsNullOrEmpty(item.SourceRootDir) || !spans.TryGetValue(item.SourceRootDir, out var rootSpans))
                continue;

            long to = item.TimestampMs;
            long from = item.Bucket.CallCount > 1 ? (to / 60_000L) * 60_000L : to;
            if (OwnerAt(rootSpans, from, to) is not null)
                attributed++;
        }

        return total > 0 && attributed * 2 >= total;
    }

    internal static string? OwnerAt(IReadOnlyList<AttributionSpan> spans, long fromMs, long toMs)
    {
        if (spans.Count == 0)
            return null;

        int lo = 0;
        int hi = spans.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (spans[mid].ToMs <= fromMs)
                lo = mid + 1;
            else
                hi = mid;
        }

        if (lo >= spans.Count)
            return null;

        var span = spans[lo];
        return span.FromMs <= fromMs && toMs < span.ToMs
            ? span.AccountId
            : null;
    }

    internal static string NormalizeAttributionRootPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return string.Empty;

        var s = rawPath.Trim();
        if (s.StartsWith("antigravity:", StringComparison.OrdinalIgnoreCase))
            s = s["antigravity:".Length..];

        if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            s = @"\\" + s[@"\\?\UNC\".Length..];
        else if (s.StartsWith(@"\\?\", StringComparison.Ordinal))
            s = s[@"\\?\".Length..];

        s = s.Replace('/', '\\').TrimEnd('\\');
        if (s.Length >= 2 && char.IsAsciiLetter(s[0]) && s[1] == ':')
            s = char.ToUpperInvariant(s[0]) + s[1..];

        return s;
    }

    internal static string? NormalizeTierHint(string? subscriptionTier)
    {
        if (string.IsNullOrWhiteSpace(subscriptionTier))
            return null;

        var lower = subscriptionTier.Trim().ToLowerInvariant();
        if (lower.Length == 0 || lower == "unknown")
            return null;
        if (lower.Contains("ultra", StringComparison.Ordinal))
            return "ultra";
        if (lower.Contains("pro", StringComparison.Ordinal))
            return "pro";
        if (lower.Contains("free", StringComparison.Ordinal))
            return "free";
        return null;
    }

    private static bool IsThirdPartyModel(string? displayName, string? modelKey, string? providerName)
    {
        var probe = $"{displayName} {modelKey} {providerName}".ToLowerInvariant();
        return probe.Contains("claude", StringComparison.Ordinal)
            || probe.Contains("anthropic", StringComparison.Ordinal)
            || probe.Contains("gpt", StringComparison.Ordinal)
            || probe.Contains("openai", StringComparison.Ordinal);
    }

    private static bool IsGeminiPoolModel(string? displayName, string? modelKey, string? providerName)
    {
        if (string.Equals(providerName, "Google Gemini", StringComparison.OrdinalIgnoreCase))
            return true;

        var probe = $"{displayName} {modelKey}".ToLowerInvariant();
        return probe.Contains("gemini", StringComparison.Ordinal)
            || probe.Contains("orchestrator", StringComparison.Ordinal)
            || probe.Contains("hydrogen", StringComparison.Ordinal)
            || probe.Contains("neon", StringComparison.Ordinal)
            || probe.Contains("argon", StringComparison.Ordinal)
            || probe.Contains("carbon", StringComparison.Ordinal);
    }

    private static List<CalibrationAccountMeta> LoadAccountMetas(
        string cockpitDir,
        string historyPath,
        OverlaySnapshot? liveSnapshot)
    {
        var list = new List<CalibrationAccountMeta>();
        var byId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        string? currentAccountId = null;
        string? currentEmail = TryReadCurrentAccountEmail(Path.Combine(cockpitDir, "current_account.json"));

        var accountsDbPath = Path.Combine(cockpitDir, "antigravity_accounts.sqlite");
        if (File.Exists(accountsDbPath))
        {
            using var db = WinSqlite3.Database.TryOpenReadOnly(accountsDbPath, busyTimeoutMs: 500, hasWal: true);
            if (db is not null)
            {
                long source = 0;
                using (var stateStmt = db.TryPrepare("SELECT state FROM account_index_state WHERE singleton = 1 LIMIT 1"))
                {
                    if (stateStmt is not null && stateStmt.Step())
                    {
                        var stateJson = stateStmt.GetString(0);
                        ParseAccountIndexState(stateJson, out source, out currentAccountId);
                    }
                }

                var stmt = db.TryPrepare("SELECT account_id, email, created_at, plan_type FROM summaries WHERE source = ?1 ORDER BY position");
                bool hasPlanCol = stmt is not null;
                stmt ??= db.TryPrepare("SELECT account_id, email, created_at FROM summaries WHERE source = ?1 ORDER BY position");
                if (stmt is not null)
                {
                    using (stmt)
                    {
                        stmt.BindInt64(1, source);
                        while (stmt.Step())
                        {
                            var id = stmt.GetString(0).Trim();
                            if (string.IsNullOrEmpty(id))
                                continue;

                            var email = stmt.GetString(1).Trim();
                            if (string.IsNullOrEmpty(email))
                                email = id;
                            long createdAt = stmt.GetInt64(2);
                            string? planType = hasPlanCol && !stmt.IsNull(3) ? stmt.GetString(3).Trim() : null;

                            bool isActive = currentAccountId is not null
                                ? string.Equals(id, currentAccountId, StringComparison.OrdinalIgnoreCase)
                                : (currentEmail is not null && string.Equals(email, currentEmail, StringComparison.OrdinalIgnoreCase));

                            byId[id] = list.Count;
                            list.Add(new CalibrationAccountMeta(
                                AccountId: id,
                                Email: email,
                                CreatedAt: createdAt,
                                TierHint: NormalizeTierHint(planType),
                                IsActive: isActive,
                                LiveWeeklyRemaining: null,
                                LiveFiveHourRemaining: null));
                        }
                    }
                }
            }
        }

        // Merge live overlay snapshot for subscription tier & real-time remaining percentages
        if (liveSnapshot is not null)
        {
            var liveAccounts = new List<AccountQuotaState>();
            if (liveSnapshot.ActiveAccount is not null)
                liveAccounts.Add(liveSnapshot.ActiveAccount);
            liveAccounts.AddRange(liveSnapshot.OtherAccounts);

            bool anyLiveCurrent = liveAccounts.Any(a => a.IsCurrent);
            if (anyLiveCurrent)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].IsActive)
                        list[i] = list[i] with { IsActive = false };
                }
            }

            foreach (var live in liveAccounts)
            {
                int idx = -1;
                if (!string.IsNullOrWhiteSpace(live.Id) && byId.TryGetValue(live.Id, out var idIdx))
                {
                    idx = idIdx;
                }
                else if (!string.IsNullOrWhiteSpace(live.Email))
                {
                    idx = list.FindIndex(a => string.Equals(a.Email, live.Email, StringComparison.OrdinalIgnoreCase));
                }

                var liveTier = NormalizeTierHint(live.SubscriptionTier);
                int? liveWk = live.Weekly?.Percentage;
                int? live5h = live.FiveHour?.Percentage;

                if (idx >= 0)
                {
                    var cur = list[idx];
                    list[idx] = cur with
                    {
                        Email = !string.IsNullOrWhiteSpace(live.Email) ? live.Email : cur.Email,
                        TierHint = liveTier ?? cur.TierHint,
                        IsActive = anyLiveCurrent ? live.IsCurrent : cur.IsActive,
                        LiveWeeklyRemaining = liveWk ?? cur.LiveWeeklyRemaining,
                        LiveFiveHourRemaining = live5h ?? cur.LiveFiveHourRemaining,
                    };
                }
                else if (!string.IsNullOrWhiteSpace(live.Id))
                {
                    byId[live.Id] = list.Count;
                    list.Add(new CalibrationAccountMeta(
                        AccountId: live.Id,
                        Email: !string.IsNullOrWhiteSpace(live.Email) ? live.Email : live.Id,
                        CreatedAt: 0,
                        TierHint: liveTier,
                        IsActive: live.IsCurrent,
                        LiveWeeklyRemaining: liveWk,
                        LiveFiveHourRemaining: live5h));
                }
            }
        }

        // Fallback when antigravity_accounts.sqlite is missing/empty: discover distinct accounts from history DB
        if (list.Count == 0 && File.Exists(historyPath))
        {
            using var hdb = WinSqlite3.Database.TryOpenReadOnly(historyPath, busyTimeoutMs: 500, hasWal: true);
            if (hdb is not null)
            {
                using var stmt = hdb.TryPrepare(
                    "SELECT account_id, MAX(account_created_at) FROM quota_observations WHERE platform = 'antigravity' GROUP BY account_id");
                if (stmt is not null)
                {
                    while (stmt.Step())
                    {
                        var id = stmt.GetString(0).Trim();
                        if (string.IsNullOrEmpty(id))
                            continue;
                        long createdAt = stmt.GetInt64(1);
                        list.Add(new CalibrationAccountMeta(
                            AccountId: id,
                            Email: id,
                            CreatedAt: createdAt,
                            TierHint: null,
                            IsActive: false,
                            LiveWeeklyRemaining: null,
                            LiveFiveHourRemaining: null));
                    }
                }
            }
        }

        return list;
    }

    private static (bool HasAnyRows, Dictionary<string, AccountObservationSeries> Observations) LoadQuotaObservations(
        string historyPath,
        IReadOnlyList<CalibrationAccountMeta> accountsMeta,
        long nowMs)
    {
        var obsByAcc = new Dictionary<string, AccountObservationSeries>(StringComparer.OrdinalIgnoreCase);
        using var db = WinSqlite3.Database.TryOpenReadOnly(historyPath, busyTimeoutMs: 500, hasWal: true);
        if (db is null)
            return (false, obsByAcc);

        using (var existsStmt = db.TryPrepare("SELECT 1 FROM sqlite_master WHERE type='table' AND name='quota_observations' LIMIT 1"))
        {
            if (existsStmt is null || !existsStmt.Step())
                return (false, obsByAcc);
        }

        long minObservedAt = nowMs - MaxCalibrationLookbackMs;
        bool hasAny = false;

        using var latestGenStmt = db.TryPrepare(
            "SELECT MAX(account_created_at) FROM quota_observations WHERE platform = 'antigravity' AND account_id = ?1");
        using var stmt = db.TryPrepare(
            """
            SELECT metric, observed_at, remaining, reset_at
            FROM quota_observations
            WHERE platform = 'antigravity'
              AND account_id = ?1
              AND account_created_at = ?2
              AND metric IN ('gemini-weekly', 'gemini-5h', '3p-weekly')
              AND observed_at >= ?3
            ORDER BY observed_at DESC
            LIMIT ?4
            """);

        if (stmt is null)
            return (false, obsByAcc);

        foreach (var meta in accountsMeta)
        {
            long createdAt = meta.CreatedAt;
            if (createdAt <= 0 && latestGenStmt is not null)
            {
                latestGenStmt.Reset();
                latestGenStmt.BindText(1, meta.AccountId);
                if (latestGenStmt.Step() && !latestGenStmt.IsNull(0))
                    createdAt = latestGenStmt.GetInt64(0);
            }

            stmt.Reset();
            stmt.BindText(1, meta.AccountId);
            stmt.BindInt64(2, createdAt);
            stmt.BindInt64(3, minObservedAt);
            stmt.BindInt64(4, MaxObservationsPerAccount);

            var series = new AccountObservationSeries();
            int count = 0;
            while (stmt.Step())
            {
                count++;
                var metric = stmt.GetString(0);
                long observedAt = stmt.GetInt64(1);
                int remaining = (int)Math.Clamp(stmt.GetInt64(2), 0, 100);
                long? resetAt = stmt.GetNullableInt64(3);
                var pt = new QuotaObservationPoint(observedAt, remaining, resetAt);

                switch (metric)
                {
                    case "gemini-weekly":
                        series.Weekly.Add(pt);
                        break;
                    case "gemini-5h":
                        series.FiveHour.Add(pt);
                        break;
                    case "3p-weekly":
                        series.ThirdParty.Add(pt);
                        break;
                }
            }

            if (count > 0)
            {
                series.Weekly.Reverse();
                series.FiveHour.Reverse();
                series.ThirdParty.Reverse();
                hasAny = true;
                obsByAcc[meta.AccountId] = series;
            }
        }

        return (hasAny, obsByAcc);
    }

    internal static Dictionary<string, List<AttributionSpan>> LoadAttributionSpans(string jsonPath)
    {
        var result = new Dictionary<string, List<AttributionSpan>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(jsonPath) || !File.Exists(jsonPath))
            return result;

        try
        {
            using var fs = new FileStream(jsonPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(fs);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return result;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!prop.Name.StartsWith("antigravity:", StringComparison.OrdinalIgnoreCase)
                    || prop.Value.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var normKey = NormalizeAttributionRootPath(prop.Name);
                if (string.IsNullOrEmpty(normKey))
                    continue;

                var spans = new List<AttributionSpan>();
                foreach (var item in prop.Value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                        continue;

                    string? accId = item.TryGetProperty("account_id", out var aEl) && aEl.ValueKind == JsonValueKind.String
                        ? aEl.GetString()
                        : null;
                    long from = item.TryGetProperty("from", out var fEl) && fEl.ValueKind == JsonValueKind.Number && fEl.TryGetInt64(out var fv)
                        ? fv
                        : 0;
                    long to = item.TryGetProperty("to", out var tEl) && tEl.ValueKind == JsonValueKind.Number && tEl.TryGetInt64(out var tv)
                        ? tv
                        : 0;

                    if (!string.IsNullOrWhiteSpace(accId) && from < to)
                        spans.Add(new AttributionSpan(accId.Trim(), from, to));
                }

                if (spans.Count > 0)
                {
                    spans.Sort((a, b) =>
                    {
                        int c = a.FromMs.CompareTo(b.FromMs);
                        return c != 0 ? c : a.ToMs.CompareTo(b.ToMs);
                    });
                    result[normKey] = spans;
                }
            }
        }
        catch
        {
            // Ignore partially written / unreadable attribution file
        }

        return result;
    }

    private static void ParseAccountIndexState(string stateJson, out long source, out string? currentId)
    {
        source = 0;
        currentId = null;
        if (string.IsNullOrWhiteSpace(stateJson))
            return;

        try
        {
            using var doc = JsonDocument.Parse(stateJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return;

            if (root.TryGetProperty("source", out var srcEl) && srcEl.ValueKind == JsonValueKind.Number && srcEl.TryGetInt64(out var srcVal))
                source = srcVal;

            if (root.TryGetProperty("current_id", out var cidEl) && cidEl.ValueKind == JsonValueKind.String)
                currentId = cidEl.GetString();
        }
        catch { }
    }

    private static string? TryReadCurrentAccountEmail(string jsonPath)
    {
        if (!File.Exists(jsonPath))
            return null;

        try
        {
            using var fs = new FileStream(jsonPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(fs);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("email", out var el)
                && el.ValueKind == JsonValueKind.String)
            {
                var email = el.GetString()?.Trim();
                return string.IsNullOrEmpty(email) ? null : email;
            }
        }
        catch { }

        return null;
    }

    private static double RoundUsd2(double val) =>
        !double.IsFinite(val) || val <= 0.0 ? 0.0 : Math.Round(val * 100.0) / 100.0;

    private static double RoundUsd4(double val) =>
        !double.IsFinite(val) || val <= 0.0 ? 0.0 : Math.Round(val * 10_000.0) / 10_000.0;
}
