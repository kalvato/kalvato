using System.Globalization;
using System.Text;

namespace Kalvato.Identity;

/// <summary>Draws a QR code for a short text, as described in ISO/IEC 18004. It uses bytes and error correction level M.</summary>
internal static class QrCode
{
    // The number of error correction bytes in a block, and the number of blocks, by version.
    private static readonly int[] CheckBytes = [0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26];
    private static readonly int[] Blocks = [0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16];

    /// <summary>Returns the path of an SVG in which every module is one unit wide, and the width.</summary>
    public static (string Path, int Size) Draw(string text)
    {
        var modules = Create(Encoding.UTF8.GetBytes(text));
        var size = modules.GetLength(0);
        var path = new StringBuilder();
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var start = x;
                while (x < size && modules[x, y])
                {
                    x++;
                }

                if (x > start)
                {
                    path.Append(CultureInfo.InvariantCulture, $"M{start} {y}h{x - start}v1h-{x - start}z");
                }
            }
        }

        return (path.ToString(), size);
    }

    internal static bool[,] Create(byte[] data)
    {
        var version = Enumerable.Range(1, 20).FirstOrDefault(version => 4 + LengthBits(version) + (data.Length * 8) <= DataBytes(version) * 8);
        if (version == 0)
        {
            throw new ArgumentException("The text is too long for a QR code.", nameof(data));
        }

        var bytes = AddChecks(Pack(data, version), version);
        bool[,]? best = null;
        var lowest = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            var modules = Place(bytes, version, mask);
            if (Penalty(modules) is var penalty && penalty < lowest)
            {
                (best, lowest) = (modules, penalty);
            }
        }

        return best!;
    }

    private static int LengthBits(int version) => version < 10 ? 8 : 16;

    private static int AllBytes(int version)
    {
        var bits = (((16 * version) + 128) * version) + 64;
        if (version >= 2)
        {
            var marks = (version / 7) + 2;
            bits -= (((25 * marks) - 10) * marks) - 55;
            bits -= version >= 7 ? 36 : 0;
        }

        return bits / 8;
    }

    private static int DataBytes(int version) => AllBytes(version) - (CheckBytes[version] * Blocks[version]);

    private static byte[] Pack(byte[] data, int version)
    {
        var bits = new List<bool>();
        void Add(int value, int count)
        {
            for (var index = count - 1; index >= 0; index--)
            {
                bits.Add(((value >> index) & 1) != 0);
            }
        }

        Add(4, 4);
        Add(data.Length, LengthBits(version));
        foreach (var item in data)
        {
            Add(item, 8);
        }

        var room = DataBytes(version) * 8;
        Add(0, Math.Min(4, room - bits.Count));
        Add(0, (8 - (bits.Count % 8)) % 8);
        for (var filler = 0xEC; bits.Count < room; filler ^= 0xEC ^ 0x11)
        {
            Add(filler, 8);
        }

        return [.. bits.Chunk(8).Select(chunk => (byte)chunk.Aggregate(0, (sum, bit) => (sum << 1) | (bit ? 1 : 0)))];
    }

    /// <summary>Splits the data into blocks, adds the Reed-Solomon bytes of each one, and mixes the blocks.</summary>
    private static byte[] AddChecks(byte[] data, int version)
    {
        var (count, checks, all) = (Blocks[version], CheckBytes[version], AllBytes(version));
        var divisor = Divisor(checks);
        var shortBlocks = count - (all % count);
        var shortLength = (all / count) - checks;
        var blocks = new List<(byte[] Data, byte[] Checks)>();
        for (int index = 0, at = 0; index < count; index++)
        {
            var block = data[at..(at += shortLength + (index < shortBlocks ? 0 : 1))];
            blocks.Add((block, Remainder(block, divisor)));
        }

        var result = new List<byte>(all);
        for (var index = 0; index <= shortLength; index++)
        {
            result.AddRange(blocks.Where(block => index < block.Data.Length).Select(block => block.Data[index]));
        }

        for (var index = 0; index < checks; index++)
        {
            result.AddRange(blocks.Select(block => block.Checks[index]));
        }

        return [.. result];
    }

    private static byte[] Divisor(int degree)
    {
        var result = new byte[degree];
        result[^1] = 1;
        byte root = 1;
        for (var step = 0; step < degree; step++)
        {
            for (var index = 0; index < degree; index++)
            {
                result[index] = (byte)(Multiply(result[index], root) ^ (index + 1 < degree ? result[index + 1] : 0));
            }

            root = Multiply(root, 2);
        }

        return result;
    }

    private static byte[] Remainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var item in data)
        {
            var factor = (byte)(item ^ result[0]);
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (var index = 0; index < result.Length; index++)
            {
                result[index] ^= Multiply(divisor[index], factor);
            }
        }

        return result;
    }

    private static byte Multiply(byte a, byte b)
    {
        var result = 0;
        for (var index = 7; index >= 0; index--)
        {
            result = (result << 1) ^ ((result >> 7) * 0x11D);
            result ^= ((b >> index) & 1) * a;
        }

        return (byte)result;
    }

    private static bool[,] Place(byte[] bytes, int version, int mask)
    {
        var size = (version * 4) + 17;
        var (modules, isFixed) = (new bool[size, size], new bool[size, size]);
        void Set(int x, int y, bool dark) => (modules[x, y], isFixed[x, y]) = (dark, true);

        for (var index = 0; index < size; index++)
        {
            Set(6, index, index % 2 == 0);
            Set(index, 6, index % 2 == 0);
        }

        foreach (var (centerX, centerY) in new[] { (3, 3), (size - 4, 3), (3, size - 4) })
        {
            for (var y = Math.Max(0, centerY - 4); y <= Math.Min(size - 1, centerY + 4); y++)
            {
                for (var x = Math.Max(0, centerX - 4); x <= Math.Min(size - 1, centerX + 4); x++)
                {
                    Set(x, y, Math.Max(Math.Abs(x - centerX), Math.Abs(y - centerY)) is not (2 or 4));
                }
            }
        }

        var marks = Marks(version, size);
        foreach (var centerY in marks)
        {
            foreach (var centerX in marks)
            {
                if ((centerX, centerY) is (6, 6) || (centerX == 6 && centerY == size - 7) || (centerX == size - 7 && centerY == 6))
                {
                    continue;
                }

                for (var y = -2; y <= 2; y++)
                {
                    for (var x = -2; x <= 2; x++)
                    {
                        Set(centerX + x, centerY + y, Math.Max(Math.Abs(x), Math.Abs(y)) != 1);
                    }
                }
            }
        }

        // Level M is written as zero, so only the mask is left.
        var format = mask << 10;
        for (var index = 4; index >= 0; index--)
        {
            format ^= ((format >> (index + 10)) & 1) * (0x537 << index);
        }

        format = ((mask << 10) | format) ^ 0x5412;
        bool Format(int index) => ((format >> index) & 1) != 0;
        for (var index = 0; index < 15; index++)
        {
            Set(index < 8 ? 8 : index == 8 ? 7 : 14 - index, index < 6 ? index : index < 8 ? index + 1 : 8, Format(index));
            Set(index < 8 ? size - 1 - index : 8, index < 8 ? 8 : size - 15 + index, Format(index));
        }

        Set(8, size - 8, true);
        if (version >= 7)
        {
            var rest = version << 12;
            for (var index = 5; index >= 0; index--)
            {
                rest ^= ((rest >> (index + 12)) & 1) * (0x1F25 << index);
            }

            var bits = (version << 12) | rest;
            for (var index = 0; index < 18; index++)
            {
                var dark = ((bits >> index) & 1) != 0;
                Set(size - 11 + (index % 3), index / 3, dark);
                Set(index / 3, size - 11 + (index % 3), dark);
            }
        }

        var next = 0;
        for (var right = size - 1; right >= 1; right -= 2)
        {
            right -= right == 6 ? 1 : 0;
            for (var step = 0; step < size; step++)
            {
                var y = ((right + 1) & 2) == 0 ? size - 1 - step : step;
                foreach (var x in new[] { right, right - 1 })
                {
                    if (isFixed[x, y])
                    {
                        continue;
                    }

                    var dark = next < bytes.Length * 8 && ((bytes[next / 8] >> (7 - (next % 8))) & 1) != 0;
                    modules[x, y] = dark ^ Hits(mask, x, y);
                    next++;
                }
            }
        }

        return modules;
    }

    private static int[] Marks(int version, int size)
    {
        if (version == 1)
        {
            return [];
        }

        var count = (version / 7) + 2;
        var step = ((version * 8) + (count * 3) + 5) / ((count * 4) - 4) * 2;
        return [6, .. Enumerable.Range(0, count - 1).Select(index => size - 7 - (index * step))];
    }

    private static bool Hits(int mask, int x, int y) => mask switch
    {
        0 => (x + y) % 2 == 0,
        1 => y % 2 == 0,
        2 => x % 3 == 0,
        3 => (x + y) % 3 == 0,
        4 => ((x / 3) + (y / 2)) % 2 == 0,
        5 => (x * y % 2) + (x * y % 3) == 0,
        6 => ((x * y % 2) + (x * y % 3)) % 2 == 0,
        _ => (((x + y) % 2) + (x * y % 3)) % 2 == 0,
    };

    /// <summary>Counts what makes a code hard to read: long runs, blocks, shapes like the corners, and too much of one color.</summary>
    private static int Penalty(bool[,] modules)
    {
        var size = modules.GetLength(0);
        var (result, dark) = (0, 0);
        for (var a = 0; a < size; a++)
        {
            foreach (var isRow in new[] { true, false })
            {
                var (run, history) = (0, 0);
                bool? last = null;
                for (var b = 0; b < size; b++)
                {
                    var module = isRow ? modules[b, a] : modules[a, b];
                    run = module == last ? run + 1 : 1;
                    last = module;
                    result += run == 5 ? 3 : run > 5 ? 1 : 0;
                    history = ((history << 1) | (module ? 1 : 0)) & 0x7FF;
                    result += b >= 10 && history is 0x5D0 or 0x05D ? 40 : 0;
                }
            }

            for (var b = 0; b < size; b++)
            {
                dark += modules[a, b] ? 1 : 0;
                result += a > 0 && b > 0 && modules[a, b] == modules[a - 1, b] && modules[a, b] == modules[a, b - 1] && modules[a, b] == modules[a - 1, b - 1] ? 3 : 0;
            }
        }

        return result + (Math.Abs((dark * 20) - (size * size * 10)) / (size * size) * 10);
    }
}
