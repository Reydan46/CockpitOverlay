using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using CockpitOverlay.Native;

namespace CockpitOverlay.Core;

/// <summary>
/// Scans both Antigravity IDE/VS Code (~/.gemini/antigravity) and Antigravity CLI (~/.gemini/antigravity-cli)
/// conversation stores in strictly read-only mode, merging summaries with SQLite trajectory databases.
/// </summary>
public sealed class TokenUsageScanner
{
    public const int CurrentCacheSchemaVersion = 3;

    private static readonly JsonSerializerOptions CacheJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly TokenUsageCacheJsonContext CacheJsonContext = new(CacheJsonOptions);

    private readonly string? cacheFilePath;
    private readonly object syncLock = new();
    private TokenUsageCacheDocument? memoryCache;

    public TokenUsageScanner(string? cacheFilePath = null)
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

    /// <summary>
    /// Drops the in-memory parsed DB cache while keeping the on-disk JSON cache intact.
    /// </summary>
    public void ReleaseMemoryCache()
    {
        lock (syncLock)
        {
            memoryCache = null;
        }
    }

    public static (string IdeDir, string CliDir) ResolveDataDirectories(
        string? customIdeDir = null,
        string? customCliDir = null)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var defaultGemini = Path.Combine(home, ".gemini");

        var ideDir = !string.IsNullOrWhiteSpace(customIdeDir)
            ? Path.GetFullPath(customIdeDir.Trim())
            : Path.Combine(defaultGemini, "antigravity");

        string cliDir;
        if (!string.IsNullOrWhiteSpace(customCliDir))
        {
            cliDir = Path.GetFullPath(customCliDir.Trim());
        }
        else
        {
            var parent = Path.GetDirectoryName(ideDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var siblingCli = !string.IsNullOrEmpty(parent)
                ? Path.Combine(parent, "antigravity-cli")
                : Path.Combine(defaultGemini, "antigravity-cli");

            cliDir = Directory.Exists(siblingCli)
                ? siblingCli
                : Path.Combine(defaultGemini, "antigravity-cli");
        }

        return (ideDir, cliDir);
    }

    public static IReadOnlyList<string> DiscoverT3AcpDirectories(string? t3ProvidersRoot = null)
    {
        var root = !string.IsNullOrWhiteSpace(t3ProvidersRoot)
            ? Path.GetFullPath(t3ProvidersRoot.Trim())
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".t3",
                "userdata",
                "providers",
                "antigravity");

        if (!Directory.Exists(root))
            return Array.Empty<string>();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<string>();

        void TryAdd(string dir)
        {
            if (!Directory.Exists(dir))
                return;
            var full = Path.GetFullPath(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (seen.Add(full))
                results.Add(full);
        }

        try
        {
            if (Directory.Exists(Path.Combine(root, "conversations"))
                || File.Exists(Path.Combine(root, "conversation_summaries.db")))
            {
                TryAdd(root);
            }
            else
            {
                foreach (var subDir in Directory.EnumerateDirectories(root))
                {
                    TryAdd(Path.Combine(subDir, "antigravity-acp"));
                }
            }
        }
        catch
        {
            // Ignore unreadable profile directories
        }

        results.Sort(StringComparer.OrdinalIgnoreCase);
        return results;
    }

    internal static IReadOnlyList<string> ResolveDistinctT3Directories(
        string ideDir,
        string cliDir,
        IReadOnlyList<string>? customT3Dirs = null)
    {
        var candidates = customT3Dirs ?? DiscoverT3AcpDirectories();
        if (candidates.Count == 0)
            return Array.Empty<string>();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.GetFullPath(ideDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            Path.GetFullPath(cliDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
        };

        var result = new List<string>();
        foreach (var raw in candidates)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            var full = Path.GetFullPath(raw.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (Directory.Exists(full) && seen.Add(full))
                result.Add(full);
        }

        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    public TokenScanReport Scan(
        string? customIdeDir = null,
        string? customCliDir = null,
        bool forceRescan = false,
        IReadOnlyList<string>? customT3Dirs = null)
    {
        var sw = Stopwatch.StartNew();
        var (ideDir, cliDir) = ResolveDataDirectories(customIdeDir, customCliDir);
        bool ideExists = Directory.Exists(ideDir);
        bool cliExists = Directory.Exists(cliDir);
        var t3Dirs = ResolveDistinctT3Directories(ideDir, cliDir, customT3Dirs);
        bool t3Exists = t3Dirs.Count > 0;

        lock (syncLock)
        {
            var cache = forceRescan ? new TokenUsageCacheDocument() : LoadCache();
            var nextCacheEntries = new Dictionary<string, TokenUsageCachedDbRecord>(StringComparer.OrdinalIgnoreCase);

            // 1. Read summaries and conversation_parents links from IDE, CLI, and T3 ACP stores
            var summaries = new Dictionary<string, MergedSummary>(StringComparer.OrdinalIgnoreCase);
            var forkParents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (ideExists)
                ReadSummariesDb(Path.Combine(ideDir, "conversation_summaries.db"), isCliSummaryDb: false, summaries, forkParents);
            if (cliExists && !string.Equals(ideDir, cliDir, StringComparison.OrdinalIgnoreCase))
                ReadSummariesDb(Path.Combine(cliDir, "conversation_summaries.db"), isCliSummaryDb: true, summaries, forkParents);
            foreach (var t3Dir in t3Dirs)
                ReadSummariesDb(Path.Combine(t3Dir, "conversation_summaries.db"), isCliSummaryDb: false, summaries, forkParents);

            // 2. Single-pass directory scan for .db, .db-wal, and .pb across IDE, CLI, and T3 ACP conversations/
            var ideSnap = ideExists ? ScanConversationDirectory(ideDir, includePb: true) : ConversationDirSnapshot.Empty;
            var cliSnap = cliExists && !string.Equals(ideDir, cliDir, StringComparison.OrdinalIgnoreCase)
                ? ScanConversationDirectory(cliDir, includePb: false)
                : ConversationDirSnapshot.Empty;
            var t3DbFiles = new Dictionary<string, ScannedDbFile>(StringComparer.OrdinalIgnoreCase);
            foreach (var t3Dir in t3Dirs)
            {
                var t3Snap = ScanConversationDirectory(t3Dir, includePb: false);
                foreach (var kv in t3Snap.DbFiles)
                {
                    if (!t3DbFiles.TryGetValue(kv.Key, out var existingFile)
                        || kv.Value.Fingerprint.DbSize > existingFile.Fingerprint.DbSize)
                    {
                        t3DbFiles[kv.Key] = kv.Value;
                    }
                }
            }

            // Collect union of all conversation IDs
            var allIds = new HashSet<string>(summaries.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (var id in ideSnap.DbFiles.Keys) allIds.Add(id);
            foreach (var id in cliSnap.DbFiles.Keys) allIds.Add(id);
            foreach (var id in t3DbFiles.Keys) allIds.Add(id);

            int dbChecked = 0;
            int cacheHits = 0;
            int cacheMisses = 0;
            bool cacheDirty = forceRescan;

            var slots = new SessionBuildSlot[allIds.Count];
            var misses = new List<ParseMissItem>();
            int slotIdx = 0;

            foreach (var id in allIds)
            {
                summaries.TryGetValue(id, out var sum);

                // Resolve best .db file across IDE, CLI, and T3 ACP (if multiple exist, pick largest)
                ScannedDbFile? bestDb = null;
                bool isCliDb = false;
                bool isT3Db = false;
                bool hasIdeDb = ideSnap.DbFiles.TryGetValue(id, out var ideDb);
                bool hasCliDb = cliSnap.DbFiles.TryGetValue(id, out var cliDb);
                bool hasT3Db = t3DbFiles.TryGetValue(id, out var t3Db);

                int candCount = (hasIdeDb ? 1 : 0) + (hasCliDb ? 1 : 0) + (hasT3Db ? 1 : 0);
                if (candCount == 1)
                {
                    if (hasIdeDb) { bestDb = ideDb; }
                    else if (hasCliDb) { bestDb = cliDb; isCliDb = true; }
                    else { bestDb = t3Db; isT3Db = true; }
                }
                else if (candCount > 1)
                {
                    long bestLen = -1;
                    if (hasIdeDb)
                    {
                        bestDb = ideDb;
                        bestLen = ideDb.Fingerprint.DbSize;
                    }
                    if (hasCliDb && cliDb.Fingerprint.DbSize > bestLen)
                    {
                        bestDb = cliDb;
                        isCliDb = true;
                        isT3Db = false;
                        bestLen = cliDb.Fingerprint.DbSize;
                    }
                    if (hasT3Db && t3Db.Fingerprint.DbSize > bestLen)
                    {
                        bestDb = t3Db;
                        isCliDb = false;
                        isT3Db = true;
                    }
                }

                TokenUsageCachedDbRecord? parsedDb = null;
                long fileMtimeMs = 0;

                if (bestDb is { } dbFile)
                {
                    dbChecked++;
                    var fp = dbFile.Fingerprint;
                    fileMtimeMs = fp.WalMtimeMs > fp.DbMtimeMs ? fp.WalMtimeMs : fp.DbMtimeMs;

                    if (!forceRescan
                        && cache.Entries.TryGetValue(dbFile.Path, out var existing)
                        && existing.Fingerprint.Equals(fp))
                    {
                        parsedDb = existing;
                        cacheHits++;
                    }
                    else
                    {
                        misses.Add(new ParseMissItem(slotIdx, id, dbFile));
                        cacheMisses++;
                        cacheDirty = true;
                    }
                }

                slots[slotIdx] = new SessionBuildSlot
                {
                    Id = id,
                    Summary = sum,
                    DbPath = bestDb?.Path,
                    SourceRootDir = bestDb?.RootDir ?? (ideExists ? ideDir : (cliExists ? cliDir : (t3Dirs.Count > 0 ? t3Dirs[0] : null))),
                    IsCliDb = isCliDb,
                    IsT3Db = isT3Db,
                    FileMtimeMs = fileMtimeMs,
                    ParsedDb = parsedDb,
                };
                slotIdx++;
            }

            if (misses.Count == 1)
            {
                var m = misses[0];
                var rec = ParseConversationDatabase(m.Id, m.File.Path, m.File.Fingerprint, m.File.HasWal);
                rec.Fingerprint = CaptureFingerprint(m.File.Path);
                slots[m.SlotIndex].ParsedDb = rec;
            }
            else if (misses.Count > 1)
            {
                var parsedMisses = new TokenUsageCachedDbRecord[misses.Count];
                var parallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8),
                };
                Parallel.For(0, misses.Count, parallelOptions, i =>
                {
                    var m = misses[i];
                    var rec = ParseConversationDatabase(m.Id, m.File.Path, m.File.Fingerprint, m.File.HasWal);
                    rec.Fingerprint = CaptureFingerprint(m.File.Path);
                    parsedMisses[i] = rec;
                });
                for (int i = 0; i < misses.Count; i++)
                {
                    slots[misses[i].SlotIndex].ParsedDb = parsedMisses[i];
                }
            }

            // Process conversations in deterministic ancestry/age order so forked copies sharing
            // message_id values never double-count turns owned by earlier/root conversations.
            var ancestryParentById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < slots.Length; i++)
            {
                ref readonly var slot = ref slots[i];
                var ancestryParent = NullIfWhiteSpace(slot.Summary?.ParentConversationId);
                if (ancestryParent is null
                    && !string.IsNullOrWhiteSpace(slot.ParsedDb?.RootCascadeId)
                    && !string.Equals(slot.ParsedDb!.RootCascadeId, slot.Id, StringComparison.OrdinalIgnoreCase))
                {
                    ancestryParent = slot.ParsedDb.RootCascadeId.Trim();
                }
                if (ancestryParent is null
                    && forkParents.TryGetValue(slot.Id, out var forkParent)
                    && !string.Equals(forkParent, slot.Id, StringComparison.OrdinalIgnoreCase))
                {
                    ancestryParent = forkParent;
                }
                if (ancestryParent is not null
                    && !string.Equals(ancestryParent, slot.Id, StringComparison.OrdinalIgnoreCase))
                {
                    ancestryParentById[slot.Id] = ancestryParent;
                }
            }
            foreach (var kv in forkParents)
            {
                if (!string.Equals(kv.Key, kv.Value, StringComparison.OrdinalIgnoreCase))
                    ancestryParentById.TryAdd(kv.Key, kv.Value);
            }

            var dedupOrder = new DedupOrderItem[slots.Length];
            for (int i = 0; i < slots.Length; i++)
            {
                ref readonly var slot = ref slots[i];
                int depth = ComputeAncestryDepth(slot.Id, ancestryParentById, slot.Summary?.NestingDepth ?? 0);
                int hasParent = ancestryParentById.ContainsKey(slot.Id) ? 1 : 0;
                long createdMs = slot.ParsedDb?.CreatedAtMs ?? 0;
                long createdKey = createdMs > 0 ? createdMs : long.MaxValue;
                long activityHint = slot.ParsedDb?.MaxStepTsMs > 0
                    ? slot.ParsedDb.MaxStepTsMs
                    : (slot.Summary?.LastModifiedMs > 0
                        ? slot.Summary.LastModifiedMs
                        : (slot.FileMtimeMs > 0 ? slot.FileMtimeMs : createdMs));
                long activityKey = activityHint > 0 ? activityHint : long.MaxValue;
                dedupOrder[i] = new DedupOrderItem(depth, hasParent, createdKey, activityKey, slot.Id, i);
            }
            Array.Sort(dedupOrder, DedupOrderItemComparer.Instance);

            var seenMessageHashes = new HashSet<(ulong Hi, ulong Lo)>();
            var sessions = new List<SessionUsageEntry>(slots.Length);
            for (int k = 0; k < dedupOrder.Length; k++)
            {
                ref readonly var slot = ref slots[dedupOrder[k].SlotIndex];
                var id = slot.Id;
                var sum = slot.Summary;
                var parsedDb = slot.ParsedDb;
                long fileMtimeMs = slot.FileMtimeMs;

                if (slot.DbPath is not null && parsedDb is not null)
                    nextCacheEntries[slot.DbPath] = parsedDb;

                IReadOnlyList<GenerationTurnBucket> finalBuckets;
                if (parsedDb is null)
                {
                    finalBuckets = Array.Empty<GenerationTurnBucket>();
                }
                else if (parsedDb.ExactTurns.Count == 0)
                {
                    finalBuckets = parsedDb.Buckets;
                }
                else
                {
                    finalBuckets = BuildDeduplicatedBuckets(parsedDb, seenMessageHashes);
                }

                // Determine data state
                SessionDataState dataState;
                if (parsedDb is not null)
                {
                    dataState = finalBuckets.Count > 0
                        ? SessionDataState.SqliteExact
                        : SessionDataState.EmptySession;
                }
                else if (ideSnap.PbFiles.ContainsKey(id))
                {
                    dataState = SessionDataState.LegacyProtobuf;
                }
                else
                {
                    dataState = SessionDataState.MissingDatabase;
                }

                // Merge workspace path
                var rawWorkspace = !string.IsNullOrWhiteSpace(sum?.WorkspaceUri)
                    ? sum!.WorkspaceUri
                    : parsedDb?.WorkspaceUri ?? string.Empty;
                var (wsPath, wsName) = NormalizeWorkspace(rawWorkspace);

                // Merge timestamps
                long createdMs = parsedDb?.CreatedAtMs ?? 0;
                long lastModMs = sum?.LastModifiedMs ?? 0;
                if (parsedDb is not null)
                {
                    if (parsedDb.MaxStepTsMs > lastModMs)
                        lastModMs = parsedDb.MaxStepTsMs;
                    if (lastModMs <= 0 && fileMtimeMs > 0)
                        lastModMs = fileMtimeMs;
                }
                else if (lastModMs <= 0 && ideSnap.PbFiles.TryGetValue(id, out var pbInfo))
                {
                    lastModMs = pbInfo.MtimeMs;
                }

                if (createdMs <= 0)
                    createdMs = lastModMs;

                // Merge step count
                int stepCount = Math.Max(sum?.StepCount ?? 0, parsedDb?.StepCount ?? 0);

                // Determine surface kind (check T3 before CLI because antigravity-acp DBs may carry CLI source codes)
                bool isT3Origin = slot.IsT3Db;
                bool isCliOrigin = slot.IsCliDb
                    || (sum?.IsCliSource == true)
                    || parsedDb?.DbSourceCode == 17
                    || (parsedDb?.TrajectorySource?.Contains("CLI", StringComparison.OrdinalIgnoreCase) == true);

                var groupId = NullIfWhiteSpace(sum?.GroupId);
                var parentId = NullIfWhiteSpace(sum?.ParentConversationId);
                var agentName = NullIfWhiteSpace(sum?.AgentName);
                int nesting = sum?.NestingDepth ?? 0;

                if (parentId is null
                    && !string.IsNullOrWhiteSpace(parsedDb?.RootCascadeId)
                    && !string.Equals(parsedDb!.RootCascadeId, id, StringComparison.OrdinalIgnoreCase))
                {
                    parentId = parsedDb.RootCascadeId;
                }

                SessionSurfaceKind surface;
                if (groupId is not null)
                {
                    surface = SessionSurfaceKind.Swarm;
                }
                else if (nesting > 0 || parentId is not null || agentName is not null)
                {
                    surface = SessionSurfaceKind.Subagent;
                }
                else if (isT3Origin)
                {
                    surface = SessionSurfaceKind.T3;
                }
                else if (isCliOrigin)
                {
                    surface = SessionSurfaceKind.Cli;
                }
                else
                {
                    surface = SessionSurfaceKind.VsCode;
                }

                // Merge human-readable title
                var title = ResolveTitle(id, sum?.Title, sum?.Preview, agentName);

                sessions.Add(new SessionUsageEntry(
                    ConversationId: id,
                    Title: title,
                    WorkspaceName: wsName,
                    WorkspacePath: wsPath,
                    Surface: surface,
                    IsCliBacking: isCliOrigin,
                    DataState: dataState,
                    AgentName: agentName,
                    ParentConversationId: parentId,
                    GroupId: groupId,
                    StepCount: stepCount,
                    CreatedAtMs: createdMs,
                    LastModifiedAtMs: lastModMs,
                    Buckets: finalBuckets,
                    SourceRootDir: slot.SourceRootDir));
            }

            if (cacheDirty || nextCacheEntries.Count != cache.Entries.Count)
            {
                memoryCache = new TokenUsageCacheDocument
                {
                    SchemaVersion = CurrentCacheSchemaVersion,
                    Entries = nextCacheEntries,
                };
                SaveCache(memoryCache);
            }

            sessions.Sort((a, b) => b.LastModifiedAtMs.CompareTo(a.LastModifiedAtMs));
            sw.Stop();

            return new TokenScanReport(
                IdeDataDir: ideDir,
                CliDataDir: cliDir,
                IdeDirExists: ideExists,
                CliDirExists: cliExists,
                DbFilesChecked: dbChecked,
                CacheHits: cacheHits,
                CacheMisses: cacheMisses,
                DurationMs: sw.ElapsedMilliseconds,
                SyncedAt: DateTimeOffset.Now,
                Sessions: sessions,
                T3DataDirs: t3Dirs,
                T3DirExists: t3Exists);
        }
    }

    private static void ReadSummariesDb(
        string summariesDbPath,
        bool isCliSummaryDb,
        Dictionary<string, MergedSummary> target,
        Dictionary<string, string> forkParents)
    {
        if (!File.Exists(summariesDbPath))
            return;

        using var db = WinSqlite3.Database.TryOpenReadOnly(summariesDbPath);
        if (db is null)
            return;

        using (var parentsStmt = db.TryPrepare("SELECT conversation_id, parent_id FROM conversation_parents"))
        {
            if (parentsStmt is not null)
            {
                while (parentsStmt.Step())
                {
                    var cid = parentsStmt.GetString(0).Trim();
                    var pid = parentsStmt.GetString(1).Trim();
                    if (!string.IsNullOrEmpty(cid)
                        && !string.IsNullOrEmpty(pid)
                        && !string.Equals(cid, pid, StringComparison.OrdinalIgnoreCase))
                    {
                        forkParents.TryAdd(cid, pid);
                    }
                }
            }
        }

        using var stmt = db.TryPrepare(
            "SELECT conversation_id, title, preview, step_count, last_modified_time, workspace_uris, source, agent_name, parent_conversation_id, nesting_depth, group_id FROM conversation_summaries");
        if (stmt is null)
            return;

        while (stmt.Step())
        {
            var cid = stmt.GetString(0).Trim();
            if (string.IsNullOrEmpty(cid))
                continue;

            var title = stmt.GetString(1).Trim();
            var preview = stmt.GetString(2).Trim();
            int stepCount = (int)Math.Clamp(stmt.GetInt64(3), 0, int.MaxValue);
            long modMs = ParseSummaryDateTimeMs(stmt.GetString(4));
            var wsRaw = stmt.GetString(5);
            var source = stmt.GetString(6);
            var agentName = stmt.GetString(7).Trim();
            var parentId = stmt.GetString(8).Trim();
            int nesting = (int)Math.Clamp(stmt.GetInt64(9), 0, 100);
            var groupId = stmt.GetString(10).Trim();

            bool isCli = isCliSummaryDb || source.Contains("CLI", StringComparison.OrdinalIgnoreCase);

            if (!target.TryGetValue(cid, out var cur))
            {
                target[cid] = new MergedSummary
                {
                    Title = title,
                    Preview = preview,
                    StepCount = stepCount,
                    LastModifiedMs = modMs,
                    WorkspaceUri = ExtractFirstWorkspaceUri(wsRaw),
                    IsCliSource = isCli,
                    AgentName = agentName,
                    ParentConversationId = parentId,
                    NestingDepth = nesting,
                    GroupId = groupId,
                };
            }
            else
            {
                if (string.IsNullOrWhiteSpace(cur.Title) && !string.IsNullOrWhiteSpace(title))
                    cur.Title = title;
                if (string.IsNullOrWhiteSpace(cur.Preview) && !string.IsNullOrWhiteSpace(preview))
                    cur.Preview = preview;
                if (stepCount > cur.StepCount)
                    cur.StepCount = stepCount;
                if (modMs > cur.LastModifiedMs)
                    cur.LastModifiedMs = modMs;
                if (string.IsNullOrWhiteSpace(cur.WorkspaceUri))
                    cur.WorkspaceUri = ExtractFirstWorkspaceUri(wsRaw);
                if (isCli)
                    cur.IsCliSource = true;
                if (string.IsNullOrWhiteSpace(cur.AgentName) && !string.IsNullOrWhiteSpace(agentName))
                    cur.AgentName = agentName;
                if (string.IsNullOrWhiteSpace(cur.ParentConversationId) && !string.IsNullOrWhiteSpace(parentId))
                    cur.ParentConversationId = parentId;
                if (nesting > cur.NestingDepth)
                    cur.NestingDepth = nesting;
                if (string.IsNullOrWhiteSpace(cur.GroupId) && !string.IsNullOrWhiteSpace(groupId))
                    cur.GroupId = groupId;
            }
        }
    }

    private static TokenUsageCachedDbRecord ParseConversationDatabase(
        string conversationId,
        string dbPath,
        TokenUsageDbFingerprint fp,
        bool? hasWal = null)
    {
        var fallbackTsMs = fp.WalMtimeMs > fp.DbMtimeMs ? fp.WalMtimeMs : fp.DbMtimeMs;

        using var db = WinSqlite3.Database.TryOpenReadOnly(dbPath, hasWal: hasWal);
        if (db is null)
        {
            return new TokenUsageCachedDbRecord
            {
                Fingerprint = fp,
                Buckets = new List<GenerationTurnBucket>(),
            };
        }

        int dbSourceCode = 0;
        using (var metaStmt = db.TryPrepare("SELECT source FROM trajectory_meta LIMIT 1"))
        {
            if (metaStmt is not null && metaStmt.Step())
                dbSourceCode = (int)metaStmt.GetInt64(0);
        }

        long createdAtMs = 0;
        string? workspaceUri = null;
        using (var blobStmt = db.TryPrepare("SELECT data FROM trajectory_metadata_blob LIMIT 1"))
        {
            if (blobStmt is not null && blobStmt.Step())
            {
                ParseTrajectoryMetadataBlob(blobStmt.GetBlobSpan(0), out createdAtMs, out workspaceUri);
            }
        }

        var stepTimestamps = new Dictionary<int, long>();
        int stepCount = 0;
        long maxStepTsMs = 0;
        using (var stepsStmt = db.TryPrepare("SELECT idx, metadata FROM steps"))
        {
            if (stepsStmt is not null)
            {
                while (stepsStmt.Step())
                {
                    stepCount++;
                    int idx = (int)stepsStmt.GetInt64(0);
                    var metaSpan = stepsStmt.GetBlobSpan(1);
                    if (metaSpan.Length > 0 && TryParseStepTimestampMs(metaSpan, out long stepTs) && stepTs > 0)
                    {
                        stepTimestamps[idx] = stepTs;
                        if (stepTs > maxStepTsMs)
                            maxStepTsMs = stepTs;
                    }
                }
            }
        }

        var bucketMap = new Dictionary<(long MinuteMs, string ModelKey), GenerationTurnBucket>();
        var exactTurns = new List<TokenUsageCachedExactTurn>();
        var seenInDbHashes = new HashSet<(ulong Hi, ulong Lo)>();
        string? rootCascadeId = null;
        string? trajectorySource = null;
        long runningTsMs = createdAtMs > 0 ? createdAtMs : (maxStepTsMs > 0 ? maxStepTsMs : fallbackTsMs);

        using (var genStmt = db.TryPrepare("SELECT idx, data FROM gen_metadata ORDER BY idx"))
        {
            if (genStmt is not null)
            {
                while (genStmt.Step())
                {
                    var blob = genStmt.GetBlobSpan(1);
                    if (blob.Length == 0)
                        continue;

                    if (!TryParseGenMetadata(blob, out var gen))
                        continue;

                    if (string.IsNullOrEmpty(rootCascadeId) && !string.IsNullOrEmpty(gen.RootCascadeId))
                        rootCascadeId = gen.RootCascadeId;
                    if (string.IsNullOrEmpty(trajectorySource) && !string.IsNullOrEmpty(gen.TrajectorySource))
                        trajectorySource = gen.TrajectorySource;

                    long callTs = ResolveGenerationTimestamp(gen, stepTimestamps, runningTsMs);
                    if (callTs > 0)
                        runningTsMs = callTs;
                    if (callTs > maxStepTsMs)
                        maxStepTsMs = callTs;

                    bool hasTiming = gen.StreamDurationMs > 0;
                    long callTtftMs = hasTiming ? gen.TtftMs : 0;
                    long callStreamMs = hasTiming ? gen.StreamDurationMs : 0;

                    if (gen.HasMessageId)
                    {
                        if (!seenInDbHashes.Add((gen.MsgHashHi, gen.MsgHashLo)))
                            continue;

                        exactTurns.Add(new TokenUsageCachedExactTurn(
                            TimestampMs: callTs,
                            ModelKey: gen.ModelKey,
                            ModelDisplayName: gen.ModelDisplayName,
                            ProviderName: gen.ProviderName,
                            MsgHashHi: gen.MsgHashHi,
                            MsgHashLo: gen.MsgHashLo,
                            InputTokens: gen.InputTokens,
                            ThinkingTokens: gen.ThinkingTokens,
                            OutputTokens: gen.OutputTokens,
                            CacheReadTokens: gen.CacheReadTokens,
                            CacheWriteTokens: gen.CacheWriteTokens,
                            TtftMs: callTtftMs,
                            StreamDurationMs: callStreamMs));
                        continue;
                    }

                    long minuteKey = callTs > 0 ? (callTs / 60_000L) * 60_000L : 0;
                    var key = (minuteKey, gen.ModelKey);
                    long timedGenTokens = hasTiming ? gen.OutputTokens + gen.ThinkingTokens : 0;
                    int callTimedCount = hasTiming ? 1 : 0;
                    MergeBucket(
                        bucketMap,
                        key,
                        new GenerationTurnBucket(
                            TimestampMs: callTs,
                            ModelKey: gen.ModelKey,
                            ModelDisplayName: gen.ModelDisplayName,
                            ProviderName: gen.ProviderName,
                            CallCount: 1,
                            InputTokens: gen.InputTokens,
                            ThinkingTokens: gen.ThinkingTokens,
                            OutputTokens: gen.OutputTokens,
                            CacheReadTokens: gen.CacheReadTokens,
                            CacheWriteTokens: gen.CacheWriteTokens,
                            TtftMs: callTtftMs,
                            StreamDurationMs: callStreamMs,
                            TimedCallCount: callTimedCount,
                            TimedGeneratedTokens: timedGenTokens));
                }
            }
        }

        var buckets = bucketMap.Values
            .OrderBy(b => b.TimestampMs)
            .ThenBy(b => b.ModelKey, StringComparer.Ordinal)
            .ToList();

        return new TokenUsageCachedDbRecord
        {
            Fingerprint = fp,
            DbSourceCode = dbSourceCode,
            StepCount = stepCount,
            CreatedAtMs = createdAtMs,
            MaxStepTsMs = maxStepTsMs,
            WorkspaceUri = workspaceUri,
            RootCascadeId = rootCascadeId,
            TrajectorySource = trajectorySource,
            Buckets = buckets,
            ExactTurns = exactTurns,
        };
    }

    internal static void ParseTrajectoryMetadataBlob(
        ReadOnlySpan<byte> blob,
        out long createdAtMs,
        out string? workspaceUri)
    {
        createdAtMs = 0;
        workspaceUri = null;
        string? fallbackUri = null;

        var r = new ProtobufReader(blob);
        while (r.TryReadTag(out int field, out int wt))
        {
            if (field == 1 && wt == ProtobufReader.WireLengthDelimited && r.TryReadLengthDelimited(out var wsMsg))
            {
                var sub = new ProtobufReader(wsMsg);
                while (sub.TryReadTag(out int sf, out int swt))
                {
                    if (sf == 1 && swt == ProtobufReader.WireLengthDelimited && sub.TryReadString(out var u) && !string.IsNullOrWhiteSpace(u))
                    {
                        workspaceUri ??= u;
                    }
                    else if (!sub.TrySkip(swt))
                    {
                        break;
                    }
                }
            }
            else if (field == 2 && wt == ProtobufReader.WireLengthDelimited && r.TryReadLengthDelimited(out var tsMsg))
            {
                if (ProtobufReader.TryReadTimestampMs(tsMsg, out var ts))
                    createdAtMs = ts;
            }
            else if (field == 7 && wt == ProtobufReader.WireLengthDelimited && r.TryReadString(out var u7))
            {
                if (!string.IsNullOrWhiteSpace(u7))
                    fallbackUri ??= u7;
            }
            else if (!r.TrySkip(wt))
            {
                break;
            }
        }

        workspaceUri ??= fallbackUri;
    }

    internal static bool TryParseStepTimestampMs(ReadOnlySpan<byte> stepMetadata, out long timestampMs)
    {
        timestampMs = 0;
        var r = new ProtobufReader(stepMetadata);
        while (r.TryReadTag(out int field, out int wt))
        {
            if (field == 1 && wt == ProtobufReader.WireLengthDelimited && r.TryReadLengthDelimited(out var tsMsg))
            {
                if (ProtobufReader.TryReadTimestampMs(tsMsg, out timestampMs))
                    return true;
            }
            else if (!r.TrySkip(wt))
            {
                break;
            }
        }

        return false;
    }

    internal static bool TryParseGenMetadata(ReadOnlySpan<byte> data, out ParsedGenCall result)
    {
        result = default;
        int firstStepIdx = -1;
        bool hasGenInfo = false;

        long modelEnum = 0;
        string modelSlug = string.Empty;
        string modelDisplay = string.Empty;
        string modelEnumPlaceholder = string.Empty;
        string trajectorySource = string.Empty;
        string rootCascadeId = string.Empty;
        int lastStepIdx = -1;

        bool hasPrimaryUsage = false;
        RawUsage primaryUsage = default;
        bool hasFallbackUsage = false;
        RawUsage fallbackUsage = default;
        long ttftMs = 0;
        long streamDurationMs = 0;

        var top = new ProtobufReader(data);
        while (top.TryReadTag(out int field, out int wt))
        {
            if (field == 2)
            {
                if (wt == ProtobufReader.WireVarint && top.TryReadInt64(out var s0))
                {
                    if (firstStepIdx < 0 && s0 >= 0 && s0 <= int.MaxValue)
                        firstStepIdx = (int)s0;
                }
                else if (wt == ProtobufReader.WireLengthDelimited && top.TryReadLengthDelimited(out var packed))
                {
                    var pr = new ProtobufReader(packed);
                    if (firstStepIdx < 0 && pr.TryReadInt64(out var sp) && sp >= 0 && sp <= int.MaxValue)
                        firstStepIdx = (int)sp;
                }
                else if (!top.TrySkip(wt))
                {
                    break;
                }
            }
            else if (field == 1 && wt == ProtobufReader.WireLengthDelimited && top.TryReadLengthDelimited(out var genMsg))
            {
                hasGenInfo = true;
                var gr = new ProtobufReader(genMsg);
                while (gr.TryReadTag(out int gf, out int gwt))
                {
                    if (gf == 3 && gwt == ProtobufReader.WireVarint && gr.TryReadInt64(out var me))
                    {
                        modelEnum = me;
                    }
                    else if (gf == 4 && gwt == ProtobufReader.WireLengthDelimited && gr.TryReadLengthDelimited(out var uMsg))
                    {
                        primaryUsage = ParseUsageSubmessage(uMsg);
                        hasPrimaryUsage = true;
                    }
                    else if (gf == 11 && gwt == ProtobufReader.WireLengthDelimited && gr.TryReadLengthDelimited(out var ttftMsg))
                    {
                        if (ProtobufReader.TryReadDurationMs(ttftMsg, out var d))
                            ttftMs = d;
                    }
                    else if (gf == 12 && gwt == ProtobufReader.WireLengthDelimited && gr.TryReadLengthDelimited(out var streamMsg))
                    {
                        if (ProtobufReader.TryReadDurationMs(streamMsg, out var d))
                            streamDurationMs = d;
                    }
                    else if (gf == 17 && gwt == ProtobufReader.WireLengthDelimited && gr.TryReadLengthDelimited(out var wrapMsg))
                    {
                        var wr = new ProtobufReader(wrapMsg);
                        while (wr.TryReadTag(out int wf, out int wwt))
                        {
                            if (wf == 2 && wwt == ProtobufReader.WireLengthDelimited && wr.TryReadLengthDelimited(out var u2Msg))
                            {
                                fallbackUsage = ParseUsageSubmessage(u2Msg);
                                hasFallbackUsage = true;
                            }
                            else if (!wr.TrySkip(wwt))
                            {
                                break;
                            }
                        }
                    }
                    else if (gf == 19 && gwt == ProtobufReader.WireLengthDelimited && gr.TryReadString(out var slug))
                    {
                        modelSlug = slug;
                    }
                    else if (gf == 20 && gwt == ProtobufReader.WireLengthDelimited && gr.TryReadLengthDelimited(out var kvMsg))
                    {
                        ParseKeyValuePair(kvMsg, out var k, out var v);
                        switch (k)
                        {
                            case "trajectory_source":
                                trajectorySource = v;
                                break;
                            case "root_cascade_id":
                                rootCascadeId = v;
                                break;
                            case "model_enum":
                                modelEnumPlaceholder = v;
                                break;
                            case "last_step_index":
                                if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int lsi))
                                    lastStepIdx = lsi;
                                break;
                        }
                    }
                    else if (gf == 21 && gwt == ProtobufReader.WireLengthDelimited && gr.TryReadString(out var disp))
                    {
                        modelDisplay = disp;
                    }
                    else if (!gr.TrySkip(gwt))
                    {
                        break;
                    }
                }
            }
            else if (!top.TrySkip(wt))
            {
                break;
            }
        }

        if (!hasGenInfo)
            return false;

        var u = hasPrimaryUsage ? primaryUsage : (hasFallbackUsage ? fallbackUsage : default);
        if (modelEnum == 0 && u.ModelEnum != 0)
            modelEnum = u.ModelEnum;

        // Strictly separate Output and Thinking tokens without double-counting:
        // field 3 = Output + Thinking combined; field 9 = pure Output; field 10 = Thinking.
        long outputTokens = u.PureOutputTokens;
        long thinkingTokens = u.ThinkingTokens;
        if (outputTokens == 0 && thinkingTokens == 0 && u.CombinedOutputTokens > 0)
            outputTokens = u.CombinedOutputTokens;

        var resolvedDisplay = ResolveModelDisplayName(modelDisplay, modelEnum, modelSlug, modelEnumPlaceholder);
        var modelKey = ResolveModelKey(resolvedDisplay, modelEnum, modelSlug);
        var provider = ResolveProviderName(u.ProviderId, modelSlug, resolvedDisplay);

        result = new ParsedGenCall(
            FirstStepIndex: firstStepIdx,
            LastStepIndex: lastStepIdx,
            ModelKey: modelKey,
            ModelDisplayName: resolvedDisplay,
            ProviderName: provider,
            InputTokens: Math.Max(0, u.InputTokens),
            ThinkingTokens: Math.Max(0, thinkingTokens),
            OutputTokens: Math.Max(0, outputTokens),
            CacheReadTokens: Math.Max(0, u.CacheReadTokens),
            CacheWriteTokens: Math.Max(0, u.CacheWriteTokens),
            TrajectorySource: trajectorySource,
            RootCascadeId: rootCascadeId,
            TtftMs: Math.Max(0, ttftMs),
            StreamDurationMs: Math.Max(0, streamDurationMs),
            HasMessageId: u.HasMessageId,
            MsgHashHi: u.MsgHashHi,
            MsgHashLo: u.MsgHashLo);
        return true;
    }

    private static RawUsage ParseUsageSubmessage(ReadOnlySpan<byte> span)
    {
        RawUsage u = default;
        var r = new ProtobufReader(span);
        while (r.TryReadTag(out int f, out int wt))
        {
            if (wt == ProtobufReader.WireVarint && r.TryReadInt64(out long val))
            {
                switch (f)
                {
                    case 1: u.ModelEnum = val; break;
                    case 2: u.InputTokens = val; break;
                    case 3: u.CombinedOutputTokens = val; break;
                    case 4: u.CacheWriteTokens = val; break;
                    case 5: u.CacheReadTokens = val; break;
                    case 6: u.ProviderId = val; break;
                    case 9: u.PureOutputTokens = val; break;
                    case 10: u.ThinkingTokens = val; break;
                }
            }
            else if (f == 7 && wt == ProtobufReader.WireLengthDelimited && r.TryReadLengthDelimited(out var msgIdBytes))
            {
                if (TryHashMessageIdUtf8(msgIdBytes, out var hash))
                {
                    u.HasMessageId = true;
                    u.MsgHashHi = hash.Hi;
                    u.MsgHashLo = hash.Lo;
                }
            }
            else if (!r.TrySkip(wt))
            {
                break;
            }
        }

        return u;
    }

    private static ulong SplitMix64(ulong x)
    {
        unchecked
        {
            x += 0x9e37_79b9_7f4a_7c15UL;
            x = (x ^ (x >> 30)) * 0xbf58_476d_1ce4_e5b9UL;
            x = (x ^ (x >> 27)) * 0x94d0_49bb_1331_11ebUL;
            return x ^ (x >> 31);
        }
    }

    /// <summary>
    /// Computes a deterministic 128-bit digest of a trimmed Antigravity message_id for fork deduplication.
    /// </summary>
    internal static (ulong Hi, ulong Lo)? HashMessageId(string? messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId))
            return null;

        var trimmed = messageId.AsSpan().Trim();
        if (trimmed.IsEmpty)
            return null;

        int byteCount = Encoding.UTF8.GetByteCount(trimmed);
        byte[]? rented = null;
        Span<byte> buf = byteCount <= 256
            ? stackalloc byte[256]
            : (rented = new byte[byteCount]);
        int written = Encoding.UTF8.GetBytes(trimmed, buf);
        return HashTrimmedUtf8Bytes(buf[..written]);
    }

    private static bool TryHashMessageIdUtf8(ReadOnlySpan<byte> utf8Bytes, out (ulong Hi, ulong Lo) hash)
    {
        if (utf8Bytes.IsEmpty)
        {
            hash = default;
            return false;
        }

        // Fast ASCII path avoids allocating a string for normal message IDs
        bool isAscii = true;
        for (int i = 0; i < utf8Bytes.Length; i++)
        {
            if (utf8Bytes[i] >= 0x80)
            {
                isAscii = false;
                break;
            }
        }

        if (!isAscii)
        {
            var decoded = Encoding.UTF8.GetString(utf8Bytes);
            if (HashMessageId(decoded) is { } h)
            {
                hash = h;
                return true;
            }

            hash = default;
            return false;
        }

        int start = 0;
        int end = utf8Bytes.Length;
        while (start < end && utf8Bytes[start] <= 0x20)
            start++;
        while (end > start && utf8Bytes[end - 1] <= 0x20)
            end--;

        if (start >= end)
        {
            hash = default;
            return false;
        }

        hash = HashTrimmedUtf8Bytes(utf8Bytes[start..end]);
        return true;
    }

    private static (ulong Hi, ulong Lo) HashTrimmedUtf8Bytes(ReadOnlySpan<byte> bytes)
    {
        unchecked
        {
            ulong len = (ulong)bytes.Length;
            ulong h1 = 0xcbf2_9ce4_8422_2325UL ^ len;
            ulong h2 = 0x517c_c1b7_2722_0a95UL ^ (len * 0x9e37_79b9_7f4a_7c15UL);
            for (int idx = 0; idx < bytes.Length; idx++)
            {
                ulong b = bytes[idx];
                h1 ^= b;
                h1 *= 0x0000_0100_0000_01b3UL;
                h2 += b * ((ulong)idx + 1UL);
                h2 = BitOperations.RotateLeft(h2, 13) * 0x9e37_79b9_7f4a_7c15UL;
            }

            return (SplitMix64(h1), SplitMix64(h2));
        }
    }

    private static int ComputeAncestryDepth(
        string id,
        Dictionary<string, string> ancestryParentById,
        int summaryDepth)
    {
        int chainDepth = 0;
        string current = id;
        HashSet<string>? visited = null;
        while (chainDepth < 32 && ancestryParentById.TryGetValue(current, out var parent))
        {
            if (string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                break;
            visited ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase) { current };
            if (!visited.Add(parent))
                break;
            chainDepth++;
            current = parent;
        }

        return Math.Max(chainDepth, summaryDepth);
    }

    private static List<GenerationTurnBucket> BuildDeduplicatedBuckets(
        TokenUsageCachedDbRecord parsedDb,
        HashSet<(ulong Hi, ulong Lo)> seenMessageHashes)
    {
        var bucketMap = new Dictionary<(long MinuteMs, string ModelKey), GenerationTurnBucket>(
            parsedDb.Buckets.Count + parsedDb.ExactTurns.Count);

        foreach (var existing in parsedDb.Buckets)
        {
            long minuteKey = existing.TimestampMs > 0 ? (existing.TimestampMs / 60_000L) * 60_000L : 0;
            MergeBucket(bucketMap, (minuteKey, existing.ModelKey), existing);
        }

        foreach (var turn in parsedDb.ExactTurns)
        {
            if (!seenMessageHashes.Add((turn.MsgHashHi, turn.MsgHashLo)))
                continue;

            long minuteKey = turn.TimestampMs > 0 ? (turn.TimestampMs / 60_000L) * 60_000L : 0;
            bool hasTiming = turn.StreamDurationMs > 0;
            MergeBucket(
                bucketMap,
                (minuteKey, turn.ModelKey),
                new GenerationTurnBucket(
                    TimestampMs: turn.TimestampMs,
                    ModelKey: turn.ModelKey,
                    ModelDisplayName: turn.ModelDisplayName,
                    ProviderName: turn.ProviderName,
                    CallCount: 1,
                    InputTokens: turn.InputTokens,
                    ThinkingTokens: turn.ThinkingTokens,
                    OutputTokens: turn.OutputTokens,
                    CacheReadTokens: turn.CacheReadTokens,
                    CacheWriteTokens: turn.CacheWriteTokens,
                    TtftMs: hasTiming ? turn.TtftMs : 0,
                    StreamDurationMs: hasTiming ? turn.StreamDurationMs : 0,
                    TimedCallCount: hasTiming ? 1 : 0,
                    TimedGeneratedTokens: hasTiming ? turn.OutputTokens + turn.ThinkingTokens : 0));
        }

        return bucketMap.Values
            .OrderBy(b => b.TimestampMs)
            .ThenBy(b => b.ModelKey, StringComparer.Ordinal)
            .ToList();
    }

    private static void MergeBucket(
        Dictionary<(long MinuteMs, string ModelKey), GenerationTurnBucket> bucketMap,
        (long MinuteMs, string ModelKey) key,
        in GenerationTurnBucket add)
    {
        if (!bucketMap.TryGetValue(key, out var cur))
        {
            bucketMap[key] = add;
            return;
        }

        long mergedTs = cur.TimestampMs > 0
            ? (add.TimestampMs > 0 ? Math.Min(cur.TimestampMs, add.TimestampMs) : cur.TimestampMs)
            : add.TimestampMs;

        bucketMap[key] = cur with
        {
            TimestampMs = mergedTs,
            CallCount = cur.CallCount + add.CallCount,
            InputTokens = cur.InputTokens + add.InputTokens,
            ThinkingTokens = cur.ThinkingTokens + add.ThinkingTokens,
            OutputTokens = cur.OutputTokens + add.OutputTokens,
            CacheReadTokens = cur.CacheReadTokens + add.CacheReadTokens,
            CacheWriteTokens = cur.CacheWriteTokens + add.CacheWriteTokens,
            TtftMs = cur.TtftMs + add.TtftMs,
            StreamDurationMs = cur.StreamDurationMs + add.StreamDurationMs,
            TimedCallCount = cur.TimedCallCount + add.TimedCallCount,
            TimedGeneratedTokens = cur.TimedGeneratedTokens + add.TimedGeneratedTokens,
        };
    }

    private static void ParseKeyValuePair(ReadOnlySpan<byte> span, out string key, out string value)
    {
        key = string.Empty;
        value = string.Empty;
        var r = new ProtobufReader(span);
        while (r.TryReadTag(out int f, out int wt))
        {
            if (f == 1 && wt == ProtobufReader.WireLengthDelimited && r.TryReadString(out var k))
                key = k;
            else if (f == 2 && wt == ProtobufReader.WireLengthDelimited && r.TryReadString(out var v))
                value = v;
            else if (!r.TrySkip(wt))
                break;
        }
    }

    private static long ResolveGenerationTimestamp(
        ParsedGenCall gen,
        Dictionary<int, long> stepTimestamps,
        long fallbackTsMs)
    {
        if (stepTimestamps.Count > 0)
        {
            if (gen.FirstStepIndex >= 0 && stepTimestamps.TryGetValue(gen.FirstStepIndex, out var ts1))
                return ts1;

            int candidate = gen.LastStepIndex >= 0 ? gen.LastStepIndex + 1 : gen.FirstStepIndex;
            if (candidate >= 0)
            {
                for (int offset = 0; offset <= 8; offset++)
                {
                    if (stepTimestamps.TryGetValue(candidate + offset, out var tsFwd))
                        return tsFwd;
                }

                if (gen.LastStepIndex >= 0 && stepTimestamps.TryGetValue(gen.LastStepIndex, out var tsPrev))
                    return tsPrev;
            }
        }

        return fallbackTsMs;
    }

    public static string ResolveModelDisplayName(
        string? rawDisplayName,
        long modelEnum,
        string? modelSlug,
        string? placeholderEnum = null)
    {
        if (!string.IsNullOrWhiteSpace(rawDisplayName))
            return rawDisplayName.Trim();

        // Known Antigravity model_enum values (covers records where field 21 was omitted)
        switch (modelEnum)
        {
            case 1525: return "Gemini 4 Hydrogen (High)";
            case 1526: return "Gemini 4 Hydrogen (Medium)";
            case 1532: return "Gemini 4 Neon (High)";
            case 1533: return "Gemini 4 Neon (Medium)";
            case 1437: return "Gemini 4 Carbon (Medium)";
            case 1418: return "Gemini 4 Argon (Medium)";
            case 1320: return "Gemini 3.8 Flash (Low)";
        }

        if (!string.IsNullOrWhiteSpace(modelSlug))
            return HumanizeSlug(modelSlug!);

        if (!string.IsNullOrWhiteSpace(placeholderEnum))
        {
            const string prefix = "MODEL_PLACEHOLDER_";
            var trimmed = placeholderEnum!.Trim();
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return "Model " + trimmed[prefix.Length..];
            return trimmed;
        }

        return modelEnum > 0 ? $"Model M{modelEnum}" : "Unknown";
    }

    private static string ResolveModelKey(string displayName, long modelEnum, string? modelSlug)
    {
        if (!string.IsNullOrWhiteSpace(displayName) && !string.Equals(displayName, "Unknown", StringComparison.OrdinalIgnoreCase))
            return displayName;
        if (modelEnum > 0)
            return modelEnum.ToString(CultureInfo.InvariantCulture);
        return !string.IsNullOrWhiteSpace(modelSlug) ? modelSlug!.Trim().ToLowerInvariant() : "unknown";
    }

    public static string ResolveProviderName(long providerId, string? slug, string? displayName)
    {
        var probe = $"{slug} {displayName}".ToLowerInvariant();
        if (probe.Contains("claude") || probe.Contains("anthropic"))
            return "Anthropic Claude";
        if (probe.Contains("gpt")
            || probe.Contains("openai")
            || probe.Contains("astra")
            || probe.Contains("o1")
            || probe.Contains("o3"))
            return "OpenAI";
        if (providerId == 24 || probe.Contains("gemini"))
            return "Google Gemini";
        return "Other";
    }

    private static string HumanizeSlug(string slug)
    {
        var parts = slug.Trim().Split(new[] { '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            if (p.Equals("gpt", StringComparison.OrdinalIgnoreCase))
                parts[i] = "GPT";
            else if (p.Length > 0)
                parts[i] = char.ToUpperInvariant(p[0]) + p[1..];
        }

        return string.Join(' ', parts);
    }

    internal static (string FullPath, string Name) NormalizeWorkspace(string? rawUriOrPath)
    {
        if (string.IsNullOrWhiteSpace(rawUriOrPath))
            return (string.Empty, "(без папки)");

        var s = rawUriOrPath.Trim();
        if (s.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
            s = s["file:///".Length..];
        else if (s.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            s = s["file://".Length..];

        try
        {
            s = Uri.UnescapeDataString(s);
        }
        catch { }

        if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            s = @"\\" + s[@"\\?\UNC\".Length..];
        else if (s.StartsWith(@"\\?\", StringComparison.Ordinal))
            s = s[@"\\?\".Length..];

        if (s.StartsWith("/mnt/", StringComparison.OrdinalIgnoreCase)
            && s.Length >= 6
            && char.IsAsciiLetter(s[5])
            && (s.Length == 6 || s[6] == '/'))
        {
            s = $"{char.ToUpperInvariant(s[5])}:{s[6..]}";
        }

        s = s.Replace('/', '\\').TrimEnd('\\');
        if (s.Length >= 2 && char.IsLetter(s[0]) && s[1] == ':')
            s = char.ToUpperInvariant(s[0]) + s[1..];

        if (string.IsNullOrWhiteSpace(s))
            return (string.Empty, "(без папки)");

        var leaf = Path.GetFileName(s);
        if (string.IsNullOrWhiteSpace(leaf))
            leaf = s;

        return (s, leaf);
    }

    private static string ExtractFirstWorkspaceUri(string rawWorkspaceUris)
    {
        if (string.IsNullOrWhiteSpace(rawWorkspaceUris))
            return string.Empty;

        var trimmed = rawWorkspaceUris.Trim();
        if (trimmed.StartsWith('['))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        if (el.ValueKind == JsonValueKind.String)
                        {
                            var v = el.GetString();
                            if (!string.IsNullOrWhiteSpace(v))
                                return v.Trim();
                        }
                    }
                }
            }
            catch { }
        }

        return trimmed.Trim('"', '[', ']');
    }

    internal static string ResolveTitle(string conversationId, string? title, string? preview, string? agentName)
    {
        if (!string.IsNullOrWhiteSpace(title))
        {
            var sanitized = SanitizeSingleLineTitle(title!, maxLength: 96, stripContextPrefix: false);
            if (!string.IsNullOrEmpty(sanitized))
                return sanitized;
        }

        if (!string.IsNullOrWhiteSpace(preview))
        {
            var p = preview!.Trim();
            if (!p.StartsWith("You did not call any tools", StringComparison.OrdinalIgnoreCase)
                && !p.StartsWith("This is a system-generated message", StringComparison.OrdinalIgnoreCase))
            {
                var sanitized = SanitizeSingleLineTitle(p, maxLength: 68, stripContextPrefix: true);
                if (!string.IsNullOrEmpty(sanitized))
                    return sanitized;
            }
        }

        var shortId = ShortConversationId(conversationId);
        if (!string.IsNullOrWhiteSpace(agentName))
            return $"{agentName} #{shortId}";

        return $"#{shortId}";
    }

    private static string SanitizeSingleLineTitle(string raw, int maxLength, bool stripContextPrefix)
    {
        var firstLine = raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0);
        if (string.IsNullOrWhiteSpace(firstLine))
            return string.Empty;

        if (stripContextPrefix && firstLine.StartsWith("Контекст:", StringComparison.OrdinalIgnoreCase))
            firstLine = firstLine["Контекст:".Length..].Trim();

        var collapsed = string.Join(' ', firstLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (string.IsNullOrEmpty(collapsed))
            return string.Empty;

        return collapsed.Length > maxLength
            ? collapsed[..Math.Max(1, maxLength - 3)].TrimEnd() + "…"
            : collapsed;
    }

    public static string ShortConversationId(string conversationId)
    {
        if (string.IsNullOrWhiteSpace(conversationId))
            return "unknown";
        var idx = conversationId.IndexOf('-');
        if (idx >= 6)
            return conversationId[..idx];
        return conversationId.Length > 8 ? conversationId[..8] : conversationId;
    }

    private static long ParseSummaryDateTimeMs(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return 0;
        var s = raw.Trim();
        if (s.StartsWith("0001-01-01", StringComparison.Ordinal))
            return 0;

        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
        {
            if (dto.Year <= 1970)
                return 0;
            return dto.ToUnixTimeMilliseconds();
        }

        return 0;
    }

    private static ConversationDirSnapshot ScanConversationDirectory(string rootDir, bool includePb)
    {
        var convDir = Path.Combine(rootDir, "conversations");
        if (!Directory.Exists(convDir))
            return ConversationDirSnapshot.Empty;

        var rawDbs = new Dictionary<string, (string Path, long Size, long MtimeMs)>(StringComparer.OrdinalIgnoreCase);
        var rawWals = new Dictionary<string, (long Size, long MtimeMs)>(StringComparer.OrdinalIgnoreCase);
        var pbFiles = includePb
            ? new Dictionary<string, (string Path, long MtimeMs)>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, (string Path, long MtimeMs)>(0);

        try
        {
            foreach (var fi in new DirectoryInfo(convDir).EnumerateFiles())
            {
                var name = fi.Name;
                if (name.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
                {
                    var id = name[..^3];
                    if (string.IsNullOrWhiteSpace(id))
                        continue;
                    try
                    {
                        long size = fi.Length;
                        long mtimeMs = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds();
                        rawDbs[id] = (fi.FullName, size, mtimeMs);
                    }
                    catch { }
                }
                else if (name.EndsWith(".db-wal", StringComparison.OrdinalIgnoreCase))
                {
                    var id = name[..^".db-wal".Length];
                    if (string.IsNullOrWhiteSpace(id))
                        continue;
                    try
                    {
                        long size = fi.Length;
                        long mtimeMs = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds();
                        rawWals[id] = (size, mtimeMs);
                    }
                    catch { }
                }
                else if (includePb && name.EndsWith(".pb", StringComparison.OrdinalIgnoreCase))
                {
                    var id = name[..^3];
                    if (string.IsNullOrWhiteSpace(id))
                        continue;
                    try
                    {
                        long mtimeMs = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds();
                        pbFiles[id] = (fi.FullName, mtimeMs);
                    }
                    catch { }
                }
            }
        }
        catch { }

        var dbFiles = new Dictionary<string, ScannedDbFile>(rawDbs.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in rawDbs)
        {
            bool hasWal = rawWals.TryGetValue(kv.Key, out var wal);
            var fp = new TokenUsageDbFingerprint(
                DbSize: kv.Value.Size,
                DbMtimeMs: kv.Value.MtimeMs,
                WalSize: hasWal ? wal.Size : 0,
                WalMtimeMs: hasWal ? wal.MtimeMs : 0);
            dbFiles[kv.Key] = new ScannedDbFile(kv.Value.Path, fp, hasWal, rootDir);
        }

        return new ConversationDirSnapshot(dbFiles, pbFiles);
    }

    private static TokenUsageDbFingerprint CaptureFingerprint(string dbPath)
    {
        long dbSize = 0, dbMtime = 0, walSize = 0, walMtime = 0;
        try
        {
            var fi = new FileInfo(dbPath);
            if (fi.Exists)
            {
                dbSize = fi.Length;
                dbMtime = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds();
            }

            var walFi = new FileInfo(dbPath + "-wal");
            if (walFi.Exists)
            {
                walSize = walFi.Length;
                walMtime = new DateTimeOffset(walFi.LastWriteTimeUtc).ToUnixTimeMilliseconds();
            }
        }
        catch { }

        return new TokenUsageDbFingerprint(dbSize, dbMtime, walSize, walMtime);
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private TokenUsageCacheDocument LoadCache()
    {
        if (memoryCache is not null)
            return memoryCache;

        var path = ResolveCachePath();
        if (!string.IsNullOrEmpty(path) && File.Exists(path))
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 65536);
                var doc = JsonSerializer.Deserialize(fs, CacheJsonContext.TokenUsageCacheDocument);
                if (doc is not null && doc.SchemaVersion == CurrentCacheSchemaVersion && doc.Entries is not null)
                {
                    memoryCache = new TokenUsageCacheDocument
                    {
                        SchemaVersion = CurrentCacheSchemaVersion,
                        Entries = new Dictionary<string, TokenUsageCachedDbRecord>(doc.Entries, StringComparer.OrdinalIgnoreCase),
                    };
                    return memoryCache;
                }
            }
            catch { }
        }

        memoryCache = new TokenUsageCacheDocument();
        return memoryCache;
    }

    private void SaveCache(TokenUsageCacheDocument doc)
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
                JsonSerializer.Serialize(fs, doc, CacheJsonContext.TokenUsageCacheDocument);
            }
            File.Move(tmpPath, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmpPath); } catch { }
        }
    }

    private string ResolveCachePath() =>
        cacheFilePath ?? Path.Combine(AppContext.BaseDirectory, "token-usage-cache.json");

    private readonly record struct ScannedDbFile(
        string Path,
        TokenUsageDbFingerprint Fingerprint,
        bool HasWal,
        string RootDir);

    private sealed class ConversationDirSnapshot
    {
        public static readonly ConversationDirSnapshot Empty = new(
            new Dictionary<string, ScannedDbFile>(0),
            new Dictionary<string, (string Path, long MtimeMs)>(0));

        public Dictionary<string, ScannedDbFile> DbFiles { get; }
        public Dictionary<string, (string Path, long MtimeMs)> PbFiles { get; }

        public ConversationDirSnapshot(
            Dictionary<string, ScannedDbFile> dbFiles,
            Dictionary<string, (string Path, long MtimeMs)> pbFiles)
        {
            DbFiles = dbFiles;
            PbFiles = pbFiles;
        }
    }

    private readonly record struct ParseMissItem(
        int SlotIndex,
        string Id,
        ScannedDbFile File);

    private struct SessionBuildSlot
    {
        public string Id;
        public MergedSummary? Summary;
        public string? DbPath;
        public string? SourceRootDir;
        public bool IsCliDb;
        public bool IsT3Db;
        public long FileMtimeMs;
        public TokenUsageCachedDbRecord? ParsedDb;
    }

    private sealed class MergedSummary
    {
        public string Title { get; set; } = string.Empty;
        public string Preview { get; set; } = string.Empty;
        public int StepCount { get; set; }
        public long LastModifiedMs { get; set; }
        public string WorkspaceUri { get; set; } = string.Empty;
        public bool IsCliSource { get; set; }
        public string AgentName { get; set; } = string.Empty;
        public string ParentConversationId { get; set; } = string.Empty;
        public int NestingDepth { get; set; }
        public string GroupId { get; set; } = string.Empty;
    }

    private readonly record struct DedupOrderItem(
        int Depth,
        int HasParent,
        long CreatedMs,
        long ActivityHintMs,
        string Id,
        int SlotIndex);

    private sealed class DedupOrderItemComparer : IComparer<DedupOrderItem>
    {
        public static readonly DedupOrderItemComparer Instance = new();

        public int Compare(DedupOrderItem x, DedupOrderItem y)
        {
            int c = x.Depth.CompareTo(y.Depth);
            if (c != 0) return c;
            c = x.HasParent.CompareTo(y.HasParent);
            if (c != 0) return c;
            c = x.CreatedMs.CompareTo(y.CreatedMs);
            if (c != 0) return c;
            c = x.ActivityHintMs.CompareTo(y.ActivityHintMs);
            if (c != 0) return c;
            return StringComparer.OrdinalIgnoreCase.Compare(x.Id, y.Id);
        }
    }

    private struct RawUsage
    {
        public long ModelEnum;
        public long InputTokens;
        public long CombinedOutputTokens;
        public long CacheWriteTokens;
        public long CacheReadTokens;
        public long ProviderId;
        public long PureOutputTokens;
        public long ThinkingTokens;
        public bool HasMessageId;
        public ulong MsgHashHi;
        public ulong MsgHashLo;
    }

    internal readonly record struct ParsedGenCall(
        int FirstStepIndex,
        int LastStepIndex,
        string ModelKey,
        string ModelDisplayName,
        string ProviderName,
        long InputTokens,
        long ThinkingTokens,
        long OutputTokens,
        long CacheReadTokens,
        long CacheWriteTokens,
        string TrajectorySource,
        string RootCascadeId,
        long TtftMs = 0,
        long StreamDurationMs = 0,
        bool HasMessageId = false,
        ulong MsgHashHi = 0,
        ulong MsgHashLo = 0);
}

internal readonly record struct TokenUsageDbFingerprint(
    long DbSize,
    long DbMtimeMs,
    long WalSize,
    long WalMtimeMs);

internal sealed record TokenUsageCachedExactTurn(
    long TimestampMs,
    string ModelKey,
    string ModelDisplayName,
    string ProviderName,
    ulong MsgHashHi,
    ulong MsgHashLo,
    long InputTokens,
    long ThinkingTokens,
    long OutputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long TtftMs = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long StreamDurationMs = 0);

internal sealed class TokenUsageCachedDbRecord
{
    public TokenUsageDbFingerprint Fingerprint { get; set; }
    public int DbSourceCode { get; set; }
    public int StepCount { get; set; }
    public long CreatedAtMs { get; set; }
    public long MaxStepTsMs { get; set; }
    public string? WorkspaceUri { get; set; }
    public string? RootCascadeId { get; set; }
    public string? TrajectorySource { get; set; }
    public List<GenerationTurnBucket> Buckets { get; set; } = new();
    public List<TokenUsageCachedExactTurn> ExactTurns { get; set; } = new();
}

internal sealed class TokenUsageCacheDocument
{
    public int SchemaVersion { get; set; } = TokenUsageScanner.CurrentCacheSchemaVersion;
    public Dictionary<string, TokenUsageCachedDbRecord> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(TokenUsageCacheDocument))]
internal sealed partial class TokenUsageCacheJsonContext : JsonSerializerContext;
