using System;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using CockpitOverlay.Native;

namespace CockpitOverlay.Core;

public sealed record AnchorRectDto(int Left, int Top, int Right, int Bottom, double Scale)
{
    public Win32.RECT ToWin32Rect() => new()
    {
        Left = Left,
        Top = Top,
        Right = Right,
        Bottom = Bottom,
    };
}

public sealed record UiHostOptions(
    string Mode,
    string PipeName,
    string ConfigPath,
    AnchorRectDto? InitialAnchor,
    int IdleExitSeconds)
{
    public const string DefaultPipeName = "CockpitOverlay.Ipc";
    public const int DefaultIdleExitSeconds = 25;

    /// <summary>
    /// Parses CLI arguments for on-demand WPF UI helper mode (<c>--ui-host</c>).
    /// Returns <see langword="false"/> when the app should run in standard standalone mode.
    /// </summary>
    public static bool TryParse(string[] args, out UiHostOptions options)
    {
        options = new UiHostOptions(
            "popup",
            DefaultPipeName,
            Path.Combine(AppContext.BaseDirectory, "cockpit-overlay.json"),
            null,
            DefaultIdleExitSeconds);

        if (args is null || args.Length == 0)
            return false;

        bool enabled = false;
        string mode = "popup";
        string pipeName = DefaultPipeName;
        string configPath = Path.Combine(AppContext.BaseDirectory, "cockpit-overlay.json");
        AnchorRectDto? anchor = null;
        int idleExitSeconds = DefaultIdleExitSeconds;

        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.IsNullOrWhiteSpace(arg))
                continue;

            if (string.Equals(arg, "--ui-host", StringComparison.OrdinalIgnoreCase))
            {
                enabled = true;
                continue;
            }

            if (TryReadFlagValue(args, ref i, "--mode", out var modeVal) && !string.IsNullOrWhiteSpace(modeVal))
            {
                mode = modeVal.Trim().ToLowerInvariant();
                continue;
            }

            if (TryReadFlagValue(args, ref i, "--pipe", out var pipeVal) && !string.IsNullOrWhiteSpace(pipeVal))
            {
                pipeName = pipeVal.Trim();
                continue;
            }

            if (TryReadFlagValue(args, ref i, "--config", out var cfgVal) && !string.IsNullOrWhiteSpace(cfgVal))
            {
                configPath = cfgVal.Trim();
                continue;
            }

            if (TryReadFlagValue(args, ref i, "--anchor", out var anchorVal) && TryParseAnchor(anchorVal, out var parsedAnchor))
            {
                anchor = parsedAnchor;
                continue;
            }

            if (TryReadFlagValue(args, ref i, "--idle-exit-seconds", out var idleVal)
                && int.TryParse(idleVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedIdle))
            {
                idleExitSeconds = Math.Max(0, parsedIdle);
            }
        }

        if (!enabled)
            return false;

        if (mode is not ("popup" or "dashboard" or "appearance"))
            mode = "popup";

        options = new UiHostOptions(mode, pipeName, configPath, anchor, idleExitSeconds);
        return true;
    }

    private static bool TryReadFlagValue(string[] args, ref int index, string flag, out string? value)
    {
        var current = args[index];
        if (string.Equals(current, flag, StringComparison.OrdinalIgnoreCase))
        {
            if (index + 1 < args.Length)
            {
                value = args[++index];
                return true;
            }
            value = null;
            return false;
        }

        var prefix = flag + "=";
        if (current.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = current[prefix.Length..];
            return true;
        }

        value = null;
        return false;
    }

    private static bool TryParseAnchor(string? raw, out AnchorRectDto? anchor)
    {
        anchor = null;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var parts = raw.Split(',');
        if (parts.Length != 5)
            return false;

        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int left)
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int top)
            || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int right)
            || !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int bottom)
            || !double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double scale))
        {
            return false;
        }

        if (!double.IsFinite(scale) || scale <= 0)
            scale = 1.0;

        anchor = new AnchorRectDto(left, top, right, bottom, scale);
        return true;
    }
}

public sealed class HostToUiMessage
{
    public string Type { get; init; } = string.Empty;
    public OverlaySnapshot? Snapshot { get; init; }
    public bool? IsRefreshing { get; init; }
    public string? SwitchingAccountId { get; init; }
    public string? LastErrorMessage { get; init; }
    public bool? ColorLevels { get; init; }
    public bool? ShowContextBar { get; init; }
    public ActiveSessionContext? SessionContext { get; init; }
    public AnchorRectDto? Anchor { get; init; }
    public bool? AutostartEnabled { get; init; }
}

public sealed class UiToHostMessage
{
    public string Type { get; init; } = string.Empty;
    public string? Mode { get; init; }
    public string? AccountId { get; init; }
    public bool? Inside { get; init; }
    public bool? Visible { get; init; }
    public bool? Enabled { get; init; }
}

public static class UiHostIpcProtocol
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(HostToUiMessage message) =>
        JsonSerializer.Serialize(message, JsonOptions);

    public static HostToUiMessage? DeserializeHostMessage(string line) =>
        string.IsNullOrWhiteSpace(line)
            ? null
            : JsonSerializer.Deserialize<HostToUiMessage>(line, JsonOptions);

    public static string Serialize(UiToHostMessage message) =>
        JsonSerializer.Serialize(message, JsonOptions);

    public static UiToHostMessage? DeserializeUiMessage(string line) =>
        string.IsNullOrWhiteSpace(line)
            ? null
            : JsonSerializer.Deserialize<UiToHostMessage>(line, JsonOptions);
}

/// <summary>
/// Asynchronous NDJSON client over a local Windows Named Pipe connecting the on-demand
/// WPF UI helper process to the resident Rust host.
/// </summary>
public sealed class UiHostPipeClient : IDisposable
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly string pipeName;
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly CancellationTokenSource cts = new();

    private NamedPipeClientStream? stream;
    private StreamReader? reader;
    private StreamWriter? writer;
    private int disconnectedRaised;
    private int disposed;

    public event Action<HostToUiMessage>? MessageReceived;
    public event Action? Disconnected;

    public UiHostPipeClient(string pipeName)
    {
        this.pipeName = string.IsNullOrWhiteSpace(pipeName)
            ? UiHostOptions.DefaultPipeName
            : pipeName;
    }

    public async Task<bool> ConnectAsync(int timeoutMs, CancellationToken ct)
    {
        if (Volatile.Read(ref disposed) != 0)
            return false;

        var pipe = new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, ct);
        try
        {
            await pipe.ConnectAsync(timeoutMs, linked.Token).ConfigureAwait(false);
        }
        catch
        {
            pipe.Dispose();
            return false;
        }

        if (Volatile.Read(ref disposed) != 0)
        {
            pipe.Dispose();
            return false;
        }

        stream = pipe;
        reader = new StreamReader(pipe, Utf8NoBom, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        writer = new StreamWriter(pipe, Utf8NoBom, bufferSize: 4096, leaveOpen: true) { AutoFlush = false };

        _ = Task.Run(ReadLoopAsync);
        return true;
    }

    public async Task SendAsync(UiToHostMessage message, CancellationToken ct = default)
    {
        if (Volatile.Read(ref disposed) != 0)
            return;

        var w = writer;
        var s = stream;
        if (w is null || s is null || !s.IsConnected)
            return;

        var json = UiHostIpcProtocol.Serialize(message);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, ct);
        await writeLock.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref disposed) != 0 || !s.IsConnected)
                return;

            await w.WriteLineAsync(json.AsMemory(), linked.Token).ConfigureAwait(false);
            await w.FlushAsync(linked.Token).ConfigureAwait(false);
        }
        catch
        {
            RaiseDisconnectedOnce();
        }
        finally
        {
            writeLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            var r = reader;
            if (r is null)
                return;

            while (!cts.IsCancellationRequested)
            {
                var line = await r.ReadLineAsync(cts.Token).ConfigureAwait(false);
                if (line is null)
                    break;

                if (string.IsNullOrWhiteSpace(line))
                    continue;

                try
                {
                    var msg = UiHostIpcProtocol.DeserializeHostMessage(line);
                    if (msg is not null)
                        MessageReceived?.Invoke(msg);
                }
                catch
                {
                    // Ignore malformed NDJSON frames rather than tearing down the UI session.
                }
            }
        }
        catch
        {
            // Pipe closed or cancelled.
        }
        finally
        {
            RaiseDisconnectedOnce();
        }
    }

    private void RaiseDisconnectedOnce()
    {
        if (Volatile.Read(ref disposed) == 0 && Interlocked.Exchange(ref disconnectedRaised, 1) == 0)
            Disconnected?.Invoke();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        try { cts.Cancel(); } catch { }
        try { reader?.Dispose(); } catch { }
        try { writer?.Dispose(); } catch { }
        try { stream?.Dispose(); } catch { }
        try { writeLock.Dispose(); } catch { }
        try { cts.Dispose(); } catch { }
    }
}
