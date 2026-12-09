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
/// Scans local Claude Code transcripts (~/.claude/projects/**/*.jsonl and subagents/agent-*.meta.json)
/// in strictly read-only mode, deduplicating streaming message records and maintaining an incremental JSON cache.
/// </summary>
public sealed class ClaudeTokenUsageScanner
{
    public const int CurrentCacheSchemaVersion = 1;

    private static readonly JsonSerializerOptions CacheJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly ClaudeTokenUsageCacheJsonContext CacheJsonContext = new(CacheJsonOptions);

    private readonly string? cacheFilePath;
    private readonly object syncLock = new();
    private ClaudeTokenUsageCacheDocument? memoryCache;

    public ClaudeTokenUsageScanner(string? cacheFilePath = null)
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

    public static string ResolveProjectsDirectory(string? customClaudeDir = null)
    {
        if (string.IsNullOrWhiteSpace(customClaudeDir))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".claude", "projects");
        }

        var full = Path.GetFullPath(customClaudeDir.Trim());
        var nestedProjects = Path.Combine(full, "projects");
        if (Directory.Exists(nestedProjects))
            return nestedProjects;

        return full;
    }

    public TokenScanReport Scan(string? customClaudeDir = null, bool forceRescan = false)
    {
        var sw = Stopwatch.StartNew();
        var projectsDir = ResolveProjectsDirectory(customClaudeDir);
        var claudeRoot = Path.GetDirectoryName(projectsDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            ?? projectsDir;

        bool projectsExists = Directory.Exists(projectsDir);

        lock (syncLock)
        {
            var cache = forceRescan ? new ClaudeTokenUsageCacheDocument() : LoadCache();
            var nextCacheEntries = new Dictionary<string, ClaudeCachedTranscriptRecord>(StringComparer.OrdinalIgnoreCase);

            var files = projectsExists ? DiscoverTranscriptFiles(projectsDir) : new List<ScannedTranscriptFile>();
            int checkedCount = files.Count;
            int cacheHits = 0;
            int cacheMisses = 0;
            bool cacheDirty = forceRescan;

            var slots = new ClaudeTranscriptSlot[checkedCount];
            var misses = new List<ClaudeParseMiss>();

            for (int i = 0; i < checkedCount; i++)
            {
                var file = files[i];
                ClaudeCachedTranscriptRecord? parsed = null;

                if (!forceRescan
                    && cache.Entries.TryGetValue(file.Path, out var existing)
                    && existing.Fingerprint.Equals(file.Fingerprint))
                {
                    parsed = existing;
                    cacheHits++;
                }
                else
                {
                    misses.Add(new ClaudeParseMiss(i, file));
                    cacheMisses++;
                    cacheDirty = true;
                }

                slots[i] = new ClaudeTranscriptSlot
                {
                    File = file,
                    Parsed = parsed,
                };
            }

            if (misses.Count == 1)
            {
                var m = misses[0];
                var rec = ParseTranscriptFile(m.File);
                rec.Fingerprint = CaptureFingerprint(m.File.Path, m.File.MetaPath);
                slots[m.SlotIndex].Parsed = rec;
            }
            else if (misses.Count > 1)
            {
                var parsedMisses = new ClaudeCachedTranscriptRecord[misses.Count];
                var parallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8),
                };
                Parallel.For(0, misses.Count, parallelOptions, idx =>
                {
                    var m = misses[idx];
                    var rec = ParseTranscriptFile(m.File);
                    rec.Fingerprint = CaptureFingerprint(m.File.Path, m.File.MetaPath);
                    parsedMisses[idx] = rec;
                });

                for (int i = 0; i < misses.Count; i++)
                    slots[misses[i].SlotIndex].Parsed = parsedMisses[i];
            }

            var sessions = new List<SessionUsageEntry>(slots.Length);
            var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Process main sessions before subagents so main UUIDs always claim their natural ID first
            foreach (int pass in new[] { 0, 1 })
            {
                for (int i = 0; i < slots.Length; i++)
                {
                    ref readonly var slot = ref slots[i];
                    if ((pass == 0 && slot.File.IsSubagent) || (pass == 1 && !slot.File.IsSubagent))
                        continue;

                    var rec = slot.Parsed;
                    if (rec is null)
                        continue;

                    nextCacheEntries[slot.File.Path] = rec;
                    var entry = BuildSessionEntry(slot.File, rec, usedIds);
                    sessions.Add(entry);
                }
            }

            if (cacheDirty || nextCacheEntries.Count != cache.Entries.Count)
            {
                memoryCache = new ClaudeTokenUsageCacheDocument
                {
                    SchemaVersion = CurrentCacheSchemaVersion,
                    Entries = nextCacheEntries,
                };
                SaveCache(memoryCache);
            }

            sessions.Sort((a, b) => b.LastModifiedAtMs.CompareTo(a.LastModifiedAtMs));
            sw.Stop();

            return new TokenScanReport(
                IdeDataDir: projectsDir,
                CliDataDir: claudeRoot,
                IdeDirExists: projectsExists,
                CliDirExists: projectsExists,
                DbFilesChecked: checkedCount,
                CacheHits: cacheHits,
                CacheMisses: cacheMisses,
                DurationMs: sw.ElapsedMilliseconds,
                SyncedAt: DateTimeOffset.Now,
                Sessions: sessions);
        }
    }

    private static SessionUsageEntry BuildSessionEntry(
        ScannedTranscriptFile file,
        ClaudeCachedTranscriptRecord rec,
        HashSet<string> usedIds)
    {
        var fileStem = Path.GetFileNameWithoutExtension(file.Path);
        string? parentId = file.IsSubagent
            ? (NullIfWhiteSpace(file.ParentSessionId) ?? NullIfWhiteSpace(rec.SessionId))
            : null;

        string id;
        if (file.IsSubagent)
        {
            var rawAgentId = !string.IsNullOrWhiteSpace(rec.AgentId)
                ? $"agent-{rec.AgentId}"
                : fileStem;
            id = usedIds.Add(rawAgentId)
                ? rawAgentId
                : $"{parentId ?? "parent"}:{fileStem}";
            usedIds.Add(id);
        }
        else
        {
            var rawMainId = NullIfWhiteSpace(rec.SessionId) ?? fileStem;
            id = usedIds.Add(rawMainId)
                ? rawMainId
                : $"{rawMainId}:{fileStem}";
            usedIds.Add(id);
        }

        var (wsPath, wsName) = TokenUsageScanner.NormalizeWorkspace(rec.Cwd);
        if (string.IsNullOrEmpty(wsPath) && !string.IsNullOrWhiteSpace(file.ProjectFolderName))
        {
            wsName = file.ProjectFolderName!;
        }

        var agentName = NullIfWhiteSpace(rec.AgentName) ?? NullIfWhiteSpace(rec.MetaAgentType);
        bool isSubagent = file.IsSubagent || (rec.IsSidechain && parentId is not null);
        var entrypoint = NullIfWhiteSpace(rec.Entrypoint);

        SessionSurfaceKind surface;
        if (isSubagent)
            surface = SessionSurfaceKind.Subagent;
        else if (entrypoint is not null && entrypoint.Contains("t3", StringComparison.OrdinalIgnoreCase))
            surface = SessionSurfaceKind.T3;
        else if (entrypoint is not null && (entrypoint.Contains("vscode", StringComparison.OrdinalIgnoreCase)
            || entrypoint.Contains("ide", StringComparison.OrdinalIgnoreCase)
            || entrypoint.Contains("cursor", StringComparison.OrdinalIgnoreCase)))
            surface = SessionSurfaceKind.VsCode;
        else
            surface = SessionSurfaceKind.Cli;

        bool isCliOrigin = surface == SessionSurfaceKind.Cli;

        long createdMs = rec.CreatedAtMs;
        long lastModMs = rec.MaxTsMs > 0 ? rec.MaxTsMs : file.MtimeMs;
        if (createdMs <= 0)
            createdMs = lastModMs;

        var preferredTitle = NullIfWhiteSpace(rec.CustomTitle)
            ?? NullIfWhiteSpace(rec.AiTitle)
            ?? NullIfWhiteSpace(rec.MetaDescription);
        var title = TokenUsageScanner.ResolveTitle(id, preferredTitle, rec.FirstUserPreview, agentName);

        int stepCount = Math.Max(rec.UserMessageCount, rec.Buckets.Sum(b => b.CallCount));
        var dataState = rec.Buckets.Count > 0
            ? SessionDataState.SqliteExact
            : SessionDataState.EmptySession;

        return new SessionUsageEntry(
            ConversationId: id,
            Title: title,
            WorkspaceName: wsName,
            WorkspacePath: wsPath,
            Surface: surface,
            IsCliBacking: isCliOrigin,
            DataState: dataState,
            AgentName: agentName,
            ParentConversationId: parentId,
            GroupId: null,
            StepCount: stepCount,
            CreatedAtMs: createdMs,
            LastModifiedAtMs: lastModMs,
            Buckets: rec.Buckets,
            Provider: TokenProviderKind.Claude);
    }

    private static List<ScannedTranscriptFile> DiscoverTranscriptFiles(string projectsDir)
    {
        var result = new List<ScannedTranscriptFile>();
        try
        {
            foreach (var fi in new DirectoryInfo(projectsDir).EnumerateFiles("*.jsonl", SearchOption.AllDirectories))
            {
                try
                {
                    var dir = fi.Directory;
                    var dirName = dir?.Name ?? string.Empty;
                    bool isSubagent = dirName.Equals("subagents", StringComparison.OrdinalIgnoreCase);
                    string? parentSessionId = isSubagent ? dir?.Parent?.Name : null;
                    string? projectFolderName = isSubagent ? dir?.Parent?.Parent?.Name : dirName;

                    string? metaPath = null;
                    long metaSize = 0;
                    long metaMtimeMs = 0;
                    if (isSubagent)
                    {
                        var candidateMeta = Path.ChangeExtension(fi.FullName, ".meta.json");
                        var metaFi = new FileInfo(candidateMeta);
                        if (metaFi.Exists)
                        {
                            metaPath = metaFi.FullName;
                            metaSize = metaFi.Length;
                            metaMtimeMs = new DateTimeOffset(metaFi.LastWriteTimeUtc).ToUnixTimeMilliseconds();
                        }
                    }

                    long mtimeMs = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds();
                    result.Add(new ScannedTranscriptFile(
                        Path: fi.FullName,
                        MetaPath: metaPath,
                        IsSubagent: isSubagent,
                        ParentSessionId: parentSessionId,
                        ProjectFolderName: projectFolderName,
                        Fingerprint: new ClaudeJsonlFingerprint(fi.Length, mtimeMs, metaSize, metaMtimeMs),
                        MtimeMs: mtimeMs));
                }
                catch { }
            }
        }
        catch { }

        return result;
    }

    internal static ClaudeCachedTranscriptRecord ParseTranscriptFile(ScannedTranscriptFile file)
    {
        string? metaAgentType = null;
        string? metaDescription = null;

        if (!string.IsNullOrEmpty(file.MetaPath) && File.Exists(file.MetaPath))
        {
            try
            {
                using var metaDoc = JsonDocument.Parse(File.ReadAllText(file.MetaPath));
                if (metaDoc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    metaAgentType = NullIfWhiteSpace(GetStringProp(metaDoc.RootElement, "agentType"));
                    metaDescription = NullIfWhiteSpace(GetStringProp(metaDoc.RootElement, "description"));
                }
            }
            catch { }
        }

        string? sessionId = null;
        string? cwd = null;
        string? entrypoint = null;
        bool isSidechain = false;
        string? agentId = null;
        string? agentName = null;
        string? customTitle = null;
        string? aiTitle = null;
        string? firstUserPreview = null;
        long createdAtMs = 0;
        long maxTsMs = 0;
        int userMessageCount = 0;

        var dedupCalls = new Dictionary<string, RawClaudeCall>(StringComparer.Ordinal);
        int lineNumber = 0;

        try
        {
            using var fs = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 65536);
            using var reader = new StreamReader(fs);

            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                lineNumber++;
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                // Note: Claude assistant records can place "message" BEFORE "type":"assistant",
                // so never prefix-limit assistant detection. Only reject known non-usage leading records.
                if (IsSkippableLeadingRecord(line))
                    continue;

                bool maybeAssistant = line.Contains("\"usage\"", StringComparison.Ordinal)
                    && line.Contains("\"assistant\"", StringComparison.Ordinal);
                bool maybeTitle = line.Contains("\"custom-title\"", StringComparison.Ordinal)
                    || line.Contains("\"ai-title\"", StringComparison.Ordinal)
                    || line.Contains("\"agent-name\"", StringComparison.Ordinal);
                bool maybeUser = line.Contains("\"user\"", StringComparison.Ordinal);

                if (!maybeAssistant && !maybeTitle && !maybeUser)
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

                    sessionId ??= NullIfWhiteSpace(GetStringProp(root, "sessionId"));
                    cwd ??= NullIfWhiteSpace(GetStringProp(root, "cwd"));
                    entrypoint ??= NullIfWhiteSpace(GetStringProp(root, "entrypoint"));
                    agentId ??= NullIfWhiteSpace(GetStringProp(root, "agentId"));
                    if (root.TryGetProperty("isSidechain", out var sideElem) && sideElem.ValueKind == JsonValueKind.True)
                        isSidechain = true;

                    switch (type)
                    {
                        case "custom-title":
                        {
                            var ct = NullIfWhiteSpace(GetStringProp(root, "customTitle"));
                            if (ct is not null)
                                customTitle = ct;
                            break;
                        }

                        case "ai-title":
                        {
                            var at = NullIfWhiteSpace(GetStringProp(root, "aiTitle"));
                            if (at is not null)
                                aiTitle = at;
                            break;
                        }

                        case "agent-name":
                        {
                            var an = NullIfWhiteSpace(GetStringProp(root, "agentName"));
                            if (an is not null)
                                agentName = an;
                            break;
                        }

                        case "user":
                        {
                            userMessageCount++;
                            if (firstUserPreview is null)
                            {
                                bool isMeta = root.TryGetProperty("isMeta", out var metaElem) && metaElem.ValueKind == JsonValueKind.True;
                                if (!isMeta && root.TryGetProperty("message", out var userMsg) && userMsg.ValueKind == JsonValueKind.Object)
                                {
                                    firstUserPreview = ExtractUserPreview(userMsg);
                                }
                            }
                            break;
                        }

                        case "assistant":
                        {
                            if (!root.TryGetProperty("message", out var msgElem) || msgElem.ValueKind != JsonValueKind.Object)
                                break;

                            var rawModel = NullIfWhiteSpace(GetStringProp(msgElem, "model"));
                            if (rawModel is null || rawModel.StartsWith('<'))
                                break;

                            if (!msgElem.TryGetProperty("usage", out var usageElem) || usageElem.ValueKind != JsonValueKind.Object)
                                break;

                            long inputTokens = Math.Max(0, GetInt64Prop(usageElem, "input_tokens"));
                            long cacheRead = Math.Max(0, GetInt64Prop(usageElem, "cache_read_input_tokens"));
                            long cacheWrite = Math.Max(0, GetInt64Prop(usageElem, "cache_creation_input_tokens"));
                            long rawOutput = Math.Max(0, GetInt64Prop(usageElem, "output_tokens"));

                            long thinking = 0;
                            if (usageElem.TryGetProperty("output_tokens_details", out var otdElem)
                                && otdElem.ValueKind == JsonValueKind.Object)
                            {
                                thinking = Math.Max(0, GetInt64Prop(otdElem, "thinking_tokens"));
                            }

                            long pureOutput = Math.Max(0, rawOutput - thinking);

                            if (inputTokens == 0 && cacheRead == 0 && cacheWrite == 0 && thinking == 0 && pureOutput == 0)
                                break;

                            var msgId = NullIfWhiteSpace(GetStringProp(msgElem, "id"));
                            var reqId = NullIfWhiteSpace(GetStringProp(root, "requestId"));
                            var uuid = NullIfWhiteSpace(GetStringProp(root, "uuid"));
                            var dedupKey = msgId ?? reqId ?? uuid ?? $"line:{lineNumber}";

                            long callTs = lineTsMs > 0 ? lineTsMs : (maxTsMs > 0 ? maxTsMs : file.MtimeMs);
                            var candidate = new RawClaudeCall(
                                TimestampMs: callTs,
                                ModelRaw: rawModel,
                                InputTokens: inputTokens,
                                ThinkingTokens: thinking,
                                OutputTokens: pureOutput,
                                CacheReadTokens: cacheRead,
                                CacheWriteTokens: cacheWrite,
                                RawOutputTokens: rawOutput);

                            if (!dedupCalls.TryGetValue(dedupKey, out var existing)
                                || candidate.RawOutputTokens >= existing.RawOutputTokens)
                            {
                                dedupCalls[dedupKey] = candidate;
                            }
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

        var bucketMap = new Dictionary<(long MinuteMs, string ModelKey), GenerationTurnBucket>();
        foreach (var call in dedupCalls.Values)
        {
            var modelKey = call.ModelRaw.Trim().ToLowerInvariant();
            var modelDisplay = FormatClaudeModelDisplayName(call.ModelRaw);
            long minuteKey = call.TimestampMs > 0 ? (call.TimestampMs / 60_000L) * 60_000L : 0;
            var key = (minuteKey, modelKey);

            if (!bucketMap.TryGetValue(key, out var existing))
            {
                bucketMap[key] = new GenerationTurnBucket(
                    TimestampMs: call.TimestampMs,
                    ModelKey: modelKey,
                    ModelDisplayName: modelDisplay,
                    ProviderName: "Anthropic Claude",
                    CallCount: 1,
                    InputTokens: call.InputTokens,
                    ThinkingTokens: call.ThinkingTokens,
                    OutputTokens: call.OutputTokens,
                    CacheReadTokens: call.CacheReadTokens,
                    CacheWriteTokens: call.CacheWriteTokens);
            }
            else
            {
                bucketMap[key] = existing with
                {
                    CallCount = existing.CallCount + 1,
                    InputTokens = existing.InputTokens + call.InputTokens,
                    ThinkingTokens = existing.ThinkingTokens + call.ThinkingTokens,
                    OutputTokens = existing.OutputTokens + call.OutputTokens,
                    CacheReadTokens = existing.CacheReadTokens + call.CacheReadTokens,
                    CacheWriteTokens = existing.CacheWriteTokens + call.CacheWriteTokens,
                };
            }
        }

        var buckets = bucketMap.Values
            .OrderBy(b => b.TimestampMs)
            .ThenBy(b => b.ModelKey, StringComparer.Ordinal)
            .ToList();

        return new ClaudeCachedTranscriptRecord
        {
            Fingerprint = file.Fingerprint,
            SessionId = sessionId,
            Cwd = cwd,
            Entrypoint = entrypoint,
            IsSidechain = isSidechain,
            AgentId = agentId,
            AgentName = agentName,
            MetaAgentType = metaAgentType,
            MetaDescription = metaDescription,
            CustomTitle = customTitle,
            AiTitle = aiTitle,
            FirstUserPreview = firstUserPreview,
            UserMessageCount = userMessageCount,
            CreatedAtMs = createdAtMs,
            MaxTsMs = maxTsMs,
            Buckets = buckets,
        };
    }

    private static bool IsSkippableLeadingRecord(string line)
    {
        var span = line.AsSpan().TrimStart();
        return span.StartsWith("{\"type\":\"api-request", StringComparison.Ordinal)
            || span.StartsWith("{\"type\":\"file-history", StringComparison.Ordinal)
            || span.StartsWith("{\"type\":\"data-flow", StringComparison.Ordinal)
            || span.StartsWith("{\"type\":\"session-owner", StringComparison.Ordinal)
            || span.StartsWith("{\"type\":\"atis-latch", StringComparison.Ordinal)
            || span.StartsWith("{\"type\":\"queue-operation", StringComparison.Ordinal)
            || span.StartsWith("{\"type\":\"tools-used", StringComparison.Ordinal)
            || span.StartsWith("{\"type\":\"cost-state", StringComparison.Ordinal)
            || span.StartsWith("{\"type\":\"mode\"", StringComparison.Ordinal)
            || span.StartsWith("{\"type\":\"last-prompt\"", StringComparison.Ordinal);
    }

    internal static string FormatClaudeModelDisplayName(string? rawModel)
    {
        if (string.IsNullOrWhiteSpace(rawModel))
            return "Claude";

        var trimmed = rawModel.Trim();
        var parts = trimmed.Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count > 1 && parts[^1].Length == 8 && IsAllAsciiDigits(parts[^1]) && parts[^1].StartsWith("20", StringComparison.Ordinal))
            parts.RemoveAt(parts.Count - 1);

        if (parts.Count == 0)
            return trimmed;

        var formatted = new List<string>(parts.Count);
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            if (p.Length <= 2 && IsAllAsciiDigits(p)
                && i + 1 < parts.Count && parts[i + 1].Length <= 2 && IsAllAsciiDigits(parts[i + 1]))
            {
                formatted.Add($"{p}.{parts[i + 1]}");
                i++;
                continue;
            }

            if (IsAllAsciiDigits(p))
            {
                formatted.Add(p);
                continue;
            }

            formatted.Add(char.ToUpperInvariant(p[0]) + p[1..]);
        }

        return string.Join(' ', formatted);
    }

    private static bool IsAllAsciiDigits(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (!char.IsAsciiDigit(value[i]))
                return false;
        }
        return value.Length > 0;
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
        if (trimmed.StartsWith("<command-name>", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("<local-command-", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("<system-reminder>", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("This is a system-generated", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var line = trimmed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        if (string.IsNullOrWhiteSpace(line))
            return null;

        return line.Length > 68 ? line[..65].TrimEnd() + "…" : line;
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

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static ClaudeJsonlFingerprint CaptureFingerprint(string filePath, string? metaPath)
    {
        long size = 0, mtime = 0, metaSize = 0, metaMtime = 0;
        try
        {
            var fi = new FileInfo(filePath);
            if (fi.Exists)
            {
                size = fi.Length;
                mtime = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds();
            }
            if (!string.IsNullOrEmpty(metaPath))
            {
                var mfi = new FileInfo(metaPath);
                if (mfi.Exists)
                {
                    metaSize = mfi.Length;
                    metaMtime = new DateTimeOffset(mfi.LastWriteTimeUtc).ToUnixTimeMilliseconds();
                }
            }
        }
        catch { }

        return new ClaudeJsonlFingerprint(size, mtime, metaSize, metaMtime);
    }

    private ClaudeTokenUsageCacheDocument LoadCache()
    {
        if (memoryCache is not null)
            return memoryCache;

        var path = ResolveCachePath();
        if (!string.IsNullOrEmpty(path) && File.Exists(path))
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 65536);
                var doc = JsonSerializer.Deserialize(fs, CacheJsonContext.ClaudeTokenUsageCacheDocument);
                if (doc is not null && doc.SchemaVersion == CurrentCacheSchemaVersion && doc.Entries is not null)
                {
                    memoryCache = new ClaudeTokenUsageCacheDocument
                    {
                        SchemaVersion = CurrentCacheSchemaVersion,
                        Entries = new Dictionary<string, ClaudeCachedTranscriptRecord>(doc.Entries, StringComparer.OrdinalIgnoreCase),
                    };
                    return memoryCache;
                }
            }
            catch { }
        }

        memoryCache = new ClaudeTokenUsageCacheDocument();
        return memoryCache;
    }

    private void SaveCache(ClaudeTokenUsageCacheDocument doc)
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
                JsonSerializer.Serialize(fs, doc, CacheJsonContext.ClaudeTokenUsageCacheDocument);
            }
            File.Move(tmpPath, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmpPath); } catch { }
        }
    }

    private string ResolveCachePath() =>
        cacheFilePath ?? Path.Combine(AppContext.BaseDirectory, "token-usage-cache-claude.json");

    internal readonly record struct ScannedTranscriptFile(
        string Path,
        string? MetaPath,
        bool IsSubagent,
        string? ParentSessionId,
        string? ProjectFolderName,
        ClaudeJsonlFingerprint Fingerprint,
        long MtimeMs);

    private readonly record struct ClaudeParseMiss(
        int SlotIndex,
        ScannedTranscriptFile File);

    private struct ClaudeTranscriptSlot
    {
        public ScannedTranscriptFile File;
        public ClaudeCachedTranscriptRecord? Parsed;
    }

    private readonly record struct RawClaudeCall(
        long TimestampMs,
        string ModelRaw,
        long InputTokens,
        long ThinkingTokens,
        long OutputTokens,
        long CacheReadTokens,
        long CacheWriteTokens,
        long RawOutputTokens);
}

internal readonly record struct ClaudeJsonlFingerprint(
    long FileSize,
    long FileMtimeMs,
    long MetaSize,
    long MetaMtimeMs);

internal sealed class ClaudeCachedTranscriptRecord
{
    public ClaudeJsonlFingerprint Fingerprint { get; set; }
    public string? SessionId { get; set; }
    public string? Cwd { get; set; }
    public string? Entrypoint { get; set; }
    public bool IsSidechain { get; set; }
    public string? AgentId { get; set; }
    public string? AgentName { get; set; }
    public string? MetaAgentType { get; set; }
    public string? MetaDescription { get; set; }
    public string? CustomTitle { get; set; }
    public string? AiTitle { get; set; }
    public string? FirstUserPreview { get; set; }
    public int UserMessageCount { get; set; }
    public long CreatedAtMs { get; set; }
    public long MaxTsMs { get; set; }
    public List<GenerationTurnBucket> Buckets { get; set; } = new();
}

internal sealed class ClaudeTokenUsageCacheDocument
{
    public int SchemaVersion { get; set; } = ClaudeTokenUsageScanner.CurrentCacheSchemaVersion;
    public Dictionary<string, ClaudeCachedTranscriptRecord> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ClaudeTokenUsageCacheDocument))]
internal sealed partial class ClaudeTokenUsageCacheJsonContext : JsonSerializerContext;
