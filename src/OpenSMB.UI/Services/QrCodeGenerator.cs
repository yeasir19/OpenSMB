using System.Text;
using System.Windows;
using System.Windows.Media;

namespace OpenSMB.UI.Services;

/// <summary>
/// Dependency-free ISO/IEC 18004 QR Code encoder (Byte mode, Error Correction Level M, Versions 1–10)
/// for rendering crisp vector QR matrices in WPF.
/// </summary>
public static class QrCodeGenerator
{
    private readonly record struct VersionSpec(
        int Version,
        int DataCodewords,
        int EcCodewordsPerBlock,
        int Group1Blocks,
        int Group1DataBytes,
        int Group2Blocks,
        int Group2DataBytes,
        int[] AlignmentPositions);

    // ISO/IEC 18004 Error Correction Level M capacity & RS block specs (Versions 1..10)
    private static readonly VersionSpec[] VersionsM =
    {
        new(1,  16,  10, 1, 16, 0,  0, Array.Empty<int>()),
        new(2,  28,  16, 1, 28, 0,  0, new[] { 6, 18 }),
        new(3,  44,  26, 1, 44, 0,  0, new[] { 6, 22 }),
        new(4,  64,  18, 2, 32, 0,  0, new[] { 6, 26 }),
        new(5,  86,  24, 2, 43, 0,  0, new[] { 6, 30 }),
        new(6,  108, 16, 4, 27, 0,  0, new[] { 6, 34 }),
        new(7,  124, 18, 4, 31, 0,  0, new[] { 6, 22, 38 }),
        new(8,  154, 22, 2, 38, 2, 39, new[] { 6, 24, 42 }),
        new(9,  182, 22, 3, 36, 2, 37, new[] { 6, 26, 46 }),
        new(10, 216, 26, 4, 43, 1, 44, new[] { 6, 28, 50 })
    };

    private static readonly byte[] GfExp = new byte[512];
    private static readonly byte[] GfLog = new byte[256];

    static QrCodeGenerator()
    {
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            GfExp[i] = (byte)x;
            GfLog[x] = (byte)i;
            x <<= 1;
            if ((x & 0x100) != 0)
            {
                x ^= 0x11D;
            }
        }

        for (int i = 255; i < 512; i++)
        {
            GfExp[i] = GfExp[i - 255];
        }
    }

    public static bool[,] Encode(string text)
    {
        if (text is null)
        {
            throw new ArgumentNullException(nameof(text));
        }

        var payloadBytes = Encoding.UTF8.GetBytes(text);
        VersionSpec? chosen = null;
        foreach (var spec in VersionsM)
        {
            int countBits = spec.Version <= 9 ? 8 : 16;
            int totalDataBits = 4 + countBits + (payloadBytes.Length * 8);
            if (totalDataBits <= spec.DataCodewords * 8)
            {
                chosen = spec;
                break;
            }
        }

        if (chosen is null)
        {
            throw new ArgumentException($"Payload too long ({payloadBytes.Length} bytes) for QR Versions 1–10 Level M.", nameof(text));
        }

        var specVal = chosen.Value;
        var dataCodewords = BuildDataCodewords(payloadBytes, specVal);
        var finalCodewords = BuildInterleavedCodewords(dataCodewords, specVal);

        int size = 17 + (specVal.Version * 4);
        var modules = new bool[size, size];
        var isFunction = new bool[size, size];

        DrawFunctionPatterns(modules, isFunction, specVal, size);
        DrawCodewords(modules, isFunction, finalCodewords, size);

        int bestMask = 0;
        int bestPenalty = int.MaxValue;
        for (int mask = 0; mask < 8; mask++)
        {
            var candidate = (bool[,])modules.Clone();
            ApplyMask(candidate, isFunction, mask, size);
            DrawFormatInfo(candidate, isFunction, mask, size);
            int penalty = ComputePenaltyScore(candidate, size);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
            }
        }

        ApplyMask(modules, isFunction, bestMask, size);
        DrawFormatInfo(modules, isFunction, bestMask, size);
        return modules;
    }

    public static DrawingImage CreateWpfImage(string text, int quietZoneModules = 4)
    {
        var matrix = Encode(text);
        int size = matrix.GetLength(0);
        int totalSize = size + (quietZoneModules * 2);

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            for (int r = 0; r < size; r++)
            {
                for (int c = 0; c < size; c++)
                {
                    if (!matrix[r, c])
                    {
                        continue;
                    }

                    double x = c + quietZoneModules;
                    double y = r + quietZoneModules;
                    ctx.BeginFigure(new System.Windows.Point(x, y), isFilled: true, isClosed: true);
                    ctx.LineTo(new System.Windows.Point(x + 1, y), isStroked: false, isSmoothJoin: false);
                    ctx.LineTo(new System.Windows.Point(x + 1, y + 1), isStroked: false, isSmoothJoin: false);
                    ctx.LineTo(new System.Windows.Point(x, y + 1), isStroked: false, isSmoothJoin: false);
                }
            }
        }
        geometry.Freeze();

        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(
            System.Windows.Media.Brushes.White,
            null,
            new RectangleGeometry(new Rect(0, 0, totalSize, totalSize))));
        group.Children.Add(new GeometryDrawing(
            System.Windows.Media.Brushes.Black,
            null,
            geometry));
        group.Freeze();

        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    private static byte[] BuildDataCodewords(byte[] payload, VersionSpec spec)
    {
        var bits = new List<int>(spec.DataCodewords * 8);
        AppendBits(bits, 0b0100, 4); // Byte mode
        AppendBits(bits, payload.Length, spec.Version <= 9 ? 8 : 16);
        foreach (byte b in payload)
        {
            AppendBits(bits, b, 8);
        }

        int capacityBits = spec.DataCodewords * 8;
        int terminatorLen = Math.Min(4, capacityBits - bits.Count);
        AppendBits(bits, 0, terminatorLen);

        while (bits.Count % 8 != 0)
        {
            bits.Add(0);
        }

        var bytes = new byte[spec.DataCodewords];
        int written = bits.Count / 8;
        for (int i = 0; i < written; i++)
        {
            int val = 0;
            for (int b = 0; b < 8; b++)
            {
                val = (val << 1) | bits[(i * 8) + b];
            }
            bytes[i] = (byte)val;
        }

        byte[] pad = { 0xEC, 0x11 };
        for (int i = written; i < bytes.Length; i++)
        {
            bytes[i] = pad[(i - written) & 1];
        }

        return bytes;
    }

    private static byte[] BuildInterleavedCodewords(byte[] data, VersionSpec spec)
    {
        int totalBlocks = spec.Group1Blocks + spec.Group2Blocks;
        var dataBlocks = new byte[totalBlocks][];
        var ecBlocks = new byte[totalBlocks][];
        var generator = ComputeReedSolomonGenerator(spec.EcCodewordsPerBlock);

        int offset = 0;
        for (int i = 0; i < totalBlocks; i++)
        {
            int blockDataLen = i < spec.Group1Blocks ? spec.Group1DataBytes : spec.Group2DataBytes;
            var block = new byte[blockDataLen];
            Array.Copy(data, offset, block, 0, blockDataLen);
            offset += blockDataLen;

            dataBlocks[i] = block;
            ecBlocks[i] = ComputeReedSolomonRemainder(block, generator);
        }

        var result = new List<byte>(data.Length + (totalBlocks * spec.EcCodewordsPerBlock));
        int maxDataLen = Math.Max(spec.Group1DataBytes, spec.Group2DataBytes);
        for (int col = 0; col < maxDataLen; col++)
        {
            for (int b = 0; b < totalBlocks; b++)
            {
                if (col < dataBlocks[b].Length)
                {
                    result.Add(dataBlocks[b][col]);
                }
            }
        }

        for (int col = 0; col < spec.EcCodewordsPerBlock; col++)
        {
            for (int b = 0; b < totalBlocks; b++)
            {
                result.Add(ecBlocks[b][col]);
            }
        }

        return result.ToArray();
    }

    private static byte[] ComputeReedSolomonGenerator(int degree)
    {
        var poly = new byte[degree];
        poly[degree - 1] = 1;
        byte root = 1;

        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                poly[j] = GfMultiply(poly[j], root);
                if (j + 1 < degree)
                {
                    poly[j] ^= poly[j + 1];
                }
            }
            root = GfMultiply(root, 0x02);
        }

        return poly;
    }

    private static byte[] ComputeReedSolomonRemainder(byte[] data, byte[] generator)
    {
        var rem = new byte[generator.Length];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, rem.Length - 1);
            rem[^1] = 0;
            for (int i = 0; i < generator.Length; i++)
            {
                rem[i] ^= GfMultiply(generator[i], factor);
            }
        }
        return rem;
    }

    private static byte GfMultiply(byte a, byte b) =>
        (a == 0 || b == 0) ? (byte)0 : GfExp[GfLog[a] + GfLog[b]];

    private static void DrawFunctionPatterns(bool[,] modules, bool[,] isFunction, VersionSpec spec, int size)
    {
        // Timing patterns
        for (int i = 0; i < size; i++)
        {
            SetFunctionModule(modules, isFunction, 6, i, i % 2 == 0);
            SetFunctionModule(modules, isFunction, i, 6, i % 2 == 0);
        }

        // Finder patterns + separators
        DrawFinderPattern(modules, isFunction, 3, 3, size);
        DrawFinderPattern(modules, isFunction, 3, size - 4, size);
        DrawFinderPattern(modules, isFunction, size - 4, 3, size);

        // Alignment patterns
        int n = spec.AlignmentPositions.Length;
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
            {
                if ((i == 0 && j == 0) ||
                    (i == 0 && j == n - 1) ||
                    (i == n - 1 && j == 0))
                {
                    continue;
                }

                DrawAlignmentPattern(modules, isFunction, spec.AlignmentPositions[i], spec.AlignmentPositions[j]);
            }
        }

        // Format info placeholders + dark module
        for (int i = 0; i <= 8; i++)
        {
            if (i != 6)
            {
                SetFunctionModule(modules, isFunction, 8, i, false);
                SetFunctionModule(modules, isFunction, i, 8, false);
            }
            if (i < 8)
            {
                SetFunctionModule(modules, isFunction, 8, size - 1 - i, false);
                SetFunctionModule(modules, isFunction, size - 1 - i, 8, false);
            }
        }
        SetFunctionModule(modules, isFunction, size - 8, 8, true);

        // Version info (Versions 7+)
        if (spec.Version >= 7)
        {
            int versionBits = ComputeVersionInfoBits(spec.Version);
            for (int i = 0; i < 18; i++)
            {
                bool bit = ((versionBits >> i) & 1) != 0;
                int a = size - 11 + (i % 3);
                int b = i / 3;
                SetFunctionModule(modules, isFunction, a, b, bit);
                SetFunctionModule(modules, isFunction, b, a, bit);
            }
        }
    }

    private static void DrawFinderPattern(bool[,] modules, bool[,] isFunction, int centerR, int centerC, int size)
    {
        for (int dr = -4; dr <= 4; dr++)
        {
            for (int dc = -4; dc <= 4; dc++)
            {
                int r = centerR + dr;
                int c = centerC + dc;
                if (r < 0 || r >= size || c < 0 || c >= size)
                {
                    continue;
                }

                int dist = Math.Max(Math.Abs(dr), Math.Abs(dc));
                bool dark = dist != 2 && dist != 4;
                SetFunctionModule(modules, isFunction, r, c, dark);
            }
        }
    }

    private static void DrawAlignmentPattern(bool[,] modules, bool[,] isFunction, int centerR, int centerC)
    {
        for (int dr = -2; dr <= 2; dr++)
        {
            for (int dc = -2; dc <= 2; dc++)
            {
                int dist = Math.Max(Math.Abs(dr), Math.Abs(dc));
                SetFunctionModule(modules, isFunction, centerR + dr, centerC + dc, dist != 1);
            }
        }
    }

    private static void DrawCodewords(bool[,] modules, bool[,] isFunction, byte[] data, int size)
    {
        int bitIndex = 0;
        int totalBits = data.Length * 8;
        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
            {
                right = 5;
            }

            for (int vert = 0; vert < size; vert++)
            {
                bool upward = ((right + 1) & 2) == 0;
                int r = upward ? (size - 1 - vert) : vert;
                for (int j = 0; j < 2; j++)
                {
                    int c = right - j;
                    if (!isFunction[r, c] && bitIndex < totalBits)
                    {
                        bool dark = ((data[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
                        modules[r, c] = dark;
                        bitIndex++;
                    }
                }
            }
        }
    }

    private static void ApplyMask(bool[,] modules, bool[,] isFunction, int mask, int size)
    {
        for (int r = 0; r < size; r++)
        {
            for (int c = 0; c < size; c++)
            {
                if (isFunction[r, c])
                {
                    continue;
                }

                bool invert = mask switch
                {
                    0 => (r + c) % 2 == 0,
                    1 => r % 2 == 0,
                    2 => c % 3 == 0,
                    3 => (r + c) % 3 == 0,
                    4 => ((r / 2) + (c / 3)) % 2 == 0,
                    5 => ((r * c) % 2) + ((r * c) % 3) == 0,
                    6 => (((r * c) % 2) + ((r * c) % 3)) % 2 == 0,
                    7 => (((r + c) % 2) + ((r * c) % 3)) % 2 == 0,
                    _ => false
                };

                if (invert)
                {
                    modules[r, c] = !modules[r, c];
                }
            }
        }
    }

    private static void DrawFormatInfo(bool[,] modules, bool[,] isFunction, int mask, int size)
    {
        int bits = ComputeFormatInfoBits(mask);

        // Copy 1 (top-left finder: bit 0 LSB at (0,8) around to bit 14 MSB at (8,0))
        for (int i = 0; i <= 5; i++)
        {
            SetFunctionModule(modules, isFunction, i, 8, ((bits >> i) & 1) != 0);
        }
        SetFunctionModule(modules, isFunction, 7, 8, ((bits >> 6) & 1) != 0);
        SetFunctionModule(modules, isFunction, 8, 8, ((bits >> 7) & 1) != 0);
        SetFunctionModule(modules, isFunction, 8, 7, ((bits >> 8) & 1) != 0);
        for (int i = 9; i < 15; i++)
        {
            SetFunctionModule(modules, isFunction, 8, 14 - i, ((bits >> i) & 1) != 0);
        }

        // Copy 2 (top-right (8, size-1..size-8) for bits 0..7, bottom-left (size-7..size-1, 8) for bits 8..14)
        for (int i = 0; i < 8; i++)
        {
            SetFunctionModule(modules, isFunction, 8, size - 1 - i, ((bits >> i) & 1) != 0);
        }
        for (int i = 8; i < 15; i++)
        {
            SetFunctionModule(modules, isFunction, size - 15 + i, 8, ((bits >> i) & 1) != 0);
        }
    }

    private static int ComputeFormatInfoBits(int mask)
    {
        // EC Level M = 00
        int data = mask & 0b111;
        int rem = data << 10;
        for (int i = 14; i >= 10; i--)
        {
            if (((rem >> i) & 1) != 0)
            {
                rem ^= 0x537 << (i - 10);
            }
        }
        return ((data << 10) | rem) ^ 0x5412;
    }

    private static int ComputeVersionInfoBits(int version)
    {
        int rem = version << 12;
        for (int i = 17; i >= 12; i--)
        {
            if (((rem >> i) & 1) != 0)
            {
                rem ^= 0x1F25 << (i - 12);
            }
        }
        return (version << 12) | rem;
    }

    private static int ComputePenaltyScore(bool[,] modules, int size)
    {
        int score = 0;

        // N1: 5+ consecutive same-color modules in row/col
        for (int r = 0; r < size; r++)
        {
            int runLen = 1;
            for (int c = 1; c < size; c++)
            {
                if (modules[r, c] == modules[r, c - 1])
                {
                    runLen++;
                }
                else
                {
                    if (runLen >= 5) score += 3 + (runLen - 5);
                    runLen = 1;
                }
            }
            if (runLen >= 5) score += 3 + (runLen - 5);
        }

        for (int c = 0; c < size; c++)
        {
            int runLen = 1;
            for (int r = 1; r < size; r++)
            {
                if (modules[r, c] == modules[r - 1, c])
                {
                    runLen++;
                }
                else
                {
                    if (runLen >= 5) score += 3 + (runLen - 5);
                    runLen = 1;
                }
            }
            if (runLen >= 5) score += 3 + (runLen - 5);
        }

        // N2: 2x2 blocks of same color
        for (int r = 0; r < size - 1; r++)
        {
            for (int c = 0; c < size - 1; c++)
            {
                bool color = modules[r, c];
                if (modules[r, c + 1] == color &&
                    modules[r + 1, c] == color &&
                    modules[r + 1, c + 1] == color)
                {
                    score += 3;
                }
            }
        }

        // N3: finder-like 1:1:3:1:1 + 4 light patterns
        for (int r = 0; r < size; r++)
        {
            for (int c = 0; c <= size - 11; c++)
            {
                if (HasFinderLikeRunRow(modules, r, c))
                {
                    score += 40;
                }
            }
        }
        for (int c = 0; c < size; c++)
        {
            for (int r = 0; r <= size - 11; r++)
            {
                if (HasFinderLikeRunCol(modules, r, c))
                {
                    score += 40;
                }
            }
        }

        // N4: dark module balance
        int darkCount = 0;
        for (int r = 0; r < size; r++)
        {
            for (int c = 0; c < size; c++)
            {
                if (modules[r, c]) darkCount++;
            }
        }

        int total = size * size;
        int percentDeviation = Math.Abs((darkCount * 200 / total) - 100) / 5;
        score += percentDeviation * 10;

        return score;
    }

    private static bool HasFinderLikeRunRow(bool[,] m, int r, int c)
    {
        bool a = m[r, c] && !m[r, c + 1] && m[r, c + 2] && m[r, c + 3] && m[r, c + 4] && !m[r, c + 5] && m[r, c + 6] &&
                 !m[r, c + 7] && !m[r, c + 8] && !m[r, c + 9] && !m[r, c + 10];
        bool b = !m[r, c] && !m[r, c + 1] && !m[r, c + 2] && !m[r, c + 3] &&
                 m[r, c + 4] && !m[r, c + 5] && m[r, c + 6] && m[r, c + 7] && m[r, c + 8] && !m[r, c + 9] && m[r, c + 10];
        return a || b;
    }

    private static bool HasFinderLikeRunCol(bool[,] m, int r, int c)
    {
        bool a = m[r, c] && !m[r + 1, c] && m[r + 2, c] && m[r + 3, c] && m[r + 4, c] && !m[r + 5, c] && m[r + 6, c] &&
                 !m[r + 7, c] && !m[r + 8, c] && !m[r + 9, c] && !m[r + 10, c];
        bool b = !m[r, c] && !m[r + 1, c] && !m[r + 2, c] && !m[r + 3, c] &&
                 m[r + 4, c] && !m[r + 5, c] && m[r + 6, c] && m[r + 7, c] && m[r + 8, c] && !m[r + 9, c] && m[r + 10, c];
        return a || b;
    }

    private static void SetFunctionModule(bool[,] modules, bool[,] isFunction, int r, int c, bool dark)
    {
        modules[r, c] = dark;
        isFunction[r, c] = true;
    }

    private static void AppendBits(List<int> bits, int value, int length)
    {
        for (int i = length - 1; i >= 0; i--)
        {
            bits.Add((value >> i) & 1);
        }
    }
}
