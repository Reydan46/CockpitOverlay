using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CockpitOverlay.Core;

/// <summary>
/// Coordinates WebSocket polling, event-driven refreshes, account switching, and OverlaySnapshot publication.
/// </summary>
public sealed class QuotaMonitorService : IDisposable
{
    private readonly CockpitWsClient client;
    private readonly Func<int> getPollIntervalSeconds;
    private readonly Func<string> getSwitchPlatform;
    private readonly SemaphoreSlim refreshGate = new(1, 1);
    private readonly SemaphoreSlim switchGate = new(1, 1);
    private readonly CancellationTokenSource cts = new();
    private readonly ConcurrentDictionary<string, AccountQuotaState> cache = new();

    private CancellationTokenSource? debounceCts;
    private readonly object debounceLock = new();
    private Task? pollTask;
    private volatile bool isRefreshing;
    private string? switchingAccountId;
    private string? lastErrorMessage;
    private bool preferCredentialsSwitchFallback;
    private OverlaySnapshot current = new(
        ConnectionState.Connecting,
        null,
        "Connecting to Cockpit Tools…",
        null,
        null,
        Array.Empty<AccountQuotaState>());

    public event Action<OverlaySnapshot>? SnapshotChanged;
    public event Action<bool>? RefreshingChanged;
    public event Action? SwitchingChanged;

    public OverlaySnapshot Current => current;
    public bool IsRefreshing => isRefreshing;
    public string? SwitchingAccountId => switchingAccountId;
    public string? LastErrorMessage => lastErrorMessage;

    public QuotaMonitorService(
        Func<string?> getOverrideDir,
        Func<int> getPollIntervalSeconds,
        Func<string>? getSwitchPlatform = null)
    {
        this.getPollIntervalSeconds = getPollIntervalSeconds;
        this.getSwitchPlatform = getSwitchPlatform ?? (() => CockpitProtocol.AntigravityIdePlatform);
        client = new CockpitWsClient(getOverrideDir);
        client.Connected += OnConnected;
        client.Disconnected += OnDisconnected;
        client.DataChanged += _ => ScheduleDebouncedRefresh();
        client.AccountSwitched += OnAccountSwitched;
    }

    public void Start()
    {
        client.Start();
        pollTask ??= Task.Run(RunPollLoopAsync);
    }

    public static bool ShouldFallbackToCredentialsSwitch(string platform, string? errorCode) =>
        string.Equals(platform, CockpitProtocol.AntigravityIdePlatform, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(errorCode, "APP_PATH_NOT_FOUND", StringComparison.OrdinalIgnoreCase);

    public async Task<(bool Ok, string? Error)> SwitchAccountAsync(
        string accountId,
        CancellationToken externalCt = default)
    {
        if (string.IsNullOrWhiteSpace(accountId))
            return (false, "Invalid account ID");

        if (!client.IsConnected)
            return (false, "Not connected to Cockpit Tools");

        if (!await switchGate.WaitAsync(0, externalCt).ConfigureAwait(false))
            return (false, "Account switch already in progress");

        switchingAccountId = accountId;
        lastErrorMessage = null;
        SwitchingChanged?.Invoke();

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, externalCt);
            var platform = getSwitchPlatform();
            if (string.IsNullOrWhiteSpace(platform))
                platform = CockpitProtocol.AntigravityIdePlatform;

            if (!string.Equals(platform, CockpitProtocol.AntigravityIdePlatform, StringComparison.OrdinalIgnoreCase))
                preferCredentialsSwitchFallback = false;

            var effectivePlatform = preferCredentialsSwitchFallback &&
                string.Equals(platform, CockpitProtocol.AntigravityIdePlatform, StringComparison.OrdinalIgnoreCase)
                    ? CockpitProtocol.AntigravityPlatform
                    : platform;

            var res = await client.SwitchAccountAsync(accountId, effectivePlatform, linked.Token).ConfigureAwait(false);
            if (!res.IsOk && ShouldFallbackToCredentialsSwitch(effectivePlatform, res.Error?.Code))
            {
                res = await client.SwitchAccountAsync(accountId, CockpitProtocol.AntigravityPlatform, linked.Token).ConfigureAwait(false);
                if (res.IsOk)
                    preferCredentialsSwitchFallback = true;
            }
            if (!res.IsOk)
            {
                if (res.Error?.Code == "unauthorized")
                    client.RequestReconnect();

                lastErrorMessage = res.Error?.Message ?? "Account switch failed";
                return (false, lastErrorMessage);
            }

            lastErrorMessage = null;
            await RefreshAsync(forceRefresh: false, linked.Token).ConfigureAwait(false);
            return (true, null);
        }
        catch (OperationCanceledException)
        {
            return (false, "Switch cancelled");
        }
        catch (Exception ex)
        {
            lastErrorMessage = ex.Message;
            return (false, lastErrorMessage);
        }
        finally
        {
            switchingAccountId = null;
            SwitchingChanged?.Invoke();
            switchGate.Release();
        }
    }

    public async Task RefreshAsync(bool forceRefresh, CancellationToken externalCt = default)
    {
        if (!client.IsConnected)
            return;

        if (!await refreshGate.WaitAsync(0, externalCt).ConfigureAwait(false))
        {
            if (!forceRefresh) return;
            await refreshGate.WaitAsync(externalCt).ConfigureAwait(false);
        }

        SetRefreshing(true);
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, externalCt);
            var ct = linked.Token;

            var accountsResp = await client.GetAccountsAsync(ct).ConfigureAwait(false);
            var accounts = accountsResp.Accounts;

            if (accounts.Count == 0)
            {
                cache.Clear();
                Publish(new OverlaySnapshot(
                    ConnectionState.Connected,
                    client.CurrentServer?.Version,
                    "No Antigravity accounts in Cockpit Tools",
                    DateTimeOffset.Now,
                    null,
                    Array.Empty<AccountQuotaState>()));
                return;
            }

            var activeIds = accounts.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var existingId in cache.Keys.ToList())
            {
                if (!activeIds.Contains(existingId))
                    cache.TryRemove(existingId, out _);
            }

            var currentAcc = accounts.FirstOrDefault(a => a.IsCurrent)
                ?? accounts.FirstOrDefault(a => a.Id == accountsResp.CurrentAccountId);

            if (currentAcc is not null)
            {
                var updated = await FetchAccountQuotaAsync(currentAcc, forceRefresh, ct).ConfigureAwait(false);
                if (updated is not null)
                {
                    cache[currentAcc.Id] = updated;
                    PublishFromCache(accounts, currentAcc.Id, DateTimeOffset.Now);
                }
            }

            var remaining = accounts.Where(a => currentAcc is null || a.Id != currentAcc.Id).ToList();
            if (remaining.Count > 0)
            {
                using var concurrency = new SemaphoreSlim(2, 2);
                var tasks = remaining.Select(async acc =>
                {
                    await concurrency.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        var state = await FetchAccountQuotaAsync(acc, forceRefresh, ct).ConfigureAwait(false);
                        if (state is not null)
                            cache[acc.Id] = state;
                    }
                    finally
                    {
                        concurrency.Release();
                    }
                });
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }

            lastErrorMessage = null;
            PublishFromCache(accounts, currentAcc?.Id, DateTimeOffset.Now);
        }
        catch (OperationCanceledException) { }
        catch (UnauthorizedAccessException ex)
        {
            Publish(current with
            {
                State = ConnectionState.Unauthorized,
                StatusMessage = ex.Message,
            });
            client.RequestReconnect();
        }
        catch (Exception ex)
        {
            if (client.IsConnected)
            {
                Publish(current with
                {
                    State = ConnectionState.Error,
                    StatusMessage = $"Poll error: {ex.Message}",
                });
            }
        }
        finally
        {
            SetRefreshing(false);
            refreshGate.Release();
        }
    }

    private async Task<AccountQuotaState?> FetchAccountQuotaAsync(
        AccountDescriptor acc,
        bool forceRefresh,
        CancellationToken ct)
    {
        try
        {
            var res = await client.GetQuotaAsync(acc.Id, forceRefresh, ct).ConfigureAwait(false);
            if (!res.IsOk)
            {
                if (res.Error?.Code == "unauthorized")
                {
                    Publish(current with
                    {
                        State = ConnectionState.Unauthorized,
                        StatusMessage = "Session expired — reconnecting…",
                    });
                    client.RequestReconnect();
                    return null;
                }

                if (res.Error?.Code == "version_mismatch")
                {
                    Publish(current with
                    {
                        State = ConnectionState.IncompatibleVersion,
                        StatusMessage = res.Error.Message,
                    });
                    return null;
                }

                if (forceRefresh)
                {
                    var cachedRes = await client.GetQuotaAsync(acc.Id, refresh: false, ct).ConfigureAwait(false);
                    if (cachedRes.IsOk && cachedRes.Quota is not null)
                        return BuildAccountState(acc, cachedRes.Quota, forceStale: true);
                }

                return cache.TryGetValue(acc.Id, out var prev)
                    ? prev with { IsStale = true, QuotaStatus = "failed" }
                    : EmptyAccountState(acc, "failed", isStale: true);
            }

            if (res.Quota is null)
                return EmptyAccountState(acc, "unavailable", isStale: false);

            return BuildAccountState(acc, res.Quota, forceStale: false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return cache.TryGetValue(acc.Id, out var prev)
                ? prev with { IsStale = true }
                : EmptyAccountState(acc, "failed", isStale: true);
        }
    }

    private static AccountQuotaState BuildAccountState(
        AccountDescriptor acc,
        QuotaSnapshotPayload quota,
        bool forceStale)
    {
        var (fiveHour, weekly, extras) = QuotaExtractor.Extract(quota.Models);
        return new AccountQuotaState(
            Id: acc.Id,
            Email: acc.Email,
            Name: acc.Name,
            IsCurrent: acc.IsCurrent,
            Disabled: acc.Disabled,
            SubscriptionTier: acc.SubscriptionTier,
            QuotaStatus: quota.Status,
            UpdatedAt: quota.UpdatedAt,
            IsStale: quota.IsStale || forceStale,
            IsForbidden: quota.IsForbidden,
            FiveHour: fiveHour,
            Weekly: weekly,
            ExtraWindows: extras);
    }

    private static AccountQuotaState EmptyAccountState(AccountDescriptor acc, string status, bool isStale) =>
        new(
            Id: acc.Id,
            Email: acc.Email,
            Name: acc.Name,
            IsCurrent: acc.IsCurrent,
            Disabled: acc.Disabled,
            SubscriptionTier: acc.SubscriptionTier,
            QuotaStatus: status,
            UpdatedAt: null,
            IsStale: isStale,
            IsForbidden: false,
            FiveHour: null,
            Weekly: null,
            ExtraWindows: Array.Empty<QuotaWindow>());

    private void PublishFromCache(
        IReadOnlyList<AccountDescriptor> accounts,
        string? currentAccountId,
        DateTimeOffset syncedAt)
    {
        AccountQuotaState? active = null;
        var others = new List<AccountQuotaState>();

        foreach (var acc in accounts)
        {
            var state = cache.TryGetValue(acc.Id, out var cached)
                ? cached with
                {
                    Email = acc.Email,
                    Name = acc.Name,
                    IsCurrent = acc.Id == currentAccountId || acc.IsCurrent,
                    Disabled = acc.Disabled,
                    SubscriptionTier = acc.SubscriptionTier,
                }
                : EmptyAccountState(acc, "unavailable", isStale: false);

            if (state.IsCurrent && active is null)
                active = state;
            else
                others.Add(state);
        }

        Publish(new OverlaySnapshot(
            ConnectionState.Connected,
            client.CurrentServer?.Version,
            null,
            syncedAt,
            active,
            QuotaExtractor.SortOtherAccounts(others)));
    }

    private void OnAccountSwitched(string? email)
    {
        _ = RefreshAsync(forceRefresh: false);
    }

    private void OnConnected(ServerStatus server)
    {
        lastErrorMessage = null;
        preferCredentialsSwitchFallback = false;
        Publish(current with
        {
            State = ConnectionState.Connected,
            ServerVersion = server.Version,
            StatusMessage = null,
        });
        _ = RefreshAsync(forceRefresh: false);
    }

    private void OnDisconnected(ConnectionState state, string? message)
    {
        Publish(current with
        {
            State = state,
            StatusMessage = message,
        });
    }

    private void ScheduleDebouncedRefresh()
    {
        CancellationTokenSource next;
        lock (debounceLock)
        {
            debounceCts?.Cancel();
            debounceCts?.Dispose();
            debounceCts = new CancellationTokenSource();
            next = debounceCts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(500, next.Token).ConfigureAwait(false);
                await RefreshAsync(forceRefresh: false, next.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
        });
    }

    private async Task RunPollLoopAsync()
    {
        while (!cts.IsCancellationRequested)
        {
            var seconds = Math.Clamp(
                getPollIntervalSeconds(),
                OverlayConfig.MinPollIntervalSeconds,
                OverlayConfig.MaxPollIntervalSeconds);
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds), cts.Token).ConfigureAwait(false);
                if (client.IsConnected)
                    await RefreshAsync(forceRefresh: false, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch { }
        }
    }

    private void Publish(OverlaySnapshot next)
    {
        current = next;
        SnapshotChanged?.Invoke(next);
    }

    private void SetRefreshing(bool value)
    {
        if (isRefreshing == value) return;
        isRefreshing = value;
        RefreshingChanged?.Invoke(value);
    }

    public void Dispose()
    {
        cts.Cancel();
        lock (debounceLock)
        {
            debounceCts?.Cancel();
            debounceCts?.Dispose();
        }
        client.Dispose();
        refreshGate.Dispose();
        switchGate.Dispose();
        cts.Dispose();
    }
}
