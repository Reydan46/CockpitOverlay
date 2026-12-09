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
using CockpitOverlay.Native;

namespace CockpitOverlay.Core;

/// <summary>
/// Scans local Codex CLI / App Server data (~/.codex/state_*.sqlite and ~/.codex/sessions|archived_sessions/**/*.jsonl)
/// in strictly read-only mode, using incremental JSON caching for fast repeated dashboard opens.
/// </summary>
public sealed class CodexTokenUsageScanner
{
    public const int CurrentCacheSchemaVersion = 1;

    private static readonly JsonSerializerOptions CacheJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly CodexTokenUsageCacheJsonContext CacheJsonContext = new(CacheJsonOptions);

    private static readonly string[] DesiredThreadColumns =
    [
        "id",
        "rollout_path",
        "created_at",
        "updated_at",
        "created_at_ms",
        "updated_at_ms",
        "source",
        "originator",
        "model_provider",
        "model",
        "cwd",
        "title",
        "name",
        "preview",
        "first_user_message",
        "agent_nickname",
        "agent_role",
    ];

    private readonly string? cacheFilePath;
    private readonly object syncLock = new();
    private CodexTokenUsageCacheDocument? memoryCache;

    public CodexTokenUsageScanner(string? cacheFilePath = null)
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

    public static string ResolveDataDirectory(string? customCodexDir = null)
    {
        if (!string.IsNullOrWhiteSpace(customCodexDir))
            return Path.GetFullPath(customCodexDir.Trim());

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".codex");
    }

    public TokenScanReport Scan(string? customCodexDir = null, bool forceRescan = false)
    {
        var sw = Stopwatch.StartNew();
        var codexDir = ResolveDataDirectory(customCodexDir);
        var sessionsDir = Path.Combine(codexDir, "sessions");
        var archivedDir = Path.Combine(codexDir, "archived_sessions");

        bool rootExists = Directory.Exists(codexDir);
        bool sessionsExists = Directory.Exists(sessionsDir);
        bool archivedExists = Directory.Exists(archivedDir);

        lock (syncLock)
        {
            var cache = forceRescan ? new CodexTokenUsageCacheDocument() : LoadCache();
            var nextCacheEntries = new Dictionary<string, CodexCachedRolloutRecord>(StringComparer.OrdinalIgnoreCase);

            var threadsById = new Dictionary<string, CodexThreadMeta>(StringComparer.OrdinalIgnoreCase);
            var threadsByPath = new Dictionary<string, CodexThreadMeta>(StringComparer.OrdinalIgnoreCase);
            var spawnParents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            string? stateDbPath = rootExists ? FindLatestStateDatabase(codexDir) : null;
            bool stateDbExists = stateDbPath is not null && File.Exists(stateDbPath);
            if (stateDbExists)
                ReadStateDatabase(stateDbPath!, threadsById, threadsByPath, spawnParents);

            var rolloutFiles = DiscoverRolloutFiles(sessionsDir, archivedDir, threadsById.Values);

            int checkedCount = rolloutFiles.Count;
            int cacheHits = 0;
            int cacheMisses = 0;
            bool cacheDirty = forceRescan;

            var slots = new CodexRolloutSlot[checkedCount];
            var misses = new List<CodexParseMiss>();

            for (int i = 0; i < checkedCount; i++)
            {
                var file = rolloutFiles[i];
                CodexCachedRolloutRecord? parsed = null;

                if (!forceRescan
                    && cache.Entries.TryGetValue(file.Path, out var existing)
                    && existing.Fingerprint.Equals(file.Fingerprint))
                {
                    parsed = existing;
                    cacheHits++;
                }
                else
                {
                    misses.Add(new CodexParseMiss(i, file));
                    cacheMisses++;
                    cacheDirty = true;
                }

                slots[i] = new CodexRolloutSlot
                {
                    File = file,
                    Parsed = parsed,
                };
            }

            if (misses.Count == 1)
            {
                var m = misses[0];
                var rec = ParseRolloutFile(m.File.Path, m.File.Fingerprint);
                rec.Fingerprint = CaptureFingerprint(m.File.Path);
                slots[m.SlotIndex].Parsed = rec;
            }
            else if (misses.Count > 1)
            {
                var parsedMisses = new CodexCachedRolloutRecord[misses.Count];
                var parallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8),
                };
                Parallel.For(0, misses.Count, parallelOptions, idx =>
                {
                    var m = misses[idx];
                    var rec = ParseRolloutFile(m.File.Path, m.File.Fingerprint);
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

                threadsByPath.TryGetValue(slot.File.Path, out var meta);
                var fileId = !string.IsNullOrWhiteSpace(rec.SessionId)
                    ? rec.SessionId!
                    : TryExtractUuidFromRolloutFileName(slot.File.Path);

                if (meta is null && !string.IsNullOrWhiteSpace(fileId))
                    threadsById.TryGetValue(fileId!, out meta);

                var id = !string.IsNullOrWhiteSpace(meta?.Id)
                    ? meta!.Id
                    : (!string.IsNullOrWhiteSpace(fileId) ? fileId! : Path.GetFileNameWithoutExtension(slot.File.Path));

                var entry = BuildSessionEntry(id, slot.File, rec, meta, spawnParents);
                if (!sessionsById.TryGetValue(entry.ConversationId, out var existingEntry)
                    || entry.Buckets.Sum(b => b.TotalTokens) > existingEntry.Buckets.Sum(b => b.TotalTokens))
                {
                    sessionsById[entry.ConversationId] = entry;
                }
            }

            if (cacheDirty || nextCacheEntries.Count != cache.Entries.Count)
            {
                memoryCache = new CodexTokenUsageCacheDocument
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
                CliDataDir: codexDir,
                IdeDirExists: sessionsExists,
                CliDirExists: stateDbExists || archivedExists,
                DbFilesChecked: checkedCount,
                CacheHits: cacheHits,
                CacheMisses: cacheMisses,
                DurationMs: sw.ElapsedMilliseconds,
                SyncedAt: DateTimeOffset.Now,
                Sessions: sessions);
        }
    }

    private static SessionUsageEntry BuildSessionEntry(
        string id,
        ScannedRolloutFile file,
        CodexCachedRolloutRecord rec,
        CodexThreadMeta? meta,
        Dictionary<string, string> spawnParents)
    {
        var rawCwd = !string.IsNullOrWhiteSpace(meta?.Cwd) ? meta!.Cwd : rec.Cwd;
        var (wsPath, wsName) = TokenUsageScanner.NormalizeWorkspace(rawCwd);

        var (metaSubagent, metaParentId, metaNick, metaRole, metaSourceKind) = ParseSourceJson(meta?.Source);
        bool isSubagent = rec.IsSubagent || metaSubagent;

        var parentId = NullIfWhiteSpace(rec.ParentThreadId)
            ?? NullIfWhiteSpace(metaParentId)
            ?? (spawnParents.TryGetValue(id, out var edgeParent) ? NullIfWhiteSpace(edgeParent) : null);

        var nick = NullIfWhiteSpace(meta?.AgentNickname) ?? NullIfWhiteSpace(rec.AgentNickname) ?? NullIfWhiteSpace(metaNick);
        var role = NullIfWhiteSpace(meta?.AgentRole) ?? NullIfWhiteSpace(rec.AgentRole) ?? NullIfWhiteSpace(metaRole);
        var agentName = FormatAgentName(nick, role);

        if (parentId is not null || agentName is not null)
            isSubagent = true;

        var originator = NullIfWhiteSpace(meta?.Originator) ?? NullIfWhiteSpace(rec.Originator);
        var sourceText = NullIfWhiteSpace(metaSourceKind) ?? NullIfWhiteSpace(rec.SourceKind);

        SessionSurfaceKind surface;
        if (isSubagent)
            surface = SessionSurfaceKind.Subagent;
        else if (originator is not null && originator.Contains("T3", StringComparison.OrdinalIgnoreCase))
            surface = SessionSurfaceKind.T3;
        else if (string.Equals(sourceText, "vscode", StringComparison.OrdinalIgnoreCase)
            || (originator is not null && originator.Contains("vscode", StringComparison.OrdinalIgnoreCase)))
            surface = SessionSurfaceKind.VsCode;
        else
            surface = SessionSurfaceKind.Cli;

        bool isCliOrigin = surface == SessionSurfaceKind.Cli;

        long createdMs = meta?.CreatedAtMs > 0 ? meta.CreatedAtMs : rec.CreatedAtMs;
        long lastModMs = Math.Max(meta?.UpdatedAtMs ?? 0, rec.MaxTsMs);
        if (lastModMs <= 0)
            lastModMs = file.MtimeMs;
        if (createdMs <= 0)
            createdMs = lastModMs;

        var fallbackModelRaw = NullIfWhiteSpace(rec.DefaultModel) ?? NullIfWhiteSpace(meta?.Model) ?? "codex";
        var resolvedBuckets = ResolveBucketsModel(rec.Buckets, fallbackModelRaw!);

        int stepCount = Math.Max(rec.TurnCount, resolvedBuckets.Sum(b => b.CallCount));
        var title = ResolveCodexTitle(id, meta, rec.FirstUserPreview, agentName);

        var dataState = resolvedBuckets.Count > 0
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
            Buckets: resolvedBuckets,
            Provider: TokenProviderKind.Codex);
    }

    private static IReadOnlyList<GenerationTurnBucket> ResolveBucketsModel(
        IReadOnlyList<GenerationTurnBucket> rawBuckets,
        string fallbackModelRaw)
    {
        if (rawBuckets.Count == 0)
            return Array.Empty<GenerationTurnBucket>();

        bool needsFallback = false;
        for (int i = 0; i < rawBuckets.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(rawBuckets[i].ModelKey))
            {
                needsFallback = true;
                break;
            }
        }

        if (!needsFallback)
            return rawBuckets;

        var fallbackKey = fallbackModelRaw.Trim().ToLowerInvariant();
        var fallbackDisplay = FormatCodexModelDisplayName(fallbackModelRaw);
        var fallbackProvider = ResolveProviderName(fallbackModelRaw);

        var merged = new Dictionary<(long MinuteMs, string ModelKey), GenerationTurnBucket>(rawBuckets.Count);
        foreach (var b in rawBuckets)
        {
            var bucket = string.IsNullOrWhiteSpace(b.ModelKey)
                ? b with
                {
                    ModelKey = fallbackKey,
                    ModelDisplayName = fallbackDisplay,
                    ProviderName = fallbackProvider,
                }
                : b;

            long minuteKey = bucket.TimestampMs > 0 ? (bucket.TimestampMs / 60_000L) * 60_000L : 0;
            var key = (minuteKey, bucket.ModelKey);
            if (!merged.TryGetValue(key, out var existing))
            {
                merged[key] = bucket;
            }
            else
            {
                merged[key] = existing with
                {
                    CallCount = existing.CallCount + bucket.CallCount,
                    InputTokens = existing.InputTokens + bucket.InputTokens,
                    ThinkingTokens = existing.ThinkingTokens + bucket.ThinkingTokens,
                    OutputTokens = existing.OutputTokens + bucket.OutputTokens,
                    CacheReadTokens = existing.CacheReadTokens + bucket.CacheReadTokens,
                    CacheWriteTokens = existing.CacheWriteTokens + bucket.CacheWriteTokens,
                };
            }
        }

        return merged.Values
            .OrderBy(b => b.TimestampMs)
            .ThenBy(b => b.ModelKey, StringComparer.Ordinal)
            .ToList();
    }

    private static string ResolveCodexTitle(
        string id,
        CodexThreadMeta? meta,
        string? rolloutPreview,
        string? agentName)
    {
        // Only threads.name is a curated short title; threads.title often holds the full raw multiline prompt in exec/older sessions.
        var preferred = NullIfWhiteSpace(meta?.Name);
        var preview = NullIfWhiteSpace(meta?.Title)
            ?? NullIfWhiteSpace(meta?.Preview)
            ?? NullIfWhiteSpace(meta?.FirstUserMessage)
            ?? NullIfWhiteSpace(rolloutPreview);
        return TokenUsageScanner.ResolveTitle(id, preferred, preview, agentName);
    }

    private static string? FindLatestStateDatabase(string codexDir)
    {
        string? bestPath = null;
        int bestNum = int.MinValue;
        long bestMtime = 0;

        try
        {
            foreach (var fi in new DirectoryInfo(codexDir).EnumerateFiles("state*.sqlite"))
            {
                var stem = Path.GetFileNameWithoutExtension(fi.Name);
                int num = -1;
                if (stem.StartsWith("state_", StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(stem["state_".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                {
                    num = parsed;
                }
                else if (!stem.Equals("state", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                long mtime = fi.LastWriteTimeUtc.Ticks;
                if (bestPath is null || num > bestNum || (num == bestNum && mtime > bestMtime))
                {
                    bestPath = fi.FullName;
                    bestNum = num;
                    bestMtime = mtime;
                }
            }
        }
        catch { }

        return bestPath;
    }

    private static void ReadStateDatabase(
        string dbPath,
        Dictionary<string, CodexThreadMeta> threadsById,
        Dictionary<string, CodexThreadMeta> threadsByPath,
        Dictionary<string, string> spawnParents)
    {
        using var db = WinSqlite3.Database.TryOpenReadOnly(dbPath);
        if (db is null)
            return;

        var colIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var availableCols = new List<string>();

        using (var pragmaStmt = db.TryPrepare("PRAGMA table_info(threads)"))
        {
            if (pragmaStmt is not null)
            {
                var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while (pragmaStmt.Step())
                {
                    var name = pragmaStmt.GetString(1).Trim();
                    if (!string.IsNullOrEmpty(name))
                        existing.Add(name);
                }

                foreach (var desired in DesiredThreadColumns)
                {
                    if (existing.Contains(desired))
                    {
                        colIndex[desired] = availableCols.Count;
                        availableCols.Add(desired);
                    }
                }
            }
        }

        if (colIndex.ContainsKey("id") && availableCols.Count > 0)
        {
            var sql = $"SELECT {string.Join(", ", availableCols)} FROM threads";
            using var stmt = db.TryPrepare(sql);
            if (stmt is not null)
            {
                string GetStr(string col) => colIndex.TryGetValue(col, out int idx) ? stmt.GetString(idx).Trim() : string.Empty;
                long GetLong(string col) => colIndex.TryGetValue(col, out int idx) ? stmt.GetInt64(idx) : 0;

                while (stmt.Step())
                {
                    var id = GetStr("id");
                    if (string.IsNullOrEmpty(id))
                        continue;

                    var rawRollout = GetStr("rollout_path");
                    var canonicalRollout = !string.IsNullOrEmpty(rawRollout) ? CanonicalizeFilePath(rawRollout) : string.Empty;

                    long createdMs = GetLong("created_at_ms");
                    if (createdMs <= 0)
                        createdMs = NormalizeUnixTimestampMs(GetLong("created_at"));

                    long updatedMs = GetLong("updated_at_ms");
                    if (updatedMs <= 0)
                        updatedMs = NormalizeUnixTimestampMs(GetLong("updated_at"));

                    var meta = new CodexThreadMeta(
                        Id: id,
                        RolloutPath: canonicalRollout,
                        CreatedAtMs: createdMs,
                        UpdatedAtMs: updatedMs,
                        Source: GetStr("source"),
                        Originator: GetStr("originator"),
                        ModelProvider: GetStr("model_provider"),
                        Model: GetStr("model"),
                        Cwd: GetStr("cwd"),
                        Title: GetStr("title"),
                        Name: GetStr("name"),
                        Preview: GetStr("preview"),
                        FirstUserMessage: GetStr("first_user_message"),
                        AgentNickname: GetStr("agent_nickname"),
                        AgentRole: GetStr("agent_role"));

                    threadsById[id] = meta;
                    if (!string.IsNullOrEmpty(canonicalRollout))
                        threadsByPath[canonicalRollout] = meta;
                }
            }
        }

        bool hasEdgesTable = false;
        using (var tblStmt = db.TryPrepare("SELECT 1 FROM sqlite_master WHERE type='table' AND name='thread_spawn_edges' LIMIT 1"))
        {
            if (tblStmt is not null && tblStmt.Step())
                hasEdgesTable = true;
        }

        if (hasEdgesTable)
        {
            using var edgeStmt = db.TryPrepare("SELECT parent_thread_id, child_thread_id FROM thread_spawn_edges");
            if (edgeStmt is not null)
            {
                while (edgeStmt.Step())
                {
                    var parent = edgeStmt.GetString(0).Trim();
                    var child = edgeStmt.GetString(1).Trim();
                    if (!string.IsNullOrEmpty(parent) && !string.IsNullOrEmpty(child))
                        spawnParents[child] = parent;
                }
            }
        }
    }

    private static List<ScannedRolloutFile> DiscoverRolloutFiles(
        string sessionsDir,
        string archivedDir,
        IEnumerable<CodexThreadMeta> threadMetas)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ScannedRolloutFile>();

        void AddFileInfo(FileInfo fi)
        {
            try
            {
                if (!fi.Exists)
                    return;
                var full = CanonicalizeFilePath(fi.FullName);
                if (!seen.Add(full))
                    return;
                long mtimeMs = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds();
                result.Add(new ScannedRolloutFile(full, new CodexJsonlFingerprint(fi.Length, mtimeMs), mtimeMs));
            }
            catch { }
        }

        void ScanDir(string dir)
        {
            if (!Directory.Exists(dir))
                return;
            try
            {
                foreach (var fi in new DirectoryInfo(dir).EnumerateFiles("*.jsonl", SearchOption.AllDirectories))
                    AddFileInfo(fi);
            }
            catch { }
        }

        ScanDir(sessionsDir);
        ScanDir(archivedDir);

        foreach (var meta in threadMetas)
        {
            if (!string.IsNullOrWhiteSpace(meta.RolloutPath))
                AddFileInfo(new FileInfo(meta.RolloutPath));
        }

        return result;
    }

    internal static CodexCachedRolloutRecord ParseRolloutFile(string filePath, CodexJsonlFingerprint fp)
    {
        string? sessionId = null;
        string? cwd = null;
        string? originator = null;
        string? sourceKind = null;
        bool isSubagent = false;
        string? parentThreadId = null;
        string? agentNickname = null;
        string? agentRole = null;
        long createdAtMs = 0;
        long maxTsMs = 0;
        string? firstUserPreview = null;
        string? currentModel = null;
        string? firstSeenModel = null;
        int turnCount = 0;

        var seenResponseIds = new HashSet<string>(StringComparer.Ordinal);
        var turCalls = new List<RawCodexCall>();
        var tcCalls = new List<RawCodexCall>();
        CodexTokenTuple? prevTotalUsage = null;

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 65536);
            using var reader = new StreamReader(fs);

            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                // Fast O(1) prefix reject for bulky response_item / world_state / compacted lines
                var prefixSpan = line.AsSpan(0, Math.Min(line.Length, 260));
                if (prefixSpan.Contains("\"type\":\"response_item\"", StringComparison.Ordinal)
                    || prefixSpan.Contains("\"type\": \"response_item\"", StringComparison.Ordinal)
                    || prefixSpan.Contains("\"type\":\"world_state\"", StringComparison.Ordinal)
                    || prefixSpan.Contains("\"type\":\"compacted\"", StringComparison.Ordinal))
                {
                    continue;
                }

                bool relevant = line.Contains("\"token_usage_record\"", StringComparison.Ordinal)
                    || line.Contains("\"token_count\"", StringComparison.Ordinal)
                    || line.Contains("\"session_meta\"", StringComparison.Ordinal)
                    || line.Contains("\"turn_context\"", StringComparison.Ordinal)
                    || line.Contains("\"task_started\"", StringComparison.Ordinal)
                    || (firstUserPreview is null && line.Contains("\"user_message\"", StringComparison.Ordinal));

                if (!relevant)
                    continue;

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                        continue;

                    long lineTsMs = TryGetTimestampMs(root, "timestamp");
                    if (lineTsMs > maxTsMs)
                        maxTsMs = lineTsMs;

                    var type = GetStringProp(root, "type");
                    if (string.IsNullOrEmpty(type))
                        continue;

                    if (!root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object)
                        continue;

                    switch (type)
                    {
                        case "session_meta":
                        {
                            sessionId ??= NullIfWhiteSpace(GetStringProp(payload, "id"))
                                ?? NullIfWhiteSpace(GetStringProp(payload, "session_id"));
                            cwd ??= NullIfWhiteSpace(GetStringProp(payload, "cwd"));
                            originator ??= NullIfWhiteSpace(GetStringProp(payload, "originator"));
                            parentThreadId ??= NullIfWhiteSpace(GetStringProp(payload, "parent_thread_id"));

                            var smModel = NullIfWhiteSpace(GetStringProp(payload, "model"));
                            if (smModel is not null)
                            {
                                currentModel ??= smModel;
                                firstSeenModel ??= smModel;
                            }

                            long metaTs = TryGetTimestampMs(payload, "timestamp");
                            if (metaTs > 0 && (createdAtMs <= 0 || metaTs < createdAtMs))
                                createdAtMs = metaTs;
                            else if (lineTsMs > 0 && createdAtMs <= 0)
                                createdAtMs = lineTsMs;

                            if (payload.TryGetProperty("source", out var srcElem))
                            {
                                var (sub, subParent, subNick, subRole, kind) = ParseSourceElement(srcElem);
                                if (sub) isSubagent = true;
                                parentThreadId ??= NullIfWhiteSpace(subParent);
                                agentNickname ??= NullIfWhiteSpace(subNick);
                                agentRole ??= NullIfWhiteSpace(subRole);
                                sourceKind ??= NullIfWhiteSpace(kind);
                            }
                            break;
                        }

                        case "turn_context":
                        {
                            turnCount++;
                            cwd ??= NullIfWhiteSpace(GetStringProp(payload, "cwd"));
                            var tcModel = NullIfWhiteSpace(GetStringProp(payload, "model"));
                            if (tcModel is not null)
                            {
                                currentModel = tcModel;
                                firstSeenModel ??= tcModel;
                            }
                            break;
                        }

                        case "token_usage_record":
                        {
                            var respId = GetStringProp(payload, "response_id");
                            if (!string.IsNullOrEmpty(respId) && !seenResponseIds.Add(respId))
                                break;

                            var turModel = NullIfWhiteSpace(GetStringProp(payload, "model"));
                            if (turModel is not null)
                            {
                                currentModel = turModel;
                                firstSeenModel ??= turModel;
                            }

                            if (!payload.TryGetProperty("usage", out var usageElem) || usageElem.ValueKind != JsonValueKind.Object)
                                break;

                            var usage = ReadTokenTuple(usageElem);
                            long callTs = lineTsMs > 0 ? lineTsMs : (maxTsMs > 0 ? maxTsMs : fp.FileMtimeMs);
                            if (createdAtMs <= 0 && callTs > 0)
                                createdAtMs = callTs;

                            AddMappedCall(turCalls, callTs, turModel ?? currentModel ?? string.Empty, usage, includesReasoning: true);
                            break;
                        }

                        case "event_msg":
                        {
                            var evType = GetStringProp(payload, "type");
                            if (evType == "task_started")
                            {
                                if (turnCount == 0)
                                    turnCount++;
                                break;
                            }

                            if (evType == "user_message")
                            {
                                if (firstUserPreview is null)
                                    firstUserPreview = ExtractUserMessagePreview(GetStringProp(payload, "message"));
                                break;
                            }

                            if (evType != "token_count")
                                break;

                            if (!payload.TryGetProperty("info", out var infoElem) || infoElem.ValueKind != JsonValueKind.Object)
                                break;

                            bool includesReasoning = !infoElem.TryGetProperty("last_usage_includes_reasoning", out var lurElem)
                                || lurElem.ValueKind != JsonValueKind.False;

                            CodexTokenTuple? delta = null;
                            if (infoElem.TryGetProperty("total_token_usage", out var totElem) && totElem.ValueKind == JsonValueKind.Object)
                            {
                                var curTot = ReadTokenTuple(totElem);
                                if (prevTotalUsage is { } prev)
                                {
                                    if (curTot.Equals(prev))
                                        break; // Skip duplicate token_count emissions in older Codex rollouts

                                    if (curTot.IsMonotonicFrom(prev))
                                    {
                                        delta = curTot.Subtract(prev);
                                    }
                                    else if (infoElem.TryGetProperty("last_token_usage", out var lastResetElem)
                                        && lastResetElem.ValueKind == JsonValueKind.Object)
                                    {
                                        delta = ReadTokenTuple(lastResetElem);
                                    }
                                    else
                                    {
                                        delta = curTot;
                                    }
                                }
                                else
                                {
                                    delta = curTot;
                                }
                                prevTotalUsage = curTot;
                            }
                            else if (infoElem.TryGetProperty("last_token_usage", out var lastElem) && lastElem.ValueKind == JsonValueKind.Object)
                            {
                                delta = ReadTokenTuple(lastElem);
                            }

                            if (delta is { } d)
                            {
                                long callTs = lineTsMs > 0 ? lineTsMs : (maxTsMs > 0 ? maxTsMs : fp.FileMtimeMs);
                                if (createdAtMs <= 0 && callTs > 0)
                                    createdAtMs = callTs;
                                AddMappedCall(tcCalls, callTs, currentModel ?? string.Empty, d, includesReasoning);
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

        var chosenCalls = turCalls.Count > 0 ? turCalls : tcCalls;
        var fallbackModel = firstSeenModel ?? currentModel ?? string.Empty;
        var bucketMap = new Dictionary<(long MinuteMs, string ModelKey), GenerationTurnBucket>();

        foreach (var call in chosenCalls)
        {
            var rawModel = !string.IsNullOrWhiteSpace(call.ModelRaw) ? call.ModelRaw : fallbackModel;
            var modelKey = string.IsNullOrWhiteSpace(rawModel) ? string.Empty : rawModel.Trim().ToLowerInvariant();
            var modelDisplay = string.IsNullOrWhiteSpace(rawModel) ? string.Empty : FormatCodexModelDisplayName(rawModel);
            var providerName = string.IsNullOrWhiteSpace(rawModel) ? "OpenAI" : ResolveProviderName(rawModel);

            long minuteKey = call.TimestampMs > 0 ? (call.TimestampMs / 60_000L) * 60_000L : 0;
            var key = (minuteKey, modelKey);

            if (!bucketMap.TryGetValue(key, out var existing))
            {
                bucketMap[key] = new GenerationTurnBucket(
                    TimestampMs: call.TimestampMs,
                    ModelKey: modelKey,
                    ModelDisplayName: modelDisplay,
                    ProviderName: providerName,
                    CallCount: 1,
                    InputTokens: call.PureInputTokens,
                    ThinkingTokens: call.ThinkingTokens,
                    OutputTokens: call.PureOutputTokens,
                    CacheReadTokens: call.CacheReadTokens,
                    CacheWriteTokens: call.CacheWriteTokens);
            }
            else
            {
                bucketMap[key] = existing with
                {
                    CallCount = existing.CallCount + 1,
                    InputTokens = existing.InputTokens + call.PureInputTokens,
                    ThinkingTokens = existing.ThinkingTokens + call.ThinkingTokens,
                    OutputTokens = existing.OutputTokens + call.PureOutputTokens,
                    CacheReadTokens = existing.CacheReadTokens + call.CacheReadTokens,
                    CacheWriteTokens = existing.CacheWriteTokens + call.CacheWriteTokens,
                };
            }
        }

        var buckets = bucketMap.Values
            .OrderBy(b => b.TimestampMs)
            .ThenBy(b => b.ModelKey, StringComparer.Ordinal)
            .ToList();

        return new CodexCachedRolloutRecord
        {
            Fingerprint = fp,
            SessionId = sessionId,
            Cwd = cwd,
            Originator = originator,
            SourceKind = sourceKind,
            IsSubagent = isSubagent,
            ParentThreadId = parentThreadId,
            AgentNickname = agentNickname,
            AgentRole = agentRole,
            DefaultModel = NullIfWhiteSpace(fallbackModel),
            FirstUserPreview = firstUserPreview,
            TurnCount = turnCount,
            CreatedAtMs = createdAtMs,
            MaxTsMs = maxTsMs,
            Buckets = buckets,
        };
    }

    private static void AddMappedCall(
        List<RawCodexCall> target,
        long timestampMs,
        string modelRaw,
        CodexTokenTuple usage,
        bool includesReasoning)
    {
        if (usage.InputTokens <= 0 && usage.OutputTokens <= 0 && usage.CachedInputTokens <= 0 && usage.CacheWriteInputTokens <= 0)
            return;

        long cacheRead = Math.Max(0, usage.CachedInputTokens);
        long cacheWrite = Math.Max(0, usage.CacheWriteInputTokens);
        long pureInput = Math.Max(0, usage.InputTokens - cacheRead - cacheWrite);
        long thinking = Math.Max(0, usage.ReasoningOutputTokens);
        long pureOutput = includesReasoning
            ? Math.Max(0, usage.OutputTokens - thinking)
            : Math.Max(0, usage.OutputTokens);

        if (pureInput == 0 && thinking == 0 && pureOutput == 0 && cacheRead == 0 && cacheWrite == 0)
            return;

        target.Add(new RawCodexCall(timestampMs, modelRaw, pureInput, thinking, pureOutput, cacheRead, cacheWrite));
    }

    private static CodexTokenTuple ReadTokenTuple(JsonElement elem) => new(
        InputTokens: GetInt64Prop(elem, "input_tokens"),
        CachedInputTokens: GetInt64Prop(elem, "cached_input_tokens"),
        CacheWriteInputTokens: GetInt64Prop(elem, "cache_write_input_tokens"),
        OutputTokens: GetInt64Prop(elem, "output_tokens"),
        ReasoningOutputTokens: GetInt64Prop(elem, "reasoning_output_tokens"),
        TotalTokens: GetInt64Prop(elem, "total_tokens"));

    private static (bool IsSubagent, string? ParentId, string? Nickname, string? Role, string? SourceKind) ParseSourceJson(string? rawSource)
    {
        if (string.IsNullOrWhiteSpace(rawSource))
            return default;

        var trimmed = rawSource.Trim();
        if (!trimmed.StartsWith('{'))
            return (false, null, null, null, trimmed);

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            return ParseSourceElement(doc.RootElement);
        }
        catch
        {
            return (false, null, null, null, trimmed);
        }
    }

    private static (bool IsSubagent, string? ParentId, string? Nickname, string? Role, string? SourceKind) ParseSourceElement(JsonElement elem)
    {
        if (elem.ValueKind == JsonValueKind.String)
            return (false, null, null, null, elem.GetString());

        if (elem.ValueKind != JsonValueKind.Object)
            return default;

        if (!elem.TryGetProperty("subagent", out var subElem))
            return default;

        if (subElem.ValueKind == JsonValueKind.String)
            return (true, null, null, NullIfWhiteSpace(subElem.GetString()), "subagent");

        if (subElem.ValueKind != JsonValueKind.Object)
            return (true, null, null, null, "subagent");

        if (subElem.TryGetProperty("thread_spawn", out var spawn) && spawn.ValueKind == JsonValueKind.Object)
        {
            return (
                IsSubagent: true,
                ParentId: NullIfWhiteSpace(GetStringProp(spawn, "parent_thread_id")),
                Nickname: NullIfWhiteSpace(GetStringProp(spawn, "agent_nickname")),
                Role: NullIfWhiteSpace(GetStringProp(spawn, "agent_role")),
                SourceKind: "subagent");
        }

        if (subElem.TryGetProperty("other", out var otherElem) && otherElem.ValueKind == JsonValueKind.String)
        {
            return (true, null, null, NullIfWhiteSpace(otherElem.GetString()), "subagent");
        }

        return (true, null, null, null, "subagent");
    }

    internal static string FormatCodexModelDisplayName(string? rawModel)
    {
        if (string.IsNullOrWhiteSpace(rawModel))
            return "Codex (OpenAI)";

        var trimmed = rawModel.Trim();
        if (trimmed.Equals("codex", StringComparison.OrdinalIgnoreCase))
            return "Codex (OpenAI)";

        var parts = trimmed.Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return trimmed;

        var tokens = new List<string>(parts.Length);
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            if (p.Equals("gpt", StringComparison.OrdinalIgnoreCase)
                && i + 1 < parts.Length
                && parts[i + 1].Length > 0
                && char.IsDigit(parts[i + 1][0]))
            {
                tokens.Add($"GPT-{parts[i + 1]}");
                i++;
                continue;
            }

            if (p.Equals("gpt", StringComparison.OrdinalIgnoreCase))
            {
                tokens.Add("GPT");
                continue;
            }

            if (p.Length >= 2 && (p[0] == 'o' || p[0] == 'O') && char.IsDigit(p[1]))
            {
                tokens.Add("o" + p[1..]);
                continue;
            }

            tokens.Add(char.ToUpperInvariant(p[0]) + p[1..]);
        }

        return string.Join(' ', tokens);
    }

    internal static string ResolveProviderName(string? rawModel)
    {
        if (!string.IsNullOrWhiteSpace(rawModel))
        {
            if (rawModel.Contains("claude", StringComparison.OrdinalIgnoreCase)
                || rawModel.Contains("anthropic", StringComparison.OrdinalIgnoreCase))
                return "Anthropic Claude";

            if (rawModel.Contains("gemini", StringComparison.OrdinalIgnoreCase))
                return "Google Gemini";
        }

        return "OpenAI";
    }

    private static string? FormatAgentName(string? nickname, string? role)
    {
        if (nickname is not null && role is not null)
            return $"{nickname} ({role})";
        return nickname ?? role;
    }

    private static string? TryExtractUuidFromRolloutFileName(string filePath)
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

    private static string CanonicalizeFilePath(string path)
    {
        var s = path.Trim();
        if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            s = @"\\" + s[@"\\?\UNC\".Length..];
        else if (s.StartsWith(@"\\?\", StringComparison.Ordinal))
            s = s[@"\\?\".Length..];
        return Path.GetFullPath(s);
    }

    private static long NormalizeUnixTimestampMs(long raw)
    {
        if (raw <= 0)
            return 0;
        return raw < 10_000_000_000L ? raw * 1000L : raw;
    }

    private static long TryGetTimestampMs(JsonElement obj, string propName)
    {
        if (!obj.TryGetProperty(propName, out var el))
            return 0;

        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var num))
            return NormalizeUnixTimestampMs(num);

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

    private static string? ExtractUserMessagePreview(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var trimmed = text.Trim();
        if (trimmed.StartsWith("<", StringComparison.Ordinal)
            || trimmed.StartsWith("This is a system-generated", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var line = trimmed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        if (string.IsNullOrWhiteSpace(line))
            return null;

        return line.Length > 68 ? line[..65].TrimEnd() + "…" : line;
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

    private static CodexJsonlFingerprint CaptureFingerprint(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (fi.Exists)
                return new CodexJsonlFingerprint(fi.Length, new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds());
        }
        catch { }

        return default;
    }

    private CodexTokenUsageCacheDocument LoadCache()
    {
        if (memoryCache is not null)
            return memoryCache;

        var path = ResolveCachePath();
        if (!string.IsNullOrEmpty(path) && File.Exists(path))
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 65536);
                var doc = JsonSerializer.Deserialize(fs, CacheJsonContext.CodexTokenUsageCacheDocument);
                if (doc is not null && doc.SchemaVersion == CurrentCacheSchemaVersion && doc.Entries is not null)
                {
                    memoryCache = new CodexTokenUsageCacheDocument
                    {
                        SchemaVersion = CurrentCacheSchemaVersion,
                        Entries = new Dictionary<string, CodexCachedRolloutRecord>(doc.Entries, StringComparer.OrdinalIgnoreCase),
                    };
                    return memoryCache;
                }
            }
            catch { }
        }

        memoryCache = new CodexTokenUsageCacheDocument();
        return memoryCache;
    }

    private void SaveCache(CodexTokenUsageCacheDocument doc)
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
                JsonSerializer.Serialize(fs, doc, CacheJsonContext.CodexTokenUsageCacheDocument);
            }
            File.Move(tmpPath, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmpPath); } catch { }
        }
    }

    private string ResolveCachePath() =>
        cacheFilePath ?? Path.Combine(AppContext.BaseDirectory, "token-usage-cache-codex.json");

    private sealed record CodexThreadMeta(
        string Id,
        string RolloutPath,
        long CreatedAtMs,
        long UpdatedAtMs,
        string Source,
        string Originator,
        string ModelProvider,
        string Model,
        string Cwd,
        string Title,
        string Name,
        string Preview,
        string FirstUserMessage,
        string AgentNickname,
        string AgentRole);

    private readonly record struct ScannedRolloutFile(
        string Path,
        CodexJsonlFingerprint Fingerprint,
        long MtimeMs);

    private readonly record struct CodexParseMiss(
        int SlotIndex,
        ScannedRolloutFile File);

    private struct CodexRolloutSlot
    {
        public ScannedRolloutFile File;
        public CodexCachedRolloutRecord? Parsed;
    }

    private readonly record struct RawCodexCall(
        long TimestampMs,
        string ModelRaw,
        long PureInputTokens,
        long ThinkingTokens,
        long PureOutputTokens,
        long CacheReadTokens,
        long CacheWriteTokens);

    private readonly record struct CodexTokenTuple(
        long InputTokens,
        long CachedInputTokens,
        long CacheWriteInputTokens,
        long OutputTokens,
        long ReasoningOutputTokens,
        long TotalTokens)
    {
        public bool IsMonotonicFrom(CodexTokenTuple prev) =>
            InputTokens >= prev.InputTokens
            && CachedInputTokens >= prev.CachedInputTokens
            && CacheWriteInputTokens >= prev.CacheWriteInputTokens
            && OutputTokens >= prev.OutputTokens
            && ReasoningOutputTokens >= prev.ReasoningOutputTokens
            && TotalTokens >= prev.TotalTokens;

        public CodexTokenTuple Subtract(CodexTokenTuple prev) => new(
            InputTokens - prev.InputTokens,
            CachedInputTokens - prev.CachedInputTokens,
            CacheWriteInputTokens - prev.CacheWriteInputTokens,
            OutputTokens - prev.OutputTokens,
            ReasoningOutputTokens - prev.ReasoningOutputTokens,
            TotalTokens - prev.TotalTokens);
    }
}

internal readonly record struct CodexJsonlFingerprint(
    long FileSize,
    long FileMtimeMs);

internal sealed class CodexCachedRolloutRecord
{
    public CodexJsonlFingerprint Fingerprint { get; set; }
    public string? SessionId { get; set; }
    public string? Cwd { get; set; }
    public string? Originator { get; set; }
    public string? SourceKind { get; set; }
    public bool IsSubagent { get; set; }
    public string? ParentThreadId { get; set; }
    public string? AgentNickname { get; set; }
    public string? AgentRole { get; set; }
    public string? DefaultModel { get; set; }
    public string? FirstUserPreview { get; set; }
    public int TurnCount { get; set; }
    public long CreatedAtMs { get; set; }
    public long MaxTsMs { get; set; }
    public List<GenerationTurnBucket> Buckets { get; set; } = new();
}

internal sealed class CodexTokenUsageCacheDocument
{
    public int SchemaVersion { get; set; } = CodexTokenUsageScanner.CurrentCacheSchemaVersion;
    public Dictionary<string, CodexCachedRolloutRecord> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CodexTokenUsageCacheDocument))]
internal sealed partial class CodexTokenUsageCacheJsonContext : JsonSerializerContext;
