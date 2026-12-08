using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using CockpitOverlay.Native;

namespace CockpitOverlay.Core;

public sealed record ActiveSessionContext(
    string ConversationId,
    string Title,
    string ModelDisplayName,
    string ProviderName,
    SessionSurfaceKind Surface,
    long ContextTokens,
    long MaxContextTokens,
    double FillPercent,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Lightweight watcher that tracks the context window fill of the latest active
/// top-level (non-subagent) Antigravity IDE or CLI session by reading only the
/// most recent gen_metadata entry from the newest SQLite conversation database.
/// </summary>
public sealed class ActiveSessionContextMonitor : IDisposable
{
    private const int DebounceMs = 350;
    private const int FallbackPollSeconds = 15;
    private const int MaxCandidatesToInspect = 15;

    private readonly Func<string?> getCustomIdeDir;
    private readonly Func<string?> getCustomCliDir;
    private readonly object syncLock = new();
    private readonly List<FileSystemWatcher> watchers = new();
    private Timer? debounceTimer;
    private Timer? pollTimer;
    private bool started;
    private bool disposed;

    public ActiveSessionContext? Current { get; private set; }
    public event Action<ActiveSessionContext?>? ContextChanged;

    public ActiveSessionContextMonitor(
        Func<string?> getCustomIdeDir,
        Func<string?> getCustomCliDir)
    {
        this.getCustomIdeDir = getCustomIdeDir;
        this.getCustomCliDir = getCustomCliDir;
    }

    public void Start()
    {
        lock (syncLock)
        {
            if (started || disposed)
                return;
            started = true;

            debounceTimer = new Timer(_ => RefreshNow(), null, Timeout.Infinite, Timeout.Infinite);
            pollTimer = new Timer(_ => RefreshNow(), null, TimeSpan.FromSeconds(FallbackPollSeconds), TimeSpan.FromSeconds(FallbackPollSeconds));
            SetupWatchers();
        }

        ThreadPool.QueueUserWorkItem(_ => RefreshNow());
    }

    public void RefreshNow()
    {
        if (disposed)
            return;

        ActiveSessionContext? next;
        try
        {
            next = ScanLatestActiveSession(getCustomIdeDir(), getCustomCliDir());
        }
        catch
        {
            return;
        }

        bool changed;
        lock (syncLock)
        {
            if (disposed)
                return;
            changed = !Equals(Current, next);
            Current = next;
        }

        if (changed)
            ContextChanged?.Invoke(next);
    }

    private void SetupWatchers()
    {
        var (ideDir, cliDir) = TokenUsageScanner.ResolveDataDirectories(getCustomIdeDir(), getCustomCliDir());
        TryAddWatcher(Path.Combine(ideDir, "conversations"));
        if (!string.Equals(ideDir, cliDir, StringComparison.OrdinalIgnoreCase))
            TryAddWatcher(Path.Combine(cliDir, "conversations"));

        foreach (var t3Dir in TokenUsageScanner.ResolveDistinctT3Directories(ideDir, cliDir))
            TryAddWatcher(Path.Combine(t3Dir, "conversations"));
    }

    private void TryAddWatcher(string conversationsDir)
    {
        if (!Directory.Exists(conversationsDir))
            return;

        try
        {
            var fsw = new FileSystemWatcher(conversationsDir)
            {
                Filter = "*.db*",
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = true,
            };
            fsw.Changed += OnConversationFileEvent;
            fsw.Created += OnConversationFileEvent;
            fsw.Renamed += OnConversationFileEvent;
            watchers.Add(fsw);
        }
        catch
        {
            // Fallback timer will still keep the context updated if watcher fails
        }
    }

    private void OnConversationFileEvent(object sender, FileSystemEventArgs e)
    {
        if (disposed)
            return;

        try
        {
            debounceTimer?.Change(DebounceMs, Timeout.Infinite);
        }
        catch
        {
        }
    }

    public static ActiveSessionContext? ScanLatestActiveSession(
        string? customIdeDir = null,
        string? customCliDir = null,
        IReadOnlyList<string>? customT3Dirs = null)
    {
        var (ideDir, cliDir) = TokenUsageScanner.ResolveDataDirectories(customIdeDir, customCliDir);
        var t3Dirs = TokenUsageScanner.ResolveDistinctT3Directories(ideDir, cliDir, customT3Dirs);
        var candidates = new List<DbCandidate>();

        CollectCandidates(ideDir, isCli: false, isT3: false, candidates);
        if (!string.Equals(ideDir, cliDir, StringComparison.OrdinalIgnoreCase))
            CollectCandidates(cliDir, isCli: true, isT3: false, candidates);
        foreach (var t3Dir in t3Dirs)
            CollectCandidates(t3Dir, isCli: false, isT3: true, candidates);

        if (candidates.Count == 0)
            return null;

        // Deduplicate by conversationId keeping the freshest file
        var bestById = new Dictionary<string, DbCandidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in candidates)
        {
            if (!bestById.TryGetValue(c.ConversationId, out var existing) || c.EffectiveMtimeUtc > existing.EffectiveMtimeUtc)
                bestById[c.ConversationId] = c;
        }

        var ordered = bestById.Values
            .OrderByDescending(c => c.EffectiveMtimeUtc)
            .Take(MaxCandidatesToInspect)
            .ToList();

        var summarySources = new List<(string DbPath, bool IsCli)>
        {
            (Path.Combine(ideDir, "conversation_summaries.db"), false),
        };
        if (!string.Equals(ideDir, cliDir, StringComparison.OrdinalIgnoreCase))
            summarySources.Add((Path.Combine(cliDir, "conversation_summaries.db"), true));
        foreach (var t3Dir in t3Dirs)
            summarySources.Add((Path.Combine(t3Dir, "conversation_summaries.db"), false));

        foreach (var cand in ordered)
        {
            var summary = ReadSingleSummary(summarySources, cand.ConversationId);
            if (summary is { IsSubagentOrSwarm: true })
                continue;

            var parsed = TryReadLatestContextFromDb(cand.DbPath, cand.ConversationId);
            if (parsed is null)
                continue;

            bool isT3 = cand.IsT3;
            bool isCli = cand.IsCli
                || (summary?.IsCli == true)
                || parsed.DbSourceCode == 17
                || parsed.TrajectorySource.Contains("CLI", StringComparison.OrdinalIgnoreCase);

            var surface = isT3
                ? SessionSurfaceKind.T3
                : isCli
                    ? SessionSurfaceKind.Cli
                    : SessionSurfaceKind.VsCode;
            var title = TokenUsageScanner.ResolveTitle(cand.ConversationId, summary?.Title, summary?.Preview, summary?.AgentName);
            long maxCtx = TokenPricing.GetContextWindowTokens(parsed.ModelDisplayName, parsed.ProviderName);
            double fillPct = maxCtx > 0
                ? Math.Clamp(parsed.ContextTokens * 100.0 / maxCtx, 0.0, 100.0)
                : 0.0;

            return new ActiveSessionContext(
                ConversationId: cand.ConversationId,
                Title: title,
                ModelDisplayName: parsed.ModelDisplayName,
                ProviderName: parsed.ProviderName,
                Surface: surface,
                ContextTokens: parsed.ContextTokens,
                MaxContextTokens: maxCtx,
                FillPercent: fillPct,
                UpdatedAt: new DateTimeOffset(cand.EffectiveMtimeUtc, TimeSpan.Zero));
        }

        return null;
    }

    private static void CollectCandidates(string rootDir, bool isCli, bool isT3, List<DbCandidate> target)
    {
        var convDir = Path.Combine(rootDir, "conversations");
        if (!Directory.Exists(convDir))
            return;

        try
        {
            foreach (var file in Directory.EnumerateFiles(convDir, "*.db"))
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (string.IsNullOrWhiteSpace(id))
                    continue;

                var mtime = SafeGetEffectiveMtimeUtc(file);
                if (mtime == DateTime.MinValue)
                    continue;

                target.Add(new DbCandidate(id, file, isCli, isT3, mtime));
            }
        }
        catch
        {
        }
    }

    private static DateTime SafeGetEffectiveMtimeUtc(string dbPath)
    {
        DateTime best = DateTime.MinValue;
        try
        {
            var fi = new FileInfo(dbPath);
            if (fi.Exists)
                best = fi.LastWriteTimeUtc;
        }
        catch { }

        try
        {
            var wal = new FileInfo(dbPath + "-wal");
            if (wal.Exists && wal.LastWriteTimeUtc > best)
                best = wal.LastWriteTimeUtc;
        }
        catch { }

        return best;
    }

    private static SummarySnippet? ReadSingleSummary(
        IReadOnlyList<(string DbPath, bool IsCli)> summarySources,
        string conversationId)
    {
        SummarySnippet? merged = null;
        foreach (var (dbPath, isCliDb) in summarySources)
        {
            var next = QuerySummaryDb(dbPath, isCliDb, conversationId);
            if (next is null)
                continue;

            if (merged is null)
            {
                merged = next;
            }
            else
            {
                merged = new SummarySnippet(
                    Title: !string.IsNullOrWhiteSpace(merged.Title) ? merged.Title : next.Title,
                    Preview: !string.IsNullOrWhiteSpace(merged.Preview) ? merged.Preview : next.Preview,
                    AgentName: !string.IsNullOrWhiteSpace(merged.AgentName) ? merged.AgentName : next.AgentName,
                    IsCli: merged.IsCli || next.IsCli,
                    IsSubagentOrSwarm: merged.IsSubagentOrSwarm || next.IsSubagentOrSwarm);
            }
        }

        return merged;
    }

    private static SummarySnippet? QuerySummaryDb(string dbPath, bool isCliDb, string conversationId)
    {
        if (!File.Exists(dbPath))
            return null;

        using var db = WinSqlite3.Database.TryOpenReadOnly(dbPath);
        if (db is null)
            return null;

        // Safe literal escaping for UUID/ID lookup (no user SQL)
        var escapedId = conversationId.Replace("'", "''");
        using var stmt = db.TryPrepare(
            $"SELECT title, preview, source, agent_name, parent_conversation_id, nesting_depth, group_id FROM conversation_summaries WHERE conversation_id = '{escapedId}' LIMIT 1");
        if (stmt is null || !stmt.Step())
            return null;

        var title = stmt.GetString(0).Trim();
        var preview = stmt.GetString(1).Trim();
        var source = stmt.GetString(2);
        var agentName = stmt.GetString(3).Trim();
        var parentId = stmt.GetString(4).Trim();
        long nesting = stmt.GetInt64(5);
        var groupId = stmt.GetString(6).Trim();

        bool isSub = !string.IsNullOrWhiteSpace(groupId)
            || nesting > 0
            || !string.IsNullOrWhiteSpace(parentId)
            || !string.IsNullOrWhiteSpace(agentName);
        bool isCli = isCliDb || source.Contains("CLI", StringComparison.OrdinalIgnoreCase);

        return new SummarySnippet(title, preview, agentName, isCli, isSub);
    }

    private static LatestGenResult? TryReadLatestContextFromDb(string dbPath, string conversationId)
    {
        using var db = WinSqlite3.Database.TryOpenReadOnly(dbPath);
        if (db is null)
            return null;

        int dbSourceCode = 0;
        using (var metaStmt = db.TryPrepare("SELECT source FROM trajectory_meta LIMIT 1"))
        {
            if (metaStmt is not null && metaStmt.Step())
                dbSourceCode = (int)metaStmt.GetInt64(0);
        }

        using var genStmt = db.TryPrepare("SELECT data FROM gen_metadata ORDER BY idx DESC LIMIT 5");
        if (genStmt is null)
            return null;

        while (genStmt.Step())
        {
            var blob = genStmt.GetBlobSpan(0);
            if (blob.Length == 0)
                continue;

            if (!TokenUsageScanner.TryParseGenMetadata(blob, out var gen))
                continue;

            if (!string.IsNullOrWhiteSpace(gen.RootCascadeId)
                && !string.Equals(gen.RootCascadeId, conversationId, StringComparison.OrdinalIgnoreCase))
            {
                // This DB belongs to a child subagent; skip entire conversation
                return null;
            }

            long ctx = gen.InputTokens + gen.CacheReadTokens + gen.CacheWriteTokens;
            if (ctx <= 0)
                continue;

            return new LatestGenResult(
                ContextTokens: ctx,
                ModelDisplayName: gen.ModelDisplayName,
                ProviderName: gen.ProviderName,
                TrajectorySource: gen.TrajectorySource,
                DbSourceCode: dbSourceCode);
        }

        return null;
    }

    public void Dispose()
    {
        lock (syncLock)
        {
            if (disposed)
                return;
            disposed = true;

            foreach (var fsw in watchers)
            {
                try
                {
                    fsw.EnableRaisingEvents = false;
                    fsw.Dispose();
                }
                catch { }
            }
            watchers.Clear();

            debounceTimer?.Dispose();
            debounceTimer = null;
            pollTimer?.Dispose();
            pollTimer = null;
        }
    }

    private sealed record DbCandidate(
        string ConversationId,
        string DbPath,
        bool IsCli,
        bool IsT3,
        DateTime EffectiveMtimeUtc);

    private sealed record SummarySnippet(
        string Title,
        string Preview,
        string AgentName,
        bool IsCli,
        bool IsSubagentOrSwarm);

    private sealed record LatestGenResult(
        long ContextTokens,
        string ModelDisplayName,
        string ProviderName,
        string TrajectorySource,
        int DbSourceCode);
}
