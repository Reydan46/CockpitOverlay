using System;
using System.Collections.Generic;
using System.Linq;

namespace CockpitOverlay.Core;

/// <summary>
/// Abstraction for a local token-usage provider (Antigravity, Codex, Claude, Pi).
/// </summary>
public interface ITokenUsageProvider
{
    TokenProviderDescriptor Descriptor { get; }
    TokenScanReport Scan(bool forceRescan);
    void ReleaseMemoryCache();
}

/// <summary>
/// Antigravity provider backed by <see cref="TokenUsageScanner"/> across IDE, CLI and T3 ACP stores.
/// </summary>
public sealed class AntigravityTokenUsageProvider : ITokenUsageProvider
{
    private readonly TokenUsageScanner scanner;
    private readonly Func<string?> getCustomIdeDir;
    private readonly Func<string?> getCustomCliDir;
    private readonly Func<IReadOnlyList<string>?>? getCustomT3Dirs;

    public AntigravityTokenUsageProvider(
        TokenUsageScanner scanner,
        Func<string?> getCustomIdeDir,
        Func<string?> getCustomCliDir,
        Func<IReadOnlyList<string>?>? getCustomT3Dirs = null)
    {
        this.scanner = scanner;
        this.getCustomIdeDir = getCustomIdeDir;
        this.getCustomCliDir = getCustomCliDir;
        this.getCustomT3Dirs = getCustomT3Dirs;
    }

    public TokenProviderDescriptor Descriptor { get; } =
        TokenUsageProviderCatalog.GetDescriptor(TokenProviderKind.Antigravity);

    public TokenScanReport Scan(bool forceRescan) =>
        scanner.Scan(getCustomIdeDir(), getCustomCliDir(), forceRescan, getCustomT3Dirs?.Invoke());

    public void ReleaseMemoryCache() =>
        scanner.ReleaseMemoryCache();
}

/// <summary>
/// Codex provider backed by <see cref="CodexTokenUsageScanner"/> across ~/.codex SQLite and rollout JSONL stores.
/// </summary>
public sealed class CodexTokenUsageProvider : ITokenUsageProvider
{
    private readonly CodexTokenUsageScanner scanner;
    private readonly Func<string?> getCustomCodexDir;

    public CodexTokenUsageProvider(
        CodexTokenUsageScanner scanner,
        Func<string?>? getCustomCodexDir = null)
    {
        this.scanner = scanner;
        this.getCustomCodexDir = getCustomCodexDir ?? (() => null);
    }

    public TokenProviderDescriptor Descriptor { get; } =
        TokenUsageProviderCatalog.GetDescriptor(TokenProviderKind.Codex);

    public TokenScanReport Scan(bool forceRescan) =>
        scanner.Scan(getCustomCodexDir(), forceRescan);

    public void ReleaseMemoryCache() =>
        scanner.ReleaseMemoryCache();
}

/// <summary>
/// Claude Code provider backed by <see cref="ClaudeTokenUsageScanner"/> across ~/.claude/projects transcripts.
/// </summary>
public sealed class ClaudeTokenUsageProvider : ITokenUsageProvider
{
    private readonly ClaudeTokenUsageScanner scanner;
    private readonly Func<string?> getCustomClaudeDir;

    public ClaudeTokenUsageProvider(
        ClaudeTokenUsageScanner scanner,
        Func<string?>? getCustomClaudeDir = null)
    {
        this.scanner = scanner;
        this.getCustomClaudeDir = getCustomClaudeDir ?? (() => null);
    }

    public TokenProviderDescriptor Descriptor { get; } =
        TokenUsageProviderCatalog.GetDescriptor(TokenProviderKind.Claude);

    public TokenScanReport Scan(bool forceRescan) =>
        scanner.Scan(getCustomClaudeDir(), forceRescan);

    public void ReleaseMemoryCache() =>
        scanner.ReleaseMemoryCache();
}

/// <summary>
/// Pi coding agent provider backed by <see cref="PiTokenUsageScanner"/> across ~/.pi/agent/sessions transcripts.
/// </summary>
public sealed class PiTokenUsageProvider : ITokenUsageProvider
{
    private readonly PiTokenUsageScanner scanner;
    private readonly Func<string?> getCustomPiDir;

    public PiTokenUsageProvider(
        PiTokenUsageScanner scanner,
        Func<string?>? getCustomPiDir = null)
    {
        this.scanner = scanner;
        this.getCustomPiDir = getCustomPiDir ?? (() => null);
    }

    public TokenProviderDescriptor Descriptor { get; } =
        TokenUsageProviderCatalog.GetDescriptor(TokenProviderKind.Pi);

    public TokenScanReport Scan(bool forceRescan) =>
        scanner.Scan(getCustomPiDir(), forceRescan);

    public void ReleaseMemoryCache() =>
        scanner.ReleaseMemoryCache();
}

/// <summary>
/// Placeholder provider descriptor for disabled/unimplemented providers in tests or future integrations.
/// </summary>
public sealed class PlannedTokenUsageProvider : ITokenUsageProvider
{
    public PlannedTokenUsageProvider(TokenProviderDescriptor descriptor)
    {
        Descriptor = descriptor with { Availability = TokenProviderAvailability.ComingSoon };
    }

    public TokenProviderDescriptor Descriptor { get; }

    public TokenScanReport Scan(bool forceRescan) => new(
        IdeDataDir: string.Empty,
        CliDataDir: string.Empty,
        IdeDirExists: false,
        CliDirExists: false,
        DbFilesChecked: 0,
        CacheHits: 0,
        CacheMisses: 0,
        DurationMs: 0,
        SyncedAt: DateTimeOffset.Now,
        Sessions: Array.Empty<SessionUsageEntry>(),
        T3DataDirs: Array.Empty<string>(),
        T3DirExists: false);

    public void ReleaseMemoryCache()
    {
    }
}

public static class TokenUsageProviderCatalog
{
    private static readonly TokenProviderDescriptor AntigravityDescriptor = new(
        Kind: TokenProviderKind.Antigravity,
        Id: "antigravity",
        DisplayName: "Antigravity",
        AccentHex: "#6E8BFF",
        Availability: TokenProviderAvailability.Ready,
        SummaryDescription: "Локальные SQLite-базы VS Code / IDE, CLI (agy) и T3 Code (ACP)",
        ExpectedDataSourceHint: "~/.gemini/antigravity",
        Capabilities: new TokenProviderCapabilities(
            SupportsCacheMetrics: true,
            SupportsThinkingTokens: true,
            SupportsSpeedMetrics: true,
            SupportsSubagentGrouping: true,
            SupportsSurfaces: true));

    private static readonly TokenProviderDescriptor CodexDescriptor = new(
        Kind: TokenProviderKind.Codex,
        Id: "codex",
        DisplayName: "Codex",
        AccentHex: "#34D399",
        Availability: TokenProviderAvailability.Ready,
        SummaryDescription: "Локальные сессии Codex (~/.codex/state_*.sqlite и sessions/*.jsonl)",
        ExpectedDataSourceHint: "~/.codex/sessions",
        Capabilities: new TokenProviderCapabilities(
            SupportsCacheMetrics: true,
            SupportsThinkingTokens: true,
            SupportsSpeedMetrics: false,
            SupportsSubagentGrouping: true,
            SupportsSurfaces: true));

    private static readonly TokenProviderDescriptor ClaudeDescriptor = new(
        Kind: TokenProviderKind.Claude,
        Id: "claude",
        DisplayName: "Claude",
        AccentHex: "#E08B5A",
        Availability: TokenProviderAvailability.Ready,
        SummaryDescription: "Локальные транскрипты Claude Code (~/.claude/projects/**/*.jsonl)",
        ExpectedDataSourceHint: "~/.claude/projects",
        Capabilities: new TokenProviderCapabilities(
            SupportsCacheMetrics: true,
            SupportsThinkingTokens: true,
            SupportsSpeedMetrics: false,
            SupportsSubagentGrouping: true,
            SupportsSurfaces: true));

    private static readonly TokenProviderDescriptor PiDescriptor = new(
        Kind: TokenProviderKind.Pi,
        Id: "pi",
        DisplayName: "Pi",
        AccentHex: "#C084FC",
        Availability: TokenProviderAvailability.Ready,
        SummaryDescription: "Локальные сессии Pi (~/.pi/agent/sessions/**/*.jsonl)",
        ExpectedDataSourceHint: "~/.pi/agent/sessions",
        Capabilities: new TokenProviderCapabilities(
            SupportsCacheMetrics: true,
            SupportsThinkingTokens: true,
            SupportsSpeedMetrics: true,
            SupportsSubagentGrouping: false,
            SupportsSurfaces: true));

    public static TokenProviderDescriptor GetDescriptor(TokenProviderKind kind) => kind switch
    {
        TokenProviderKind.Codex => CodexDescriptor,
        TokenProviderKind.Claude => ClaudeDescriptor,
        TokenProviderKind.Pi => PiDescriptor,
        _ => AntigravityDescriptor,
    };

    public static IReadOnlyList<ITokenUsageProvider> CreateDefaultProviders(
        TokenUsageScanner antigravityScanner,
        Func<string?> getCustomIdeDir,
        Func<string?> getCustomCliDir,
        CodexTokenUsageScanner? codexScanner = null,
        Func<string?>? getCustomCodexDir = null,
        ClaudeTokenUsageScanner? claudeScanner = null,
        Func<string?>? getCustomClaudeDir = null,
        PiTokenUsageScanner? piScanner = null,
        Func<string?>? getCustomPiDir = null,
        bool? includePi = null)
    {
        var list = new List<ITokenUsageProvider>(4)
        {
            new AntigravityTokenUsageProvider(antigravityScanner, getCustomIdeDir, getCustomCliDir),
            new CodexTokenUsageProvider(codexScanner ?? new CodexTokenUsageScanner(), getCustomCodexDir),
            new ClaudeTokenUsageProvider(claudeScanner ?? new ClaudeTokenUsageScanner(), getCustomClaudeDir),
        };

        bool shouldIncludePi = includePi ?? PiTokenUsageScanner.IsInstalled(getCustomPiDir?.Invoke());
        if (shouldIncludePi)
            list.Add(new PiTokenUsageProvider(piScanner ?? new PiTokenUsageScanner(), getCustomPiDir));

        return list;
    }

    public static int CountImplemented(IEnumerable<ITokenUsageProvider> providers) =>
        providers.Count(p => p.Descriptor.Availability == TokenProviderAvailability.Ready);
}
