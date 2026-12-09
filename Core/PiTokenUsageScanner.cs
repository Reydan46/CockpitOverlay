using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace CockpitOverlay.Core;

/// <summary>
/// Scans local Pi coding agent sessions (~/.pi/agent/sessions/**/*.jsonl and models.json)
/// in strictly read-only mode with incremental JSON caching.
/// </summary>
public sealed class PiTokenUsageScanner
{
    public const int CurrentCacheSchemaVersion = 1;
    private const long MaxReasonableCallDurationMs = 3_600_000L;

    private static readonly JsonSerializerOptions CacheJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly PiTokenUsageCacheJsonContext CacheJsonContext = new(CacheJsonOptions);

    private readonly string? cacheFilePath;
    private readonly object syncLock = new();
    private PiTokenUsageCacheDocument? memoryCache;

    public PiTokenUsageScanner(string? cacheFilePath = null)
    {
        this.cacheFilePath = cacheFilePath;
    }

    internal bool HasMemoryCache
    {
        get
        {
            lock (syncLock)
                return memoryCache is not null;
        }
    }

    public void ReleaseMemoryCache()
    {
        lock (syncLock)
        {
            memoryCache = null;
        }
    }

    public static (string AgentDir, string SessionsDir) ResolveDataDirectories(
        string? customPiDir = null,
        string? envAgentDirOverride = null,
        string? envSessionDirOverride = null)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (!string.IsNullOrWhiteSpace(customPiDir))
        {
            var full = ExpandTilde(customPiDir.Trim(), home)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            var nestedAgent = Path.Combine(full, "agent");
            if (Directory.Exists(Path.Combine(nestedAgent, "sessions")) || Directory.Exists(nestedAgent))
            {
                return (nestedAgent, Path.Combine(nestedAgent, "sessions"));
            }

            if (Path.GetFileName(full).Equals("sessions", StringComparison.OrdinalIgnoreCase))
            {
                var parent = Path.GetDirectoryName(full);
                return (string.IsNullOrEmpty(parent) ? full : parent, full);
            }

            return (full, Path.Combine(full, "sessions"));
        }

        var rawAgent = !string.IsNullOrWhiteSpace(envAgentDirOverride)
            ? envAgentDirOverride
            : Environment.GetEnvironmentVariable("PI_CODING_AGENT_DIR");

        var agentDir = !string.IsNullOrWhiteSpace(rawAgent)
            ? ExpandTilde(rawAgent.Trim(), home)
            : Path.Combine(home, ".pi", "agent");

        var rawSessions = !string.IsNullOrWhiteSpace(envSessionDirOverride)
            ? envSessionDirOverride
            : Environment.GetEnvironmentVariable("PI_CODING_AGENT_SESSION_DIR");

        var sessionsDir = !string.IsNullOrWhiteSpace(rawSessions)
            ? ExpandTilde(rawSessions.Trim(), home)
            : Path.Combine(agentDir, "sessions");

        return (agentDir, sessionsDir);
    }

    public static bool IsInstalled(
        string? customPiDir = null,
        bool checkPath = true,
        string? pathEnvOverride = null,
        string? envAgentDirOverride = null,
        string? envSessionDirOverride = null)
    {
        var (agentDir, sessionsDir) = ResolveDataDirectories(customPiDir, envAgentDirOverride, envSessionDirOverride);
        try
        {
            if (Directory.Exists(sessionsDir))
                return true;

            if (Directory.Exists(agentDir))
            {
                if (File.Exists(Path.Combine(agentDir, "settings.json"))
                    || File.Exists(Path.Combine(agentDir, "models.json"))
                    || File.Exists(Path.Combine(agentDir, "auth.json"))
                    || File.Exists(Path.Combine(agentDir, "models-store.json")))
                {
                    return true;
                }
            }
        }
        catch { }

        if (checkPath)
        {
            var pathEnv = pathEnvOverride ?? Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrWhiteSpace(pathEnv) && HasPiBinaryInPath(pathEnv))
                return true;
        }

        return false;
    }

    private static bool HasPiBinaryInPath(string pathEnv)
    {
        foreach (var rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = rawDir.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(dir))
                continue;

            try
            {
                if (!Directory.Exists(dir))
                    continue;

                if (File.Exists(Path.Combine(dir, "pi.exe")))
                    return true;

                foreach (var shimName in new[] { "pi.cmd", "pi.ps1", "pi.bat" })
                {
                    var shimPath = Path.Combine(dir, shimName);
                    var fi = new FileInfo(shimPath);
                    if (!fi.Exists || fi.Length <= 0 || fi.Length >= 16_384)
                        continue;

                    var content = File.ReadAllText(shimPath);
                    if (content.Contains("pi-coding-agent", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch { }
        }

        return false;
    }

    public TokenScanReport Scan(string? customPiDir = null, bool forceRescan = false)
    {
        var sw = Stopwatch.StartNew();
        var (agentDir, sessionsDir) = ResolveDataDirectories(customPiDir);
        bool agentExists = Directory.Exists(agentDir);
        bool sessionsExists = Directory.Exists(sessionsDir);

        var catalog = PiModelsCatalog.Load(Path.Combine(agentDir, "models.json"));

        lock (syncLock)
        {
            var cache = forceRescan ? new PiTokenUsageCacheDocument() : LoadCache();
            var nextCacheEntries = new Dictionary<string, PiCachedSessionRecord>(StringComparer.OrdinalIgnoreCase);

            var files = sessionsExists ? DiscoverSessionFiles(sessionsDir) : new List<ScannedSessionFile>();
            int checkedCount = files.Count;
            int cacheHits = 0;
            int cacheMisses = 0;
            bool cacheDirty = forceRescan;

            var slots = new PiSessionSlot[checkedCount];
            var misses = new List<PiParseMiss>();

            for (int i = 0; i < checkedCount; i++)
            {
                var file = files[i];
                PiCachedSessionRecord? parsed = null;

                if (!forceRescan
                    && cache.Entries.TryGetValue(file.Path, out var existing)
                    && existing.Fingerprint.Equals(file.Fingerprint))
                {
                    parsed = existing;
                    cacheHits++;
                }
                else
                {
                    misses.Add(new PiParseMiss(i, file));
                    cacheMisses++;
                    cacheDirty = true;
                }

                slots[i] = new PiSessionSlot
                {
                    File = file,
                    Parsed = parsed,
                };
            }

            if (misses.Count == 1)
            {
                var m = misses[0];
                var rec = ParseSessionFile(m.File.Path, m.File.Fingerprint);
                rec.Fingerprint = CaptureFingerprint(m.File.Path);
                slots[m.SlotIndex].Parsed = rec;
            }
            else if (misses.Count > 1)
            {
                var parsedMisses = new PiCachedSessionRecord[misses.Count];
                var parallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8),
                };
                Parallel.For(0, misses.Count, parallelOptions, idx =>
                {
                    var m = misses[idx];
                    var rec = ParseSessionFile(m.File.Path, m.File.Fingerprint);
                    rec.Fingerprint = CaptureFingerprint(m.File.Path);
                    parsedMisses[idx] = rec;
                });

                for (int i = 0; i < misses.Count; i++)
                    slots[misses[i].SlotIndex].Parsed = parsedMisses[i];
            }

            var sessionsById = new Dictionary<string, SessionUsageEntry>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < slots.Length; i++)
            {
                ref readonly var slot = ref slots[i];
                var rec = slot.Parsed;
                if (rec is null)
                    continue;

                nextCacheEntries[slot.File.Path] = rec;
                var entry = BuildSessionEntry(slot.File, rec, catalog);

                if (!sessionsById.TryGetValue(entry.ConversationId, out var existingEntry)
                    || entry.Buckets.Sum(b => b.TotalTokens) > existingEntry.Buckets.Sum(b => b.TotalTokens))
                {
                    sessionsById[entry.ConversationId] = entry;
                }
            }

            if (cacheDirty || nextCacheEntries.Count != cache.Entries.Count)
            {
                memoryCache = new PiTokenUsageCacheDocument
                {
                    SchemaVersion = CurrentCacheSchemaVersion,
                    Entries = nextCacheEntries,
                };
                SaveCache(memoryCache);
            }

            var sessions = sessionsById.Values.ToList();
            sessions.Sort((a, b) => b.LastModifiedAtMs.CompareTo(a.LastModifiedAtMs));
            sw.Stop();

            return new TokenScanReport(
                IdeDataDir: sessionsDir,
                CliDataDir: agentDir,
                IdeDirExists: sessionsExists,
                CliDirExists: agentExists,
                DbFilesChecked: checkedCount,
                CacheHits: cacheHits,
                CacheMisses: cacheMisses,
                DurationMs: sw.ElapsedMilliseconds,
                SyncedAt: DateTimeOffset.Now,
                Sessions: sessions);
        }
    }

    private static SessionUsageEntry BuildSessionEntry(
        ScannedSessionFile file,
        PiCachedSessionRecord rec,
        PiModelsCatalog catalog)
    {
        var id = NullIfWhiteSpace(rec.SessionId)
            ?? TryExtractUuidFromSessionFileName(file.Path)
            ?? Path.GetFileNameWithoutExtension(file.Path);

        var (wsPath, wsName) = TokenUsageScanner.NormalizeWorkspace(rec.Cwd);

        long createdMs = rec.CreatedAtMs;
        long lastModMs = rec.MaxTsMs > 0 ? rec.MaxTsMs : file.MtimeMs;
        if (createdMs <= 0)
            createdMs = lastModMs;

        var resolvedBuckets = new List<GenerationTurnBucket>(rec.Buckets.Count);
        int totalCalls = 0;
        foreach (var b in rec.Buckets)
        {
            var provRaw = NullIfWhiteSpace(b.ProviderRaw) ?? string.Empty;
            var modRaw = NullIfWhiteSpace(b.ModelRaw) ?? string.Empty;
            var modelKey = string.IsNullOrEmpty(provRaw)
                ? modRaw.ToLowerInvariant()
                : $"{provRaw.ToLowerInvariant()}/{modRaw.ToLowerInvariant()}";
            var modelDisplay = catalog.ResolveModelDisplayName(provRaw, modRaw);
            var providerDisplay = catalog.ResolveProviderDisplayName(provRaw);

            totalCalls += b.CallCount;
            resolvedBuckets.Add(new GenerationTurnBucket(
                TimestampMs: b.TimestampMs,
                ModelKey: modelKey,
                ModelDisplayName: modelDisplay,
                ProviderName: providerDisplay,
                CallCount: b.CallCount,
                InputTokens: b.InputTokens,
                ThinkingTokens: b.ThinkingTokens,
                OutputTokens: b.OutputTokens,
                CacheReadTokens: b.CacheReadTokens,
                CacheWriteTokens: b.CacheWriteTokens,
                TtftMs: 0,
                StreamDurationMs: b.StreamDurationMs,
                TimedCallCount: 0,
                TimedGeneratedTokens: b.TimedGeneratedTokens,
                RecordedCostUsd: b.RecordedCostUsd,
                RecordedCacheSavingsUsd: b.RecordedCacheSavingsUsd));
        }

        int stepCount = Math.Max(rec.UserMessageCount, totalCalls);
        var title = TokenUsageScanner.ResolveTitle(id, rec.SessionName, rec.FirstUserPreview, null);
        var dataState = resolvedBuckets.Count > 0
            ? SessionDataState.SqliteExact
            : SessionDataState.EmptySession;

        return new SessionUsageEntry(
            ConversationId: id,
            Title: title,
            WorkspaceName: wsName,
            WorkspacePath: wsPath,
            Surface: SessionSurfaceKind.Cli,
            IsCliBacking: true,
            DataState: dataState,
            AgentName: null,
            ParentConversationId: null,
            GroupId: null,
            StepCount: stepCount,
            CreatedAtMs: createdMs,
            LastModifiedAtMs: lastModMs,
            Buckets: resolvedBuckets,
            Provider: TokenProviderKind.Pi);
    }

    private static List<ScannedSessionFile> DiscoverSessionFiles(string sessionsDir)
    {
        var result = new List<ScannedSessionFile>();
        try
        {
            foreach (var fi in new DirectoryInfo(sessionsDir).EnumerateFiles("*.jsonl", SearchOption.AllDirectories))
            {
                try
                {
                    long mtimeMs = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds();
                    result.Add(new ScannedSessionFile(
                        Path: fi.FullName,
                        Fingerprint: new PiJsonlFingerprint(fi.Length, mtimeMs),
                        MtimeMs: mtimeMs));
                }
                catch { }
            }
        }
        catch { }

        return result;
    }

    internal static PiCachedSessionRecord ParseSessionFile(string filePath, PiJsonlFingerprint fp)
    {
        string? sessionId = null;
        string? cwd = null;
        string? sessionName = null;
        string? firstUserPreview = null;
        string? currentProvider = null;
        string? currentModel = null;
        long createdAtMs = 0;
        long maxTsMs = 0;
        int userMessageCount = 0;

        var dedupCalls = new Dictionary<string, RawPiCall>(StringComparer.Ordinal);
        var lastInputRateByModel = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        int lineNumber = 0;

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 65536);
            using var reader = new StreamReader(fs);

            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                lineNumber++;
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                if (IsSkippableRecord(line))
                    continue;

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                        continue;

                    var type = GetStringProp(root, "type");
                    if (string.IsNullOrEmpty(type))
                        continue;

                    long lineTsMs = TryGetTimestampMs(root, "timestamp");
                    if (lineTsMs > 0)
                    {
                        if (createdAtMs <= 0 || lineTsMs < createdAtMs)
                            createdAtMs = lineTsMs;
                        if (lineTsMs > maxTsMs)
                            maxTsMs = lineTsMs;
                    }

                    switch (type)
                    {
                        case "session":
                        {
                            sessionId ??= NullIfWhiteSpace(GetStringProp(root, "id"));
                            cwd ??= NullIfWhiteSpace(GetStringProp(root, "cwd"));
                            break;
                        }

                        case "session_info":
                        {
                            var name = NullIfWhiteSpace(GetStringProp(root, "name"));
                            if (name is not null)
                                sessionName = name;
                            break;
                        }

                        case "model_change":
                        {
                            var prov = NullIfWhiteSpace(GetStringProp(root, "provider"));
                            var mod = NullIfWhiteSpace(GetStringProp(root, "modelId"));
                            if (prov is not null)
                                currentProvider = prov;
                            if (mod is not null)
                                currentModel = mod;
                            break;
                        }

                        case "message":
                        {
                            if (!root.TryGetProperty("message", out var msgElem) || msgElem.ValueKind != JsonValueKind.Object)
                                break;

                            var role = GetStringProp(msgElem, "role");
                            if (role == "user")
                            {
                                userMessageCount++;
                                long msgTs = TryGetTimestampMs(msgElem, "timestamp");
                                if (msgTs > maxTsMs)
                                    maxTsMs = msgTs;
                                if (firstUserPreview is null)
                                    firstUserPreview = ExtractUserPreview(msgElem);
                                break;
                            }

                            if (role != "assistant")
                                break;

                            var prov = NullIfWhiteSpace(GetStringProp(msgElem, "provider")) ?? currentProvider ?? string.Empty;
                            var mod = NullIfWhiteSpace(GetStringProp(msgElem, "model"))
                                ?? NullIfWhiteSpace(GetStringProp(msgElem, "responseModel"))
                                ?? currentModel
                                ?? string.Empty;
                            if (!string.IsNullOrEmpty(prov))
                                currentProvider = prov;
                            if (!string.IsNullOrEmpty(mod))
                                currentModel = mod;

                            long msgTsMs = lineTsMs > 0
                                ? lineTsMs
                                : TryGetTimestampMs(msgElem, "timestamp");
                            if (msgTsMs > maxTsMs)
                                maxTsMs = msgTsMs;

                            if (!msgElem.TryGetProperty("usage", out var usageElem) || usageElem.ValueKind != JsonValueKind.Object)
                                break;

                            long durationMs = GetInt64Prop(msgElem, "durationMs");
                            if (durationMs < 0 || durationMs > MaxReasonableCallDurationMs)
                                durationMs = 0;

                            var dedupKey = NullIfWhiteSpace(GetStringProp(msgElem, "responseId"))
                                ?? NullIfWhiteSpace(GetStringProp(root, "id"))
                                ?? $"line:{lineNumber}";

                            long callTs = msgTsMs > 0 ? msgTsMs : (maxTsMs > 0 ? maxTsMs : fp.FileMtimeMs);
                            RecordUsageCall(
                                dedupCalls,
                                lastInputRateByModel,
                                dedupKey,
                                callTs,
                                prov,
                                mod,
                                usageElem,
                                durationMs);
                            break;
                        }

                        case "compaction":
                        case "branch_summary":
                        {
                            if (!root.TryGetProperty("usage", out var usageElem) || usageElem.ValueKind != JsonValueKind.Object)
                                break;

                            var dedupKey = NullIfWhiteSpace(GetStringProp(root, "id")) ?? $"line:{lineNumber}";
                            long callTs = lineTsMs > 0 ? lineTsMs : (maxTsMs > 0 ? maxTsMs : fp.FileMtimeMs);
                            RecordUsageCall(
                                dedupCalls,
                                lastInputRateByModel,
                                dedupKey,
                                callTs,
                                currentProvider ?? string.Empty,
                                currentModel ?? string.Empty,
                                usageElem,
                                durationMs: 0);
                            break;
                        }

                        case "usage":
                        {
                            if (!root.TryGetProperty("usage", out var usageElem) || usageElem.ValueKind != JsonValueKind.Object)
                                break;

                            var prov = NullIfWhiteSpace(GetStringProp(root, "provider")) ?? currentProvider ?? string.Empty;
                            var mod = NullIfWhiteSpace(GetStringProp(root, "model")) ?? currentModel ?? string.Empty;
                            var dedupKey = NullIfWhiteSpace(GetStringProp(root, "id")) ?? $"line:{lineNumber}";
                            long callTs = lineTsMs > 0 ? lineTsMs : (maxTsMs > 0 ? maxTsMs : fp.FileMtimeMs);
                            RecordUsageCall(
                                dedupCalls,
                                lastInputRateByModel,
                                dedupKey,
                                callTs,
                                prov,
                                mod,
                                usageElem,
                                durationMs: 0);
                            break;
                        }
                    }
                }
                catch
                {
                    // Skip malformed JSON lines
                }
            }
        }
        catch
        {
            // Return partial or empty record on read error
        }

        var bucketMap = new Dictionary<(long MinuteMs, string ProviderKey, string ModelKey), PiCachedBucket>();
        foreach (var call in dedupCalls.Values)
        {
            long minuteKey = call.TimestampMs > 0 ? (call.TimestampMs / 60_000L) * 60_000L : 0;
            var provKey = call.ProviderRaw.ToLowerInvariant();
            var modKey = call.ModelRaw.ToLowerInvariant();
            var key = (minuteKey, provKey, modKey);

            long genTokens = call.ThinkingTokens + call.OutputTokens;
            long streamMs = call.DurationMs > 0 && genTokens > 0 ? call.DurationMs : 0;
            long timedGen = streamMs > 0 ? genTokens : 0;

            if (!bucketMap.TryGetValue(key, out var existing))
            {
                bucketMap[key] = new PiCachedBucket(
                    TimestampMs: call.TimestampMs,
                    ProviderRaw: call.ProviderRaw,
                    ModelRaw: call.ModelRaw,
                    CallCount: 1,
                    InputTokens: call.InputTokens,
                    ThinkingTokens: call.ThinkingTokens,
                    OutputTokens: call.OutputTokens,
                    CacheReadTokens: call.CacheReadTokens,
                    CacheWriteTokens: call.CacheWriteTokens,
                    StreamDurationMs: streamMs,
                    TimedGeneratedTokens: timedGen,
                    RecordedCostUsd: call.RecordedCostUsd,
                    RecordedCacheSavingsUsd: call.RecordedCacheSavingsUsd);
            }
            else
            {
                double? mergedCost = (existing.RecordedCostUsd.HasValue && call.RecordedCostUsd.HasValue)
                    ? existing.RecordedCostUsd.Value + call.RecordedCostUsd.Value
                    : (existing.RecordedCostUsd ?? call.RecordedCostUsd);
                double? mergedSavings = (existing.RecordedCacheSavingsUsd.HasValue || call.RecordedCacheSavingsUsd.HasValue)
                    ? (existing.RecordedCacheSavingsUsd ?? 0.0) + (call.RecordedCacheSavingsUsd ?? 0.0)
                    : null;

                bucketMap[key] = existing with
                {
                    CallCount = existing.CallCount + 1,
                    InputTokens = existing.InputTokens + call.InputTokens,
                    ThinkingTokens = existing.ThinkingTokens + call.ThinkingTokens,
                    OutputTokens = existing.OutputTokens + call.OutputTokens,
                    CacheReadTokens = existing.CacheReadTokens + call.CacheReadTokens,
                    CacheWriteTokens = existing.CacheWriteTokens + call.CacheWriteTokens,
                    StreamDurationMs = existing.StreamDurationMs + streamMs,
                    TimedGeneratedTokens = existing.TimedGeneratedTokens + timedGen,
                    RecordedCostUsd = mergedCost,
                    RecordedCacheSavingsUsd = mergedSavings,
                };
            }
        }

        var buckets = bucketMap.Values
            .OrderBy(b => b.TimestampMs)
            .ThenBy(b => b.ProviderRaw, StringComparer.OrdinalIgnoreCase)
            .ThenBy(b => b.ModelRaw, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new PiCachedSessionRecord
        {
            Fingerprint = fp,
            SessionId = sessionId,
            Cwd = cwd,
            SessionName = sessionName,
            FirstUserPreview = firstUserPreview,
            UserMessageCount = userMessageCount,
            CreatedAtMs = createdAtMs,
            MaxTsMs = maxTsMs,
            Buckets = buckets,
        };
    }

    private static void RecordUsageCall(
        Dictionary<string, RawPiCall> dedupCalls,
        Dictionary<string, double> lastInputRateByModel,
        string dedupKey,
        long timestampMs,
        string providerRaw,
        string modelRaw,
        JsonElement usageElem,
        long durationMs)
    {
        long inputTokens = Math.Max(0, GetInt64Prop(usageElem, "input"));
        long rawOutput = Math.Max(0, GetInt64Prop(usageElem, "output"));
        long cacheRead = Math.Max(0, GetInt64Prop(usageElem, "cacheRead"));
        long cacheWrite = Math.Max(0, GetInt64Prop(usageElem, "cacheWrite"));
        long rawReasoning = Math.Max(0, GetInt64Prop(usageElem, "reasoning"));

        // In pi-ai, usage.reasoning is a subset of usage.output.
        long thinking = Math.Clamp(rawReasoning, 0, rawOutput);
        long pureOutput = Math.Max(0, rawOutput - thinking);

        if (inputTokens == 0 && cacheRead == 0 && cacheWrite == 0 && thinking == 0 && pureOutput == 0)
            return;

        double? recordedCostUsd = null;
        double? recordedCacheSavingsUsd = null;
        if (usageElem.TryGetProperty("cost", out var costElem) && costElem.ValueKind == JsonValueKind.Object)
        {
            double cIn = Math.Max(0.0, GetDoubleProp(costElem, "input"));
            double cOut = Math.Max(0.0, GetDoubleProp(costElem, "output"));
            double cCr = Math.Max(0.0, GetDoubleProp(costElem, "cacheRead"));
            double cCw = Math.Max(0.0, GetDoubleProp(costElem, "cacheWrite"));
            double? cTot = TryGetDoubleProp(costElem, "total");
            double resolvedTotal = cTot is { } t && double.IsFinite(t) && t >= 0.0
                ? t
                : cIn + cOut + cCr + cCw;

            recordedCostUsd = resolvedTotal;

            var modelRateKey = $"{providerRaw}/{modelRaw}";
            if (inputTokens > 0 && cIn > 0.0)
                lastInputRateByModel[modelRateKey] = cIn / inputTokens;

            if (cacheRead > 0 && lastInputRateByModel.TryGetValue(modelRateKey, out var knownInputRate) && knownInputRate > 0.0)
            {
                double cacheReadRate = cCr / cacheRead;
                recordedCacheSavingsUsd = Math.Max(0.0, cacheRead * (knownInputRate - cacheReadRate));
            }
            else
            {
                recordedCacheSavingsUsd = 0.0;
            }
        }

        var candidate = new RawPiCall(
            TimestampMs: timestampMs,
            ProviderRaw: providerRaw,
            ModelRaw: modelRaw,
            InputTokens: inputTokens,
            ThinkingTokens: thinking,
            OutputTokens: pureOutput,
            CacheReadTokens: cacheRead,
            CacheWriteTokens: cacheWrite,
            RawOutputTokens: rawOutput,
            DurationMs: durationMs,
            RecordedCostUsd: recordedCostUsd,
            RecordedCacheSavingsUsd: recordedCacheSavingsUsd);

        if (!dedupCalls.TryGetValue(dedupKey, out var existing)
            || candidate.RawOutputTokens >= existing.RawOutputTokens)
        {
            dedupCalls[dedupKey] = candidate;
        }
    }

    private static bool IsSkippableRecord(string line)
    {
        var span = line.AsSpan().TrimStart();
        if (span.StartsWith("{\"type\":\"thinking_level_change", StringComparison.Ordinal)
            || span.StartsWith("{\"type\":\"context_edit", StringComparison.Ordinal)
            || span.StartsWith("{\"type\":\"custom", StringComparison.Ordinal)
            || span.StartsWith("{\"type\":\"label", StringComparison.Ordinal))
        {
            return true;
        }

        if (span.StartsWith("{\"type\":\"message", StringComparison.Ordinal)
            && line.Contains("\"role\":\"toolResult\"", StringComparison.Ordinal)
            && !line.Contains("\"role\":\"assistant\"", StringComparison.Ordinal)
            && !line.Contains("\"role\":\"user\"", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    internal static string FormatPiProviderDisplayName(string? providerRaw)
    {
        if (string.IsNullOrWhiteSpace(providerRaw))
            return "Pi";

        var trimmed = providerRaw.Trim();
        var formatted = trimmed.ToLowerInvariant() switch
        {
            "deepseek" => "DeepSeek",
            "openai" => "OpenAI",
            "anthropic" => "Anthropic",
            "google" => "Google",
            "local" => "Local",
            "ollama" => "Ollama",
            "lmstudio" => "LM Studio",
            "openrouter" => "OpenRouter",
            "xai" => "xAI",
            _ => FormatSpaceSeparatedTitle(trimmed),
        };

        return formatted.StartsWith("Pi", StringComparison.OrdinalIgnoreCase)
            ? formatted
            : $"Pi · {formatted}";
    }

    internal static string FormatPiModelDisplayName(string? rawModel)
    {
        if (string.IsNullOrWhiteSpace(rawModel))
            return "Pi Model";

        var trimmed = rawModel.Trim();
        var parts = trimmed.Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return trimmed;

        var tokens = new List<string>(parts.Length);
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            if (p.Equals("deepseek", StringComparison.OrdinalIgnoreCase))
            {
                tokens.Add("DeepSeek");
                continue;
            }
            if (p.Equals("gpt", StringComparison.OrdinalIgnoreCase))
            {
                tokens.Add("GPT");
                continue;
            }
            if (p.Equals("oss", StringComparison.OrdinalIgnoreCase))
            {
                tokens.Add("OSS");
                continue;
            }
            if (p.Equals("glm", StringComparison.OrdinalIgnoreCase))
            {
                tokens.Add("GLM");
                continue;
            }

            if (p.Length >= 2 && (p[0] == 'v' || p[0] == 'V') && char.IsAsciiDigit(p[1]))
            {
                tokens.Add("V" + p[1..]);
                continue;
            }

            tokens.Add(char.ToUpperInvariant(p[0]) + p[1..]);
        }

        return string.Join(' ', tokens);
    }

    private static string FormatSpaceSeparatedTitle(string raw)
    {
        var parts = raw.Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return raw;

        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            parts[i] = p.Equals("vpn", StringComparison.OrdinalIgnoreCase)
                ? "VPN"
                : char.ToUpperInvariant(p[0]) + p[1..];
        }
        return string.Join(' ', parts);
    }

    private static string? ExtractUserPreview(JsonElement userMsg)
    {
        if (!userMsg.TryGetProperty("content", out var contentElem))
            return null;

        if (contentElem.ValueKind == JsonValueKind.String)
            return CleanPreviewText(contentElem.GetString());

        if (contentElem.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in contentElem.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                if (!string.Equals(GetStringProp(item, "type"), "text", StringComparison.Ordinal))
                    continue;

                var candidate = CleanPreviewText(GetStringProp(item, "text"));
                if (candidate is not null)
                    return candidate;
            }
        }

        return null;
    }

    private static string? CleanPreviewText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('<')
            || trimmed.StartsWith("This is a system-generated", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var line = trimmed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        if (string.IsNullOrWhiteSpace(line))
            return null;

        return line.Length > 68 ? line[..65].TrimEnd() + "…" : line;
    }

    private static string? TryExtractUuidFromSessionFileName(string filePath)
    {
        var stem = Path.GetFileNameWithoutExtension(filePath);
        if (stem.Length >= 36)
        {
            var candidate = stem[^36..];
            if (Guid.TryParseExact(candidate, "D", out _))
                return candidate;
        }
        return null;
    }

    private static string ExpandTilde(string path, string home)
    {
        if (path == "~")
            return Path.GetFullPath(home);

        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            return Path.GetFullPath(Path.Combine(home, path[2..]));

        return Path.GetFullPath(path);
    }

    private static long TryGetTimestampMs(JsonElement obj, string propName)
    {
        if (!obj.TryGetProperty(propName, out var el))
            return 0;

        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var num))
            return num > 0 && num < 10_000_000_000L ? num * 1000L : num;

        if (el.ValueKind == JsonValueKind.String)
        {
            var raw = el.GetString();
            if (!string.IsNullOrWhiteSpace(raw)
                && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
            {
                return dto.ToUnixTimeMilliseconds();
            }
        }

        return 0;
    }

    private static string GetStringProp(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? string.Empty
            : string.Empty;

    private static long GetInt64Prop(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var val)
            ? val
            : 0;

    private static double GetDoubleProp(JsonElement obj, string name) =>
        TryGetDoubleProp(obj, name) ?? 0.0;

    private static double? TryGetDoubleProp(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var val)
            ? val
            : null;

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static PiJsonlFingerprint CaptureFingerprint(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (fi.Exists)
                return new PiJsonlFingerprint(fi.Length, new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds());
        }
        catch { }

        return default;
    }

    private PiTokenUsageCacheDocument LoadCache()
    {
        if (memoryCache is not null)
            return memoryCache;

        var path = ResolveCachePath();
        if (!string.IsNullOrEmpty(path) && File.Exists(path))
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 65536);
                var doc = JsonSerializer.Deserialize(fs, CacheJsonContext.PiTokenUsageCacheDocument);
                if (doc is not null && doc.SchemaVersion == CurrentCacheSchemaVersion && doc.Entries is not null)
                {
                    memoryCache = new PiTokenUsageCacheDocument
                    {
                        SchemaVersion = CurrentCacheSchemaVersion,
                        Entries = new Dictionary<string, PiCachedSessionRecord>(doc.Entries, StringComparer.OrdinalIgnoreCase),
                    };
                    return memoryCache;
                }
            }
            catch { }
        }

        memoryCache = new PiTokenUsageCacheDocument();
        return memoryCache;
    }

    private void SaveCache(PiTokenUsageCacheDocument doc)
    {
        var path = ResolveCachePath();
        if (string.IsNullOrEmpty(path))
            return;

        var tmpPath = path + ".tmp";
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 65536))
            {
                JsonSerializer.Serialize(fs, doc, CacheJsonContext.PiTokenUsageCacheDocument);
            }
            File.Move(tmpPath, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmpPath); } catch { }
        }
    }

    private string ResolveCachePath() =>
        cacheFilePath ?? Path.Combine(AppContext.BaseDirectory, "token-usage-cache-pi.json");

    internal sealed class PiModelsCatalog
    {
        private readonly Dictionary<string, string> providerDisplayNames = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(string ProviderId, string ModelId), string> exactModelNames = new();
        private readonly Dictionary<string, string> fallbackModelNames = new(StringComparer.OrdinalIgnoreCase);

        public static PiModelsCatalog Empty { get; } = new();

        public static PiModelsCatalog Load(string modelsJsonPath)
        {
            if (string.IsNullOrWhiteSpace(modelsJsonPath) || !File.Exists(modelsJsonPath))
                return Empty;

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(modelsJsonPath));
                if (doc.RootElement.ValueKind != JsonValueKind.Object
                    || !doc.RootElement.TryGetProperty("providers", out var providersElem)
                    || providersElem.ValueKind != JsonValueKind.Object)
                {
                    return Empty;
                }

                var catalog = new PiModelsCatalog();
                foreach (var provProp in providersElem.EnumerateObject())
                {
                    var provId = provProp.Name.Trim();
                    if (string.IsNullOrEmpty(provId) || provProp.Value.ValueKind != JsonValueKind.Object)
                        continue;

                    var provName = NullIfWhiteSpace(GetStringProp(provProp.Value, "name"));
                    if (provName is not null)
                        catalog.providerDisplayNames[provId] = provName;

                    if (!provProp.Value.TryGetProperty("models", out var modelsElem) || modelsElem.ValueKind != JsonValueKind.Array)
                        continue;

                    foreach (var mElem in modelsElem.EnumerateArray())
                    {
                        if (mElem.ValueKind != JsonValueKind.Object)
                            continue;

                        var mId = NullIfWhiteSpace(GetStringProp(mElem, "id"));
                        var mName = NullIfWhiteSpace(GetStringProp(mElem, "name"));
                        if (mId is null || mName is null)
                            continue;

                        var cleaned = StripProviderPrefix(mName, provName);
                        catalog.exactModelNames[(provId.ToLowerInvariant(), mId.ToLowerInvariant())] = cleaned;
                        catalog.fallbackModelNames.TryAdd(mId, cleaned);
                    }
                }

                return catalog;
            }
            catch
            {
                return Empty;
            }
        }

        public string ResolveProviderDisplayName(string providerRaw)
        {
            if (!string.IsNullOrWhiteSpace(providerRaw)
                && providerDisplayNames.TryGetValue(providerRaw.Trim(), out var configured)
                && !string.IsNullOrWhiteSpace(configured))
            {
                return configured.StartsWith("Pi", StringComparison.OrdinalIgnoreCase)
                    ? configured
                    : $"Pi · {configured}";
            }

            return FormatPiProviderDisplayName(providerRaw);
        }

        public string ResolveModelDisplayName(string providerRaw, string modelRaw)
        {
            if (!string.IsNullOrWhiteSpace(modelRaw))
            {
                var modKey = modelRaw.Trim().ToLowerInvariant();
                if (!string.IsNullOrWhiteSpace(providerRaw)
                    && exactModelNames.TryGetValue((providerRaw.Trim().ToLowerInvariant(), modKey), out var exact))
                {
                    return exact;
                }

                if (fallbackModelNames.TryGetValue(modelRaw.Trim(), out var byId))
                    return byId;
            }

            return FormatPiModelDisplayName(modelRaw);
        }

        internal static string StripProviderPrefix(string modelName, string? providerDisplayName)
        {
            var trimmed = modelName.Trim();
            if (string.IsNullOrWhiteSpace(providerDisplayName))
                return trimmed;

            var prov = providerDisplayName.Trim();
            var candidates = new List<string>(2) { prov };
            int sepIdx = prov.IndexOfAny(['·', '-', '|']);
            if (sepIdx > 0)
            {
                var head = prov[..sepIdx].Trim();
                if (!string.IsNullOrEmpty(head) && !string.Equals(head, prov, StringComparison.OrdinalIgnoreCase))
                    candidates.Add(head);
            }

            foreach (var prefix in candidates)
            {
                if (!trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                var rest = trimmed[prefix.Length..].TrimStart();
                if (rest.Length == 0)
                    continue;

                if (rest[0] is '·' or '-' or '|' or ':' or '/')
                {
                    var afterSep = rest[1..].TrimStart();
                    if (!string.IsNullOrWhiteSpace(afterSep))
                        return afterSep;
                }
            }

            return trimmed;
        }
    }

    private readonly record struct ScannedSessionFile(
        string Path,
        PiJsonlFingerprint Fingerprint,
        long MtimeMs);

    private readonly record struct PiParseMiss(
        int SlotIndex,
        ScannedSessionFile File);

    private struct PiSessionSlot
    {
        public ScannedSessionFile File;
        public PiCachedSessionRecord? Parsed;
    }

    private readonly record struct RawPiCall(
        long TimestampMs,
        string ProviderRaw,
        string ModelRaw,
        long InputTokens,
        long ThinkingTokens,
        long OutputTokens,
        long CacheReadTokens,
        long CacheWriteTokens,
        long RawOutputTokens,
        long DurationMs,
        double? RecordedCostUsd,
        double? RecordedCacheSavingsUsd);
}

internal readonly record struct PiJsonlFingerprint(
    long FileSize,
    long FileMtimeMs);

internal sealed record PiCachedBucket(
    long TimestampMs,
    string ProviderRaw,
    string ModelRaw,
    int CallCount,
    long InputTokens,
    long ThinkingTokens,
    long OutputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long StreamDurationMs = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long TimedGeneratedTokens = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? RecordedCostUsd = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? RecordedCacheSavingsUsd = null);

internal sealed class PiCachedSessionRecord
{
    public PiJsonlFingerprint Fingerprint { get; set; }
    public string? SessionId { get; set; }
    public string? Cwd { get; set; }
    public string? SessionName { get; set; }
    public string? FirstUserPreview { get; set; }
    public int UserMessageCount { get; set; }
    public long CreatedAtMs { get; set; }
    public long MaxTsMs { get; set; }
    public List<PiCachedBucket> Buckets { get; set; } = new();
}

internal sealed class PiTokenUsageCacheDocument
{
    public int SchemaVersion { get; set; } = PiTokenUsageScanner.CurrentCacheSchemaVersion;
    public Dictionary<string, PiCachedSessionRecord> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PiTokenUsageCacheDocument))]
internal sealed partial class PiTokenUsageCacheJsonContext : JsonSerializerContext;
