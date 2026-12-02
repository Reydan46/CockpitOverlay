using System;
using System.Text;

namespace CockpitOverlay.Core;

/// <summary>
/// Fast, zero-allocation binary Protocol Buffers wire-format reader over ReadOnlySpan&lt;byte&gt;.
/// Gracefully stops on malformed/truncated data without throwing exceptions.
/// </summary>
internal ref struct ProtobufReader
{
    public const int WireVarint = 0;
    public const int WireFixed64 = 1;
    public const int WireLengthDelimited = 2;
    public const int WireFixed32 = 5;

    private readonly ReadOnlySpan<byte> buffer;
    private int pos;

    public ProtobufReader(ReadOnlySpan<byte> buffer)
    {
        this.buffer = buffer;
        pos = 0;
    }

    public bool HasMore => pos < buffer.Length;

    public bool TryReadTag(out int fieldNumber, out int wireType)
    {
        fieldNumber = 0;
        wireType = 0;
        if (!TryReadVarint(out ulong tag) || tag == 0)
            return false;

        fieldNumber = (int)(tag >> 3);
        wireType = (int)(tag & 0x7);
        return fieldNumber > 0;
    }

    public bool TryReadVarint(out ulong value)
    {
        value = 0;
        int shift = 0;
        while (pos < buffer.Length && shift < 64)
        {
            byte b = buffer[pos++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                return true;
            shift += 7;
        }

        // Handle 10th byte for negative int64 / uint64 max
        if (shift == 63 && pos < buffer.Length)
        {
            byte b = buffer[pos++];
            value |= (ulong)(b & 0x01) << 63;
            if ((b & 0x80) == 0)
                return true;
        }

        return false;
    }

    public bool TryReadInt64(out long value)
    {
        if (TryReadVarint(out ulong u))
        {
            value = unchecked((long)u);
            return true;
        }

        value = 0;
        return false;
    }

    public bool TryReadLengthDelimited(out ReadOnlySpan<byte> slice)
    {
        slice = ReadOnlySpan<byte>.Empty;
        if (!TryReadVarint(out ulong len64))
            return false;

        if (len64 > (ulong)(buffer.Length - pos))
        {
            pos = buffer.Length;
            return false;
        }

        int len = (int)len64;
        slice = buffer.Slice(pos, len);
        pos += len;
        return true;
    }

    public bool TryReadString(out string value)
    {
        if (!TryReadLengthDelimited(out var slice))
        {
            value = string.Empty;
            return false;
        }

        value = slice.Length == 0 ? string.Empty : Encoding.UTF8.GetString(slice);
        return true;
    }

    public bool TrySkip(int wireType)
    {
        switch (wireType)
        {
            case WireVarint:
                return TryReadVarint(out _);
            case WireFixed64:
                if (buffer.Length - pos < 8) { pos = buffer.Length; return false; }
                pos += 8;
                return true;
            case WireLengthDelimited:
                return TryReadLengthDelimited(out _);
            case WireFixed32:
                if (buffer.Length - pos < 4) { pos = buffer.Length; return false; }
                pos += 4;
                return true;
            default:
                pos = buffer.Length;
                return false;
        }
    }

    public static bool TryReadTimestampMs(ReadOnlySpan<byte> message, out long timestampMs)
    {
        timestampMs = 0;
        long seconds = 0;
        long nanos = 0;
        var reader = new ProtobufReader(message);
        while (reader.TryReadTag(out int field, out int wt))
        {
            if (field == 1 && wt == WireVarint && reader.TryReadInt64(out var s))
                seconds = s;
            else if (field == 2 && wt == WireVarint && reader.TryReadInt64(out var n))
                nanos = n;
            else if (!reader.TrySkip(wt))
                break;
        }

        if (seconds <= 0)
            return false;

        timestampMs = seconds * 1000L + nanos / 1_000_000L;
        return true;
    }

    public static bool TryReadDurationMs(ReadOnlySpan<byte> message, out long durationMs)
    {
        durationMs = 0;
        long seconds = 0;
        long nanos = 0;
        var reader = new ProtobufReader(message);
        while (reader.TryReadTag(out int field, out int wt))
        {
            if (field == 1 && wt == WireVarint && reader.TryReadInt64(out var s))
                seconds = s;
            else if (field == 2 && wt == WireVarint && reader.TryReadInt64(out var n))
                nanos = n;
            else if (!reader.TrySkip(wt))
                break;
        }

        if (seconds < 0 || nanos < 0 || (seconds == 0 && nanos == 0))
            return false;

        durationMs = seconds * 1000L + (nanos + 500_000L) / 1_000_000L;
        return durationMs > 0;
    }
}
