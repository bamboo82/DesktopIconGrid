using System.Buffers.Binary;

namespace DesktopIconGrid.Core.Plugins.Hosting;

/// <summary>A message on a pipe: its length, then the bytes <see cref="PluginMessages"/> makes.</summary>
internal static class PluginWire
{
    public static void Write(Stream stream, ReadOnlySpan<byte> message)
    {
        // In one write: a host that ends between two would leave half a message.
        var all = new byte[4 + message.Length];
        BinaryPrimitives.WriteInt32LittleEndian(all, message.Length);
        message.CopyTo(all.AsSpan(4));
        stream.Write(all);
        stream.Flush();
    }

    /// <summary>The next message; <see langword="null"/> when the pipe ended, in the middle of one too.</summary>
    /// <exception cref="InvalidDataException">The other side does not speak as it should; nothing after this can be read.</exception>
    public static byte[]? Read(Stream stream)
    {
        Span<byte> head = stackalloc byte[4];
        if (stream.ReadAtLeast(head, 4, throwOnEndOfStream: false) < 4)
        {
            return null;
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (length is < 4 or > PluginMessages.MaxBytes)
        {
            throw new InvalidDataException($"a message of {length} bytes");
        }

        var message = new byte[length];
        return stream.ReadAtLeast(message, length, throwOnEndOfStream: false) < length ? null : message;
    }
}
