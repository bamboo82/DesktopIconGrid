using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PluginSpike;

/// <summary>
/// The messages of both directions: a length, the JSON's length, the JSON, and raw bytes after it (a picture). Nothing longer
/// than <see cref="MaxBytes"/> is read.
/// </summary>
internal static class Wire
{
    public const int MaxBytes = (256 * 256 * 4) + 4096;

    public static byte[] Pack(JsonObject message, ReadOnlySpan<byte> bytes = default)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(message);
        var all = new byte[8 + json.Length + bytes.Length];
        BinaryPrimitives.WriteInt32LittleEndian(all, 4 + json.Length + bytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(all.AsSpan(4), json.Length);
        json.CopyTo(all, 8);
        bytes.CopyTo(all.AsSpan(8 + json.Length));
        return all;
    }

    /// <summary>The next message, as it came; <see langword="null"/> at the end, or when it is none.</summary>
    public static byte[]? Read(Stream stream)
    {
        Span<byte> head = stackalloc byte[4];
        if (stream.ReadAtLeast(head, 4, throwOnEndOfStream: false) < 4 || BinaryPrimitives.ReadInt32LittleEndian(head) is var length && length is < 4 or > MaxBytes)
        {
            return null;
        }

        var all = new byte[length];
        return stream.ReadAtLeast(all, length, throwOnEndOfStream: false) < length ? null : all;
    }

    public static (JsonObject Message, ReadOnlyMemory<byte> Bytes) Unpack(byte[] all)
    {
        var json = BinaryPrimitives.ReadInt32LittleEndian(all);
        if (json < 0 || json > all.Length - 4 || JsonNode.Parse(all.AsSpan(4, json)) is not JsonObject message)
        {
            throw new InvalidDataException("not a message");
        }

        return (message, all.AsMemory(4 + json));
    }
}
