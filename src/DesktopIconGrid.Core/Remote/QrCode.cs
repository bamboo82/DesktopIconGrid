using System.Text;

namespace DesktopIconGrid.Core.Remote;

/// <summary>
/// A QR code for the phone remote's pairing (0.21.0 plan 55): text to a square of dark and light, by ISO/IEC 18004. Byte
/// mode, error correction level M (15 %), versions 1 to 10, which holds <see cref="MaxBytes"/> bytes: an address, a code and
/// a fingerprint fit in far less. The drawing adds the light margin of <see cref="Margin"/> modules, without which cameras fail.
/// </summary>
public sealed class QrCode
{
    public const int MaxVersion = 10;

    /// <summary>What version 10 holds at level M in byte mode.</summary>
    public const int MaxBytes = 213;

    /// <summary>The light modules the standard asks for on every side.</summary>
    public const int Margin = 4;

    // Level M, by version (index 0 is version 1): all codewords, those for error correction in each block, the blocks.
    private static readonly int[] AllCodewords = [26, 44, 70, 100, 134, 172, 196, 242, 292, 346];
    private static readonly int[] CorrectionPerBlock = [10, 16, 26, 18, 24, 16, 18, 22, 22, 26];
    private static readonly int[] Blocks = [1, 1, 1, 2, 2, 4, 4, 4, 5, 5];
    private static readonly int[][] AlignmentCentres = [[], [6, 18], [6, 22], [6, 26], [6, 30], [6, 34], [6, 22, 38], [6, 24, 42], [6, 26, 46], [6, 28, 50]];

    private readonly bool[,] _dark;

    /// <summary>What has its place whatever the text: finders, timing, alignment, format and version.</summary>
    private readonly bool[,] _fixed;

    private QrCode(int version)
    {
        Version = version;
        Size = 17 + (4 * version);
        _dark = new bool[Size, Size];
        _fixed = new bool[Size, Size];
    }

    public int Version { get; }

    /// <summary>The modules on a side, without the margin.</summary>
    public int Size { get; }

    /// <summary>The pattern, 0 to 7, the data was turned over with.</summary>
    public int Mask { get; private set; }

    /// <summary>Whether the module is dark; outside the code everything is light.</summary>
    public bool IsDark(int row, int column) => row >= 0 && column >= 0 && row < Size && column < Size && _dark[row, column];

    /// <summary>The bytes a version holds at level M.</summary>
    public static int CapacityOf(int version) => DataCodewords(version) - (version < 10 ? 2 : 3);

    /// <summary>The code for <paramref name="text"/> as UTF-8 in the smallest version it fits, or <see langword="null"/> when it is over <see cref="MaxBytes"/>.</summary>
    public static QrCode? Encode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Encode(Encoding.UTF8.GetBytes(text));
    }

    public static QrCode? Encode(ReadOnlySpan<byte> bytes) => Encode(bytes, version: null, mask: null);

    /// <summary>For the tests: a version and a mask by hand, as codes made by another program were.</summary>
    internal static QrCode? Encode(ReadOnlySpan<byte> bytes, int? version, int? mask)
    {
        var chosen = version ?? 1;
        while (chosen <= MaxVersion && CapacityOf(chosen) < bytes.Length)
        {
            if (version is not null)
            {
                return null;
            }

            chosen++;
        }

        if (chosen > MaxVersion)
        {
            return null;
        }

        var code = new QrCode(chosen);
        code.DrawFixed();
        code.DrawData(Interleaved(DataOf(bytes, chosen), chosen));
        code.ApplyMask(mask ?? code.BestMask());
        return code;
    }

    private static int DataCodewords(int version) => AllCodewords[version - 1] - (CorrectionPerBlock[version - 1] * Blocks[version - 1]);

    // ---- the text as codewords ----

    /// <summary>Mode, length, the bytes, the end mark, and the standard's two filling bytes in turn.</summary>
    private static byte[] DataOf(ReadOnlySpan<byte> bytes, int version)
    {
        var data = new byte[DataCodewords(version)];
        var bit = 0;
        void Add(int value, int bits)
        {
            for (var i = bits - 1; i >= 0; i--, bit++)
            {
                if (((value >> i) & 1) != 0)
                {
                    data[bit >> 3] |= (byte)(0x80 >> (bit & 7));
                }
            }
        }

        Add(0b0100, 4);
        Add(bytes.Length, version < 10 ? 8 : 16);
        foreach (var b in bytes)
        {
            Add(b, 8);
        }

        // Byte mode leaves four bits of the last codeword, which are the end mark: four zeros, there already.
        bit += 4;
        for (var (i, filler) = (bit / 8, 0xEC); i < data.Length; i++, filler ^= 0xEC ^ 0x11)
        {
            data[i] = (byte)filler;
        }

        return data;
    }

    /// <summary>The blocks with their error correction, one codeword of each in turn: damage at one place is spread over all.</summary>
    private static byte[] Interleaved(byte[] data, int version)
    {
        var blocks = Blocks[version - 1];
        var correction = CorrectionPerBlock[version - 1];
        var shortLength = data.Length / blocks;
        var shortBlocks = blocks - (data.Length % blocks); // the later blocks are one longer
        var generator = ReedSolomon.Generator(correction);
        var parts = new byte[blocks][];
        var checks = new byte[blocks][];
        for (var (i, start) = (0, 0); i < blocks; i++)
        {
            var length = shortLength + (i < shortBlocks ? 0 : 1);
            parts[i] = data[start..(start + length)];
            checks[i] = ReedSolomon.Remainder(parts[i], generator);
            start += length;
        }

        var all = new List<byte>(AllCodewords[version - 1]);
        for (var i = 0; i <= shortLength; i++)
        {
            all.AddRange(parts.Where(part => i < part.Length).Select(part => part[i]));
        }

        for (var i = 0; i < correction; i++)
        {
            all.AddRange(checks.Select(check => check[i]));
        }

        return [.. all];
    }

    // ---- the square ----

    private void Set(int row, int column, bool dark)
    {
        _dark[row, column] = dark;
        _fixed[row, column] = true;
    }

    private void DrawFixed()
    {
        for (var i = 0; i < Size; i++)
        {
            Set(6, i, i % 2 == 0);
            Set(i, 6, i % 2 == 0);
        }

        foreach (var (top, left) in new[] { (0, 0), (0, Size - 7), (Size - 7, 0) })
        {
            // The finder with its light border.
            for (var r = -1; r <= 7; r++)
            {
                for (var c = -1; c <= 7; c++)
                {
                    if (top + r >= 0 && top + r < Size && left + c >= 0 && left + c < Size)
                    {
                        var ring = Math.Max(Math.Abs(r - 3), Math.Abs(c - 3));
                        Set(top + r, left + c, ring is not (2 or 4));
                    }
                }
            }
        }

        var centres = AlignmentCentres[Version - 1];
        foreach (var row in centres)
        {
            foreach (var column in centres)
            {
                if ((row == 6 && (column == 6 || column == Size - 7)) || (row == Size - 7 && column == 6))
                {
                    continue; // a finder is there
                }

                for (var r = -2; r <= 2; r++)
                {
                    for (var c = -2; c <= 2; c++)
                    {
                        Set(row + r, column + c, Math.Max(Math.Abs(r), Math.Abs(c)) != 1);
                    }
                }
            }
        }

        DrawFormat(0); // its place; the bits come with the mask
        if (Version >= 7)
        {
            var bits = VersionBits(Version);
            for (var i = 0; i < 18; i++)
            {
                var dark = ((bits >> i) & 1) != 0;
                Set(i / 3, Size - 11 + (i % 3), dark);
                Set(Size - 11 + (i % 3), i / 3, dark);
            }
        }
    }

    /// <summary>The fifteen format bits, twice: beside the upper left finder, and split between the other two.</summary>
    private void DrawFormat(int mask)
    {
        var bits = FormatBits(mask);
        for (var i = 0; i < 15; i++)
        {
            var dark = ((bits >> i) & 1) != 0;

            // Bit 0 at the top of column 8, down past the timing row, then left along row 8.
            var (row, column) = i switch
            {
                < 6 => (i, 8),
                6 => (7, 8),
                7 => (8, 8),
                8 => (8, 7),
                _ => (8, 14 - i),
            };
            Set(row, column, dark);
            Set(i < 8 ? 8 : Size - 15 + i, i < 8 ? Size - 1 - i : 8, dark);
        }

        Set(Size - 8, 8, true);
    }

    /// <summary>Level M (00) and the mask with their BCH(15,5) check, turned over by the standard's pattern.</summary>
    internal static int FormatBits(int mask)
    {
        var rest = mask;
        for (var i = 0; i < 10; i++)
        {
            rest = (rest << 1) ^ ((rest >> 9) * 0x537);
        }

        return ((mask << 10) | rest) ^ 0x5412;
    }

    /// <summary>The version with its BCH(18,6) check.</summary>
    internal static int VersionBits(int version)
    {
        var rest = version;
        for (var i = 0; i < 12; i++)
        {
            rest = (rest << 1) ^ ((rest >> 11) * 0x1F25);
        }

        return (version << 12) | rest;
    }

    /// <summary>Two columns at a time from the lower right, up and down in turn, the timing column left out.</summary>
    private void DrawData(byte[] codewords)
    {
        var bit = 0;
        for (var right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
            {
                right = 5;
            }

            var up = ((right + 1) & 2) == 0;
            for (var step = 0; step < Size; step++)
            {
                var row = up ? Size - 1 - step : step;
                for (var column = right; column >= right - 1; column--)
                {
                    if (!_fixed[row, column] && bit < codewords.Length * 8)
                    {
                        _dark[row, column] = ((codewords[bit >> 3] >> (7 - (bit & 7))) & 1) != 0;
                        bit++;
                    }
                }
            }
        }
    }

    /// <summary>Whether the mask turns the module over (the standard's table 10; row and column from 0).</summary>
    internal static bool Turns(int mask, int row, int column) => mask switch
    {
        0 => (row + column) % 2 == 0,
        1 => row % 2 == 0,
        2 => column % 3 == 0,
        3 => (row + column) % 3 == 0,
        4 => ((row / 2) + (column / 3)) % 2 == 0,
        5 => (row * column % 2) + (row * column % 3) == 0,
        6 => ((row * column % 2) + (row * column % 3)) % 2 == 0,
        7 => (((row + column) % 2) + (row * column % 3)) % 2 == 0,
        _ => throw new ArgumentOutOfRangeException(nameof(mask)),
    };

    private void TurnOver(int mask)
    {
        for (var row = 0; row < Size; row++)
        {
            for (var column = 0; column < Size; column++)
            {
                _dark[row, column] ^= !_fixed[row, column] && Turns(mask, row, column);
            }
        }
    }

    private void ApplyMask(int mask)
    {
        TurnOver(mask);
        DrawFormat(mask);
        Mask = mask;
    }

    private int BestMask()
    {
        var (best, least) = (0, int.MaxValue);
        for (var mask = 0; mask < 8; mask++)
        {
            TurnOver(mask);
            DrawFormat(mask);
            var penalty = Penalty();
            TurnOver(mask); // back as it was
            if (penalty < least)
            {
                (best, least) = (mask, penalty);
            }
        }

        return best;
    }

    /// <summary>
    /// How hard the code is to read, by the standard's four rules: long runs, blocks of one colour, what looks like a finder,
    /// and too much of one colour. Any mask gives a right code; this only finds the clearest.
    /// </summary>
    internal int Penalty()
    {
        var penalty = 0;
        var dark = 0;
        for (var i = 0; i < Size; i++)
        {
            var line = i;
            penalty += PenaltyOfLine(j => _dark[line, j]) + PenaltyOfLine(j => _dark[j, line]);
            for (var j = 0; j < Size; j++)
            {
                dark += _dark[i, j] ? 1 : 0;
                if (i > 0 && j > 0 && _dark[i, j] == _dark[i - 1, j] && _dark[i, j] == _dark[i, j - 1] && _dark[i, j] == _dark[i - 1, j - 1])
                {
                    penalty += 3;
                }
            }
        }

        // 10 for each whole 5 % away from half.
        return penalty + (Math.Abs((dark * 20) - (Size * Size * 10)) / (Size * Size) * 10);
    }

    private int PenaltyOfLine(Func<int, bool> dark)
    {
        var penalty = 0;
        var run = 0;
        var window = 0; // the last eleven modules, the newest lowest
        for (var j = 0; j < Size; j++)
        {
            run = j > 0 && dark(j) == dark(j - 1) ? run + 1 : 1;
            penalty += run == 5 ? 3 : run > 5 ? 1 : 0;
            window = ((window << 1) | (dark(j) ? 1 : 0)) & 0x7FF;
            if (j >= 10 && window is 0b10111010000 or 0b00001011101)
            {
                penalty += 40;
            }
        }

        return penalty;
    }
}
