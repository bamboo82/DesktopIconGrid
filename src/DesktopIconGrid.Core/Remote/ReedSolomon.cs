namespace DesktopIconGrid.Core.Remote;

/// <summary>The error correction of a QR code: Reed–Solomon over GF(256) with the polynomial 0x11D (ISO/IEC 18004).</summary>
internal static class ReedSolomon
{
    /// <summary>The generator polynomial for <paramref name="count"/> check bytes, highest power first, its leading 1 left out.</summary>
    public static byte[] Generator(int count)
    {
        var generator = new byte[count];
        generator[^1] = 1;
        byte root = 1;
        for (var i = 0; i < count; i++)
        {
            // Times (x - root).
            for (var j = 0; j < count; j++)
            {
                generator[j] = Multiply(generator[j], root);
                if (j + 1 < count)
                {
                    generator[j] ^= generator[j + 1];
                }
            }

            root = Multiply(root, 2);
        }

        return generator;
    }

    /// <summary>The check bytes: what is left of the data divided by the generator.</summary>
    public static byte[] Remainder(ReadOnlySpan<byte> data, ReadOnlySpan<byte> generator)
    {
        var rest = new byte[generator.Length];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ rest[0]);
            Array.Copy(rest, 1, rest, 0, rest.Length - 1);
            rest[^1] = 0;
            for (var i = 0; i < rest.Length; i++)
            {
                rest[i] ^= Multiply(generator[i], factor);
            }
        }

        return rest;
    }

    public static byte Multiply(byte a, byte b)
    {
        var product = 0;
        for (var i = 7; i >= 0; i--)
        {
            product = (product << 1) ^ ((product >> 7) * 0x11D);
            product ^= ((b >> i) & 1) * a;
        }

        return (byte)product;
    }
}
