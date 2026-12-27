using System.Text;

namespace CareFlow.Domain;

/// <summary>
/// Pure-C# zero-dependency ISO/IEC 18004 QR Code (Byte mode, ECC Level L, Version 1–4) SVG renderer.
/// Generates real scannable SVG QR codes completely offline without external packages or CDNs.
/// </summary>
public static class OfflineQrSvgGenerator
{
    private readonly record struct QrSpec(int Version, int Size, int DataCodewords, int EccCodewords, int[] AlignCenters);

    private static readonly QrSpec[] Specs =
    [
        new(1, 21, 19, 7, []),
        new(2, 25, 34, 10, [6, 18]),
        new(3, 29, 55, 15, [6, 22]),
        new(4, 33, 80, 20, [6, 26])
    ];

    public static string GenerateSvg(string payload, int pixelSize = 180)
    {
        var bytes = Encoding.UTF8.GetBytes(string.IsNullOrEmpty(payload) ? "CAREFLOW" : payload);
        if (bytes.Length > 78) bytes = bytes[..78];

        var spec = Specs.First(s => bytes.Length + 2 <= s.DataCodewords);
        var matrix = EncodeMatrix(bytes, spec);
        int size = spec.Size;
        int quiet = 3;
        int total = size + quiet * 2;

        var sb = new StringBuilder(4096);
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {total} {total}\" width=\"{pixelSize}\" height=\"{pixelSize}\" role=\"img\" aria-label=\"Mã QR tra cứu phiếu hẹn\" shape-rendering=\"crispEdges\">");
        sb.Append($"<rect width=\"{total}\" height=\"{total}\" fill=\"#ffffff\"/>");
        sb.Append("<path fill=\"#0f172a\" d=\"");
        for (int r = 0; r < size; r++)
        {
            for (int c = 0; c < size; c++)
            {
                if (matrix[r, c])
                {
                    sb.Append($"M{c + quiet},{r + quiet}h1v1h-1z");
                }
            }
        }
        sb.Append("\"/></svg>");
        return sb.ToString();
    }

    private static bool[,] EncodeMatrix(byte[] payload, QrSpec spec)
    {
        int size = spec.Size;
        var modules = new bool[size, size];
        var isFunction = new bool[size, size];

        // 1. Function patterns
        DrawFinder(modules, isFunction, 0, 0);
        DrawFinder(modules, isFunction, 0, size - 7);
        DrawFinder(modules, isFunction, size - 7, 0);

        for (int i = 8; i < size - 8; i++)
        {
            SetFunction(modules, isFunction, 6, i, i % 2 == 0);
            SetFunction(modules, isFunction, i, 6, i % 2 == 0);
        }

        if (spec.AlignCenters.Length > 0)
        {
            foreach (int r in spec.AlignCenters)
            {
                foreach (int c in spec.AlignCenters)
                {
                    if (isFunction[r, c]) continue;
                    for (int dr = -2; dr <= 2; dr++)
                    {
                        for (int dc = -2; dc <= 2; dc++)
                        {
                            bool dark = Math.Max(Math.Abs(dr), Math.Abs(dc)) != 1;
                            SetFunction(modules, isFunction, r + dr, c + dc, dark);
                        }
                    }
                }
            }
        }

        // Reserve format info areas & dark module
        for (int i = 0; i <= 8; i++)
        {
            if (i != 6)
            {
                isFunction[8, i] = true;
                isFunction[i, 8] = true;
            }
        }
        for (int i = size - 8; i < size; i++)
        {
            isFunction[8, i] = true;
            isFunction[i, 8] = true;
        }
        SetFunction(modules, isFunction, size - 8, 8, true);

        // 2. Build data + ECC codewords (Byte mode 0100, Level L)
        var bits = new List<bool>(spec.DataCodewords * 8);
        AppendBits(bits, 0b0100, 4);
        AppendBits(bits, payload.Length, 8);
        foreach (byte b in payload) AppendBits(bits, b, 8);

        int capacityBits = spec.DataCodewords * 8;
        int terminator = Math.Min(4, capacityBits - bits.Count);
        AppendBits(bits, 0, terminator);
        while (bits.Count % 8 != 0) bits.Add(false);

        byte[] padBytes = [0xEC, 0x11];
        int padIdx = 0;
        while (bits.Count < capacityBits)
        {
            AppendBits(bits, padBytes[padIdx % 2], 8);
            padIdx++;
        }

        var dataCodewords = new byte[spec.DataCodewords];
        for (int i = 0; i < dataCodewords.Length; i++)
        {
            int val = 0;
            for (int b = 0; b < 8; b++) val = (val << 1) | (bits[i * 8 + b] ? 1 : 0);
            dataCodewords[i] = (byte)val;
        }

        var ecc = ComputeReedSolomon(dataCodewords, spec.EccCodewords);
        var allCodewords = new byte[dataCodewords.Length + ecc.Length];
        Buffer.BlockCopy(dataCodewords, 0, allCodewords, 0, dataCodewords.Length);
        Buffer.BlockCopy(ecc, 0, allCodewords, dataCodewords.Length, ecc.Length);

        // 3. Place data bits in zig-zag order + apply mask 0 ((r + c) % 2 == 0)
        int bitIdx = 0;
        int totalBits = allCodewords.Length * 8;
        bool upward = true;
        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int step = 0; step < size; step++)
            {
                int r = upward ? (size - 1 - step) : step;
                for (int dx = 0; dx < 2; dx++)
                {
                    int c = right - dx;
                    if (isFunction[r, c]) continue;
                    bool bit = false;
                    if (bitIdx < totalBits)
                    {
                        bit = ((allCodewords[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                        bitIdx++;
                    }
                    bool mask = ((r + c) & 1) == 0;
                    modules[r, c] = bit ^ mask;
                }
            }
            upward = !upward;
        }

        // 4. Write format info for ECC Level L (01) + Mask 0 (000) -> 0b01000 => 15-bit BCH + XOR 0x5412 = 0x77C4
        const int formatBits = 0x77C4;
        for (int i = 0; i <= 5; i++) modules[8, i] = ((formatBits >> (14 - i)) & 1) != 0;
        modules[8, 7] = ((formatBits >> 8) & 1) != 0;
        modules[8, 8] = ((formatBits >> 7) & 1) != 0;
        modules[7, 8] = ((formatBits >> 6) & 1) != 0;
        for (int i = 9; i < 15; i++) modules[14 - i, 8] = ((formatBits >> (14 - i)) & 1) != 0;

        for (int i = 0; i < 8; i++) modules[8, size - 1 - i] = ((formatBits >> i) & 1) != 0;
        for (int i = 8; i < 15; i++) modules[size - 15 + i, 8] = ((formatBits >> i) & 1) != 0;

        return modules;
    }

    private static void DrawFinder(bool[,] m, bool[,] fn, int top, int left)
    {
        for (int r = -1; r <= 7; r++)
        {
            for (int c = -1; c <= 7; c++)
            {
                int rr = top + r, cc = left + c;
                if (rr < 0 || cc < 0 || rr >= m.GetLength(0) || cc >= m.GetLength(1)) continue;
                bool dark = r is >= 0 and <= 6 && c is >= 0 and <= 6 &&
                    (r is 0 or 6 || c is 0 or 6 || (r is >= 2 and <= 4 && c is >= 2 and <= 4));
                SetFunction(m, fn, rr, cc, dark);
            }
        }
    }

    private static void SetFunction(bool[,] m, bool[,] fn, int r, int c, bool dark)
    {
        m[r, c] = dark;
        fn[r, c] = true;
    }

    private static void AppendBits(List<bool> bits, int val, int len)
    {
        for (int i = len - 1; i >= 0; i--) bits.Add(((val >> i) & 1) != 0);
    }

    private static byte[] ComputeReedSolomon(byte[] data, int degree)
    {
        var gen = new byte[degree];
        gen[degree - 1] = 1;
        int root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                gen[j] = GfMul(gen[j], (byte)root);
                if (j + 1 < degree) gen[j] ^= gen[j + 1];
            }
            root = GfMul((byte)root, 0x02);
        }

        var rem = new byte[degree];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, degree - 1);
            rem[degree - 1] = 0;
            for (int j = 0; j < degree; j++)
            {
                rem[j] ^= GfMul(gen[j], factor);
            }
        }
        return rem;
    }

    private static byte GfMul(byte x, byte y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }
}
