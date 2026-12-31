using System.Text;
using DesktopIconGrid.Core.Remote;

namespace DesktopIconGrid.Core.Tests;

/// <summary>The pairing's QR code (0.21.0 plan 55): against the standard's tables, codes of another encoder, and a reader here.</summary>
public sealed class QrCodeTests
{
    [Fact]
    public void The_format_bits_are_the_standards()
    {
        // ISO/IEC 18004 table C.1, level M, masks 0 to 7.
        string[] table = ["101010000010010", "101000100100101", "101111001111100", "101101101001011", "100010111111001", "100000011001110", "100111110010111", "100101010100000"];
        Assert.Equal(table, Enumerable.Range(0, 8).Select(mask => Convert.ToString(QrCode.FormatBits(mask), 2).PadLeft(15, '0')));
    }

    [Fact]
    public void The_version_bits_are_the_standards() =>
        Assert.Equal([0x07C94, 0x085BC, 0x09A99, 0x0A4D3], Enumerable.Range(7, 4).Select(QrCode.VersionBits)); // table D.1

    [Fact]
    public void The_error_correction_is_the_standards_example()
    {
        // Annex I: "01234567" in version 1-M.
        var data = Convert.FromHexString("10200C566180EC11EC11EC11EC11EC11");
        Assert.Equal("A524D4C1ED36C7872C55", Convert.ToHexString(ReedSolomon.Remainder(data, ReedSolomon.Generator(10))));
    }

    [Fact]
    public void A_version_holds_what_the_standard_says() =>
        Assert.Equal([14, 26, 42, 62, 84, 106, 122, 152, 180, 213], Enumerable.Range(1, 10).Select(QrCode.CapacityOf)); // table 7, byte mode, M

    [Fact]
    public void Codes_of_another_encoder_are_the_same_module_by_module()
    {
        // Made once with the Python package qrcode 8.2 (no dependency here), one for each version, all eight masks among them:
        // version, mask, bytes, modules by row. segno 1.6.6 adds a zero byte the standard does not have, so it is not the measure.
        using var stream = typeof(QrCodeTests).Assembly.GetManifestResourceStream("Remote.QrCodes.txt")!;
        using var reader = new StreamReader(stream);
        var seen = 0;
        while (reader.ReadLine() is { } line)
        {
            var parts = line.Split(' ');
            var (version, mask) = (int.Parse(parts[0]), int.Parse(parts[1]));
            var code = QrCode.Encode(Convert.FromHexString(parts[2]), version, mask);
            Assert.NotNull(code);
            Assert.Equal((version, mask, parts[3]), (code.Version, code.Mask, Hex(code)));
            seen++;
        }

        Assert.Equal(10, seen);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    public void The_text_is_read_back_and_the_smallest_version_is_taken(int version)
    {
        var most = QrCode.CapacityOf(version);
        var least = version == 1 ? 0 : QrCode.CapacityOf(version - 1) + 1;
        foreach (var length in new[] { least, (least + most) / 2, most })
        {
            var text = string.Concat(Enumerable.Range(0, length).Select(i => (char)('!' + (i * 7 % 90))));
            var code = QrCode.Encode(text);
            Assert.NotNull(code);
            Assert.Equal(version, code.Version);
            Assert.Equal(text, Read(code));
        }
    }

    [Fact]
    public void Other_letters_go_as_utf8() => Assert.Equal("手機遙控 🙂", Read(QrCode.Encode("手機遙控 🙂")!));

    [Fact]
    public void Too_long_a_text_gives_none()
    {
        Assert.NotNull(QrCode.Encode(new string('a', QrCode.MaxBytes)));
        Assert.Null(QrCode.Encode(new string('a', QrCode.MaxBytes + 1)));
    }

    [Fact]
    public void The_mask_is_the_one_with_the_least_penalty()
    {
        var bytes = Encoding.UTF8.GetBytes("https://192.168.1.10:47800/#pair");
        var penalties = Enumerable.Range(0, 8).Select(mask => QrCode.Encode(bytes, 3, mask)!.Penalty()).ToList();
        var code = QrCode.Encode(bytes)!;
        Assert.Equal(penalties.Min(), penalties[code.Mask]);
        Assert.True(penalties.Distinct().Count() > 1);
    }

    [Fact]
    public void Outside_the_code_all_is_light()
    {
        var code = QrCode.Encode("a")!;
        Assert.True(code.IsDark(0, 0));
        Assert.False(code.IsDark(-1, 0) || code.IsDark(0, -1) || code.IsDark(code.Size, 0) || code.IsDark(0, code.Size));
    }

    private static string Hex(QrCode code)
    {
        var bytes = new byte[((code.Size * code.Size) + 7) / 8];
        for (var i = 0; i < code.Size * code.Size; i++)
        {
            if (code.IsDark(i / code.Size, i % code.Size))
            {
                bytes[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>
    /// A small reader of level M codes, written from the standard's side and not from the encoder's: it finds the mask in the
    /// format bits, walks the modules, puts the blocks together, checks that each divides evenly, and reads the bytes.
    /// </summary>
    private static string Read(QrCode code)
    {
        var version = (code.Size - 17) / 4;
        var format = 0;
        foreach (var column in new[] { 0, 1, 2, 3, 4, 5, 7, 8 })
        {
            format = (format << 1) | (code.IsDark(8, column) ? 1 : 0);
        }

        foreach (var row in new[] { 7, 5, 4, 3, 2, 1, 0 })
        {
            format = (format << 1) | (code.IsDark(row, 8) ? 1 : 0);
        }

        format ^= 0b101010000010010;
        Assert.Equal(0, format >> 13); // level M
        var mask = (format >> 10) & 7;

        // Table 9 and annex E, for the versions here: blocks as (count, all, data).
        (int Count, int All, int Data)[][] layouts =
        [
            [(1, 26, 16)], [(1, 44, 28)], [(1, 70, 44)], [(2, 50, 32)], [(2, 67, 43)], [(4, 43, 27)], [(4, 49, 31)],
            [(2, 60, 38), (2, 61, 39)], [(3, 58, 36), (2, 59, 37)], [(4, 69, 43), (1, 70, 44)],
        ];
        int[][] alignment = [[], [6, 18], [6, 22], [6, 26], [6, 30], [6, 34], [6, 22, 38], [6, 24, 42], [6, 26, 46], [6, 28, 50]];

        bool IsData(int row, int column)
        {
            var last = code.Size - 1;
            var finder = (row <= 8 && column <= 8) || (row <= 8 && column >= last - 7) || (row >= last - 7 && column <= 8);
            var versions = version >= 7 && ((row < 6 && column >= last - 10) || (column < 6 && row >= last - 10));
            var aligned = alignment[version - 1].Any(r => alignment[version - 1].Any(c =>
                !((r == 6 && c == 6) || (r == 6 && c == last - 6) || (r == last - 6 && c == 6)) && Math.Abs(row - r) <= 2 && Math.Abs(column - c) <= 2));
            return !finder && !versions && !aligned && row != 6 && column != 6;
        }

        var bits = new List<bool>();
        var upwards = true;
        for (var column = code.Size - 1; column > 0; column -= column == 8 ? 3 : 2, upwards = !upwards)
        {
            foreach (var row in upwards ? Enumerable.Range(0, code.Size).Reverse() : Enumerable.Range(0, code.Size))
            {
                foreach (var c in new[] { column, column - 1 })
                {
                    if (IsData(row, c))
                    {
                        bits.Add(code.IsDark(row, c) ^ QrCode.Turns(mask, row, c));
                    }
                }
            }
        }

        var layout = layouts[version - 1].SelectMany(b => Enumerable.Repeat((b.All, b.Data), b.Count)).ToList();
        Assert.InRange(bits.Count - (layout.Sum(b => b.All) * 8), 0, 7);
        var stream = new Queue<byte>(Enumerable.Range(0, layout.Sum(b => b.All)).Select(i => (byte)Enumerable.Range(0, 8).Aggregate(0, (value, j) => (value << 1) | (bits[(i * 8) + j] ? 1 : 0))));
        var blocks = layout.Select(_ => new List<byte>()).ToList();
        for (var i = 0; i < layout.Max(b => b.Data); i++)
        {
            for (var b = 0; b < layout.Count; b++)
            {
                if (i < layout[b].Data)
                {
                    blocks[b].Add(stream.Dequeue());
                }
            }
        }

        while (stream.Count > 0)
        {
            blocks.ForEach(block => block.Add(stream.Dequeue()));
        }

        // A right block is zero at each of the generator's roots.
        for (var b = 0; b < layout.Count; b++)
        {
            byte root = 1;
            for (var i = 0; i < layout[b].All - layout[b].Data; i++)
            {
                Assert.Equal(0, blocks[b].Aggregate((byte)0, (sum, value) => (byte)(ReedSolomon.Multiply(sum, root) ^ value)));
                root = ReedSolomon.Multiply(root, 2);
            }
        }

        var data = string.Concat(blocks.SelectMany((block, b) => block.Take(layout[b].Data)).Select(value => Convert.ToString(value, 2).PadLeft(8, '0')));
        Assert.Equal("0100", data[..4]);
        var lengthBits = version < 10 ? 8 : 16;
        var length = Convert.ToInt32(data.Substring(4, lengthBits), 2);
        return Encoding.UTF8.GetString([.. Enumerable.Range(0, length).Select(i => Convert.ToByte(data.Substring(4 + lengthBits + (i * 8), 8), 2))]);
    }
}
