using System.Buffers.Binary;
using System.IO.Compression;

namespace DexHub.Core.Emulation;

/// <summary>Kleiner PNG-Schreiber für Spielbilder (BGRA, ohne Transparenz) – ohne zusätzliche Bibliothek.</summary>
public static class MiniPng
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static void Write(string path, ReadOnlySpan<uint> pixels, int width, int height)
    {
        using var file = File.Create(path);
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; // Bit pro Kanal
        header[9] = 2; // RGB
        Chunk(file, "IHDR", header);

        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var row = new byte[1 + width * 3]; // erstes Byte 0 = kein Filter
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    uint p = pixels[y * width + x];
                    row[1 + x * 3] = (byte)(p >> 16);
                    row[2 + x * 3] = (byte)(p >> 8);
                    row[3 + x * 3] = (byte)p;
                }
                zlib.Write(row);
            }
        }
        Chunk(file, "IDAT", packed.ToArray());
        Chunk(file, "IEND", []);
    }

    /// <summary>Verkleinert auf höchstens <paramref name="maxWidth"/> Pixel Breite (Mittelwert aus bis zu 2x2 Proben je Block).</summary>
    public static (uint[] Pixels, int Width, int Height) Shrink(ReadOnlySpan<uint> pixels, int width, int height, int maxWidth)
    {
        int f = Math.Max(1, (width + maxWidth - 1) / maxWidth);
        int w = width / f, h = height / f;
        int step = Math.Max(1, (f + 1) / 2); // nicht den ganzen Block lesen: läuft im Emulator-Thread
        var result = new uint[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                uint r = 0, g = 0, b = 0, n = 0;
                for (int dy = 0; dy < f; dy += step)
                    for (int dx = 0; dx < f; dx += step)
                    {
                        uint p = pixels[(y * f + dy) * width + x * f + dx];
                        r += (p >> 16) & 0xFF; g += (p >> 8) & 0xFF; b += p & 0xFF; n++;
                    }
                result[y * w + x] = 0xFF000000 | (r / n << 16) | (g / n << 8) | b / n;
            }
        return (result, w, h);
    }

    /// <summary>false bei (fast) einfarbigen Bildern wie einer Schwarzblende, auch wenn sie noch nicht ganz schwarz ist.</summary>
    public static bool ShowsSomething(ReadOnlySpan<uint> pixels)
    {
        uint low = 255, high = 0;
        foreach (uint p in pixels)
        {
            uint green = (p >> 8) & 0xFF, bright = (((p >> 16) & 0xFF) + 2 * green + (p & 0xFF)) / 4;
            low = Math.Min(low, bright);
            high = Math.Max(high, bright);
            if (high >= low + 48) return true;
        }
        return false;
    }

    private static void Chunk(Stream output, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        output.Write(number);
        var name = System.Text.Encoding.ASCII.GetBytes(type);
        output.Write(name);
        output.Write(data);
        uint crc = 0xFFFFFFFF;
        foreach (var b in name) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
        output.Write(number);
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
