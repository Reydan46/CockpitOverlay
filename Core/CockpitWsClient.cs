using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CockpitOverlay.Core;

/// <summary>
/// Persistent WebSocket client for Cockpit Tools with request correlation, heartbeat, and reconnect backoff.
/// </summary>
public sealed class CockpitWsClient : IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(30);
    private static readonly int[] ReconnectDelaysSeconds = { 3, 5, 10, 15, 30 };

    private readonly Func<string?> getOverrideDir;
    private readonly SemaphoreSlim sendLock = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> pending = new();
    private readonly CancellationTokenSource lifetimeCts = new();

    private ClientWebSocket? socket;
    private ServerStatus? currentServer;
    private Task? runTask;
    private volatile bool forceReconnect;

    public event Action<ServerStatus>? Connected;
    public event Action<ConnectionState, string?>? Disconnected;
    public event Action<string?>? DataChanged;
    public event Action<string?>? AccountSwitched;

    public CockpitWsClient(Func<string?> getOverrideDir)
    {
        this.getOverrideDir = getOverrideDir;
    }

    public bool IsConnected => socket?.State == WebSocketState.Open;
    public ServerStatus? CurrentServer => currentServer;

    public void Start()
    {
        if (runTask is not null) return;
        runTask = Task.Run(RunLoopAsync);
    }

    public void RequestReconnect()
    {
        forceReconnect = true;
        try { socket?.Abort(); } catch { }
    }

    public async Task<AccountsResponseData> GetAccountsAsync(CancellationToken ct = default)
    {
        var reqId = Guid.NewGuid().ToString("N");
        var json = CockpitProtocol.BuildGetAccountsRequest(reqId);
        var payload = await SendRequestAsync(reqId, json, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        return CockpitProtocol.ParseAccountsResponse(payload);
    }

    public async Task<AutomationQuotaResult> GetQuotaAsync(
        string accountId,
        bool refresh,
        CancellationToken ct = default)
    {
        var server = RequireServerWithAuth();
        var reqId = Guid.NewGuid().ToString("N");
        var json = CockpitProtocol.BuildAutomationQuotaRequest(reqId, server.AuthToken!, accountId, refresh);
        var timeout = refresh ? TimeSpan.FromSeconds(45) : TimeSpan.FromSeconds(10);
        var payload = await SendRequestAsync(reqId, json, timeout, ct).ConfigureAwait(false);
        return CockpitProtocol.ParseAutomationQuotaResponse(payload);
    }

    public async Task<AutomationSwitchResult> SwitchAccountAsync(
        string accountId,
        string platform,
        CancellationToken ct = default)
    {
        var server = RequireServerWithAuth();
        var reqId = Guid.NewGuid().ToString("N");
        var json = CockpitProtocol.BuildAutomationSwitchRequest(reqId, server.AuthToken!, accountId, platform);
        var payload = await SendRequestAsync(reqId, json, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        return CockpitProtocol.ParseAutomationSwitchResponse(payload);
    }

    private ServerStatus RequireServerWithAuth()
    {
        var server = currentServer ?? throw new InvalidOperationException("Not connected to Cockpit Tools");
        if (string.IsNullOrWhiteSpace(server.AuthToken))
            throw new UnauthorizedAccessException("Missing auth_token in server.json");
        return server;
    }

    private async Task<JsonElement> SendRequestAsync(
        string requestId,
        string jsonPayload,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var ws = socket;
        if (ws is null || ws.State != WebSocketState.Open)
            throw new InvalidOperationException("No active WebSocket connection");

        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!pending.TryAdd(requestId, tcs))
            throw new InvalidOperationException("Duplicate request_id");

        try
        {
            await SendTextAsync(ws, jsonPayload, ct).ConfigureAwait(false);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetimeCts.Token);
            timeoutCts.CancelAfter(timeout);

            await using var reg = timeoutCts.Token.Register(() => tcs.TrySetCanceled(timeoutCts.Token));
            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            pending.TryRemove(requestId, out _);
        }
    }

    private async Task SendTextAsync(ClientWebSocket ws, string text, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        await sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (ws.State != WebSocketState.Open)
                throw new InvalidOperationException("Connection closed");
            await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
        }
        finally
        {
            sendLock.Release();
        }
    }

    private async Task RunLoopAsync()
    {
        var failCount = 0;

        while (!lifetimeCts.IsCancellationRequested)
        {
            forceReconnect = false;
            var discovered = ServerDiscovery.Discover(getOverrideDir());
            if (discovered is null)
            {
                Disconnected?.Invoke(ConnectionState.Disconnected, "Cockpit Tools is not running");
                await DelayReconnectAsync(failCount++, lifetimeCts.Token).ConfigureAwait(false);
                continue;
            }

            var server = discovered.Status;
            if (server.AutomationVersion != 0 && server.AutomationVersion != CockpitProtocol.AutomationVersion)
            {
                Disconnected?.Invoke(
                    ConnectionState.IncompatibleVersion,
                    $"Incompatible Automation API version ({server.AutomationVersion})");
                await DelayReconnectAsync(failCount++, lifetimeCts.Token).ConfigureAwait(false);
                continue;
            }

            if (string.IsNullOrWhiteSpace(server.AuthToken))
            {
                Disconnected?.Invoke(ConnectionState.Unauthorized, "Missing auth_token in server.json");
                await DelayReconnectAsync(failCount++, lifetimeCts.Token).ConfigureAwait(false);
                continue;
            }

            var ws = new ClientWebSocket();
            try
            {
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(lifetimeCts.Token);
                connectCts.CancelAfter(ConnectTimeout);

                var uri = new Uri($"ws://127.0.0.1:{server.EffectivePort}");
                await ws.ConnectAsync(uri, connectCts.Token).ConfigureAwait(false);

                socket = ws;
                currentServer = server;
                failCount = 0;

                Connected?.Invoke(server);

                using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(lifetimeCts.Token);
                var pingTask = RunPingLoopAsync(ws, sessionCts.Token);
                await ReceiveLoopAsync(ws, sessionCts.Token).ConfigureAwait(false);
                sessionCts.Cancel();

                try { await pingTask.ConfigureAwait(false); } catch { }
            }
            catch (OperationCanceledException) when (lifetimeCts.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Disconnected?.Invoke(ConnectionState.Disconnected, $"Connection lost: {ex.Message}");
            }
            finally
            {
                RejectAllPending("Cockpit Tools connection closed");
                socket = null;
                currentServer = null;
                ws.Dispose();
            }

            if (lifetimeCts.IsCancellationRequested)
                break;

            if (!forceReconnect)
            {
                Disconnected?.Invoke(ConnectionState.Disconnected, "Reconnecting to Cockpit Tools…");
                await DelayReconnectAsync(failCount++, lifetimeCts.Token).ConfigureAwait(false);
            }
        }
    }

    private async Task RunPingLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(PingInterval);
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            if (ws.State != WebSocketState.Open)
                break;
            await SendTextAsync(ws, CockpitProtocol.BuildPing(), ct).ConfigureAwait(false);
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();

        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            ms.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                    return;
                if (result.Count > 0)
                    ms.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Text || ms.Length == 0)
                continue;

            var text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            HandleMessage(text);
        }
    }

    private void HandleMessage(string json)
    {
        try
        {
            var env = CockpitProtocol.ParseEnvelope(json);
            switch (env.Kind)
            {
                case WsEventKind.AccountsResponse:
                case WsEventKind.AutomationResponse:
                    if (!string.IsNullOrEmpty(env.RequestId) && pending.TryRemove(env.RequestId, out var tcs))
                        tcs.TrySetResult(env.Payload);
                    break;

                case WsEventKind.ErrorResponse:
                    if (!string.IsNullOrEmpty(env.RequestId) && pending.TryRemove(env.RequestId, out var errTcs))
                        errTcs.TrySetException(new InvalidOperationException(env.Error ?? "WebSocket error"));
                    break;

                case WsEventKind.DataChanged:
                    DataChanged?.Invoke(env.Source);
                    break;

                case WsEventKind.AccountSwitched:
                    AccountSwitched?.Invoke(env.Email);
                    break;

                case WsEventKind.Ready:
                    if (!string.IsNullOrWhiteSpace(env.Version) && currentServer is not null)
                        currentServer = currentServer with { Version = env.Version };
                    break;
            }
        }
        catch
        {
            // Ignore malformed incoming frames so a single frame does not break the session.
        }
    }

    private void RejectAllPending(string reason)
    {
        foreach (var kvp in pending)
        {
            if (pending.TryRemove(kvp.Key, out var tcs))
                tcs.TrySetException(new InvalidOperationException(reason));
        }
    }

    private static async Task DelayReconnectAsync(int failCount, CancellationToken ct)
    {
        var idx = Math.Min(failCount, ReconnectDelaysSeconds.Length - 1);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(ReconnectDelaysSeconds[idx]), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
    }

    public void Dispose()
    {
        lifetimeCts.Cancel();
        try { socket?.Abort(); } catch { }
        lifetimeCts.Dispose();
        sendLock.Dispose();
    }
}
