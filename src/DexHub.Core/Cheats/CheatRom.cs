using System.Buffers.Binary;
using System.Text;
using DexHub.Core.Models;

namespace DexHub.Core.Cheats;

/// <summary>Kennung eines Spiels, so wie sie in der Cheat-Sammlung steht (Konsole, Kennung, Revision).</summary>
public readonly record struct CheatRomId(string Console, string Id, string Revision)
{
    /// <summary>null, wenn die Datei nicht lesbar ist oder keine Kennung hat.</summary>
    public static CheatRomId? Read(string path, Platform platform)
    {
        try
        {
            using var file = File.OpenRead(path);
            return platform switch
            {
                Platform.GameBoy or Platform.GameBoyColor => GameBoy(file),
                Platform.GameBoyAdvance => Simple("gba", file, 0xAC, 4, 0xBC),
                Platform.NintendoDS => Simple("nds", file, 0x0C, 4, 0x1E),
                Platform.Nintendo64 => Nintendo64(file),
                Platform.GameCube or Platform.Wii => Disc(file),
                Platform.Nintendo3DS => Nintendo3DS(file),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static byte[] Bytes(Stream file, long offset, int count)
    {
        if (offset < 0 || offset + count > file.Length) throw new EndOfStreamException();
        file.Seek(offset, SeekOrigin.Begin);
        var buffer = new byte[count];
        file.ReadExactly(buffer);
        return buffer;
    }

    private static string Text(byte[] data) => Encoding.ASCII.GetString(data).TrimEnd('\0', ' ');

    private static CheatRomId Simple(string console, Stream file, int idOffset, int length, int revisionOffset) =>
        new(console, Text(Bytes(file, idOffset, length)), Bytes(file, revisionOffset, 1)[0].ToString());

    /// <summary>Spiele ab 1999 haben am Ende des Titels eine vierstellige Kennung.</summary>
    private static CheatRomId GameBoy(Stream file) =>
        new("gb", Text(Bytes(file, 0x13F, 4)), Bytes(file, 0x14C, 1)[0].ToString());

    private static CheatRomId Nintendo64(Stream file)
    {
        var header = Bytes(file, 0, 0x40);
        if (header[0] == 0x37)
            for (int i = 0; i < header.Length; i += 2) Array.Reverse(header, i, 2);
        else if (header[0] == 0x40)
            for (int i = 0; i < header.Length; i += 4) Array.Reverse(header, i, 4);
        return new("n64", Text(header[0x20..0x34]).ToUpperInvariant() + ":" + (char)header[0x3E], header[0x3F].ToString());
    }

    private static CheatRomId Disc(Stream file)
    {
        // Gepackte Formate: RVZ/WIA hat eine Kopie des Disc-Kopfs bei 0x58, CISO beginnt bei 0x8000, WBFS bei 0x200
        int start = Encoding.ASCII.GetString(Bytes(file, 0, 4)) switch
        {
            "RVZ\x01" or "WIA\x01" => 0x58,
            "CISO" => 0x8000,
            "WBFS" => 0x200,
            _ => 0,
        };
        return new("gcn", Text(Bytes(file, start, 6)), Bytes(file, start + 7, 1)[0].ToString());
    }

    private static CheatRomId? Nintendo3DS(Stream file)
    {
        ulong? id = null;
        switch (Encoding.ASCII.GetString(Bytes(file, 0x100, 4)))
        {
            case "NCSD": id = BinaryPrimitives.ReadUInt64LittleEndian(Bytes(file, 0x108, 8)); break;
            case "NCCH": id = BinaryPrimitives.ReadUInt64LittleEndian(Bytes(file, 0x118, 8)); break;
            default: // CIA: Kopf, Zertifikate, Ticket, dann die Titelbeschreibung (TMD), alles auf 64 Byte ausgerichtet
                var h = Bytes(file, 0, 0x20);
                if (BinaryPrimitives.ReadUInt32LittleEndian(h) != 0x2020) return null;
                static long Align(uint v) => (v + 63L) & ~63L;
                long tmd = Align(0x2020) + Align(BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(8))) + Align(BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(12)));
                int signature = BinaryPrimitives.ReadUInt32BigEndian(Bytes(file, tmd, 4)) switch { 0x10003 => 0x240, 0x10004 => 0x140, 0x10005 => 0x80, _ => 0 };
                if (signature == 0) return null;
                id = BinaryPrimitives.ReadUInt64BigEndian(Bytes(file, tmd + signature + 0x4C, 8));
                break;
        }
        return new("3ds", id.Value.ToString("X16"), "0");
    }
}
