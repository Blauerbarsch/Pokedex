using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using DexHub.Core.Cheats;
using DexHub.Core.Emulation;
using DexHub.Core.Libretro;
using DexHub.Core.Models;
using Xunit;

namespace DexHub.Core.Tests;

public sealed class CheatTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dexhub-test").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>Speicher und Cheat-Aufrufe eines gedachten Cores.</summary>
    private sealed class FakeCore : ICheatCore
    {
        public readonly SortedDictionary<ulong, byte[]> Regions = [];
        public readonly List<string> Calls = [];
        public byte[] Save = [];
        public Span<byte> SaveRam => Save;

        private Span<byte> At(ulong address, int length)
        {
            foreach (var (start, data) in Regions)
                if (address >= start && address + (ulong)length <= start + (ulong)data.Length) return data.AsSpan((int)(address - start), length);
            return default;
        }

        public bool ReadAddress(ulong address, Span<byte> destination)
        {
            var m = At(address, destination.Length);
            if (m.IsEmpty) return false;
            m.CopyTo(destination);
            return true;
        }

        public bool WriteAddress(ulong address, ReadOnlySpan<byte> source)
        {
            var m = At(address, source.Length);
            if (m.IsEmpty) return false;
            source.CopyTo(m);
            return true;
        }

        public void CheatReset() => Calls.Add("reset");
        public void CheatSet(uint index, bool enabled, string code) => Calls.Add($"{index}:{enabled}:{code}");
        public byte[] Bytes(ulong address, int count) => At(address, count).ToArray();
    }

    private static string Table(string name)
    {
        using var zip = CheatCatalog.OpenZip();
        return CheatCatalog.ReadText(zip, name);
    }

    // ---------- Gen 1 und 2: Adressen finden ----------

    /// <summary>ROM, die jede Adresse so oft anspricht wie das Original, aber verschoben – wie in einer anderen Sprache.</summary>
    private static byte[] RomWithShift(string table, int shift, bool thinned = false)
    {
        byte[] opcodes = [0xFA, 0xEA, 0x21, 0x11, 0x01];
        var rom = new byte[0x100000];
        var random = new Random(1);
        random.NextBytes(rom); // der Rest ist Grafik und Text: zufällige Treffer dürfen nicht stören
        int o = 0x4000;
        foreach (var line in Table(table).Split('\n'))
        {
            var p = line.Split('\t');
            if (p.Length != 7) continue;
            int address = int.Parse(p[1], NumberStyles.HexNumber) + shift;
            for (int k = 0; k < 5; k++)
                for (int n = int.Parse(p[2 + k]); n > 0; n--)
                {
                    if (thinned && random.Next(5) == 0) continue; // nicht jede Stelle gibt es in jeder Fassung
                    (rom[o], rom[o + 1], rom[o + 2]) = (opcodes[k], (byte)address, (byte)(address >> 8));
                    o += 3;
                }
        }
        return rom;
    }

    [Theory]
    [InlineData("adressen/rot.tsv", "wPlayerMoney", 0xD347)]
    [InlineData("adressen/gelb.tsv", "wObtainedBadges", 0xD355)]
    [InlineData("adressen/gold.tsv", "wMoney", 0xD573)]
    [InlineData("adressen/kristall.tsv", "wTileDown", 0xC2FA)]
    public void FindetVerschobeneAdressenWieder(string table, string variable, int original)
    {
        foreach (int shift in new[] { 0, 5, -3 })
            Assert.Equal(original + shift, new GameBoyAddressFinder(RomWithShift(table, shift, thinned: true), Table(table)).Find(variable));
    }

    [Theory]
    [InlineData("adressen/rot.tsv")]
    [InlineData("adressen/gelb.tsv")]
    [InlineData("adressen/gold.tsv")]
    [InlineData("adressen/kristall.tsv")]
    public void JedeAdresseStimmtOderFehlt(string table)
    {
        var finder = new GameBoyAddressFinder(RomWithShift(table, 5, thinned: true), Table(table));
        var names = Table(table).Split('\n').Select(l => l.Split('\t')).Where(p => p.Length == 2 && p[0].Length > 0).ToList();
        int found = 0;
        foreach (var p in names)
            if (finder.Find(p[0]) is { } address)
            {
                found++;
                Assert.Equal(int.Parse(p[1], NumberStyles.HexNumber) + 5, address);
            }
        Assert.True(found >= names.Count - 1, $"nur {found} von {names.Count} gefunden");
    }

    [Fact]
    public void FremdesSpielBekommtKeineAdresse()
    {
        var rom = new byte[0x100000];
        new Random(2).NextBytes(rom);
        Assert.Null(new GameBoyAddressFinder(rom, Table("adressen/rot.tsv")).Find("wPlayerMoney"));
        // Gold mit den Adressen von Kristall: ähnliches Programm, andere Lage
        Assert.Null(new GameBoyAddressFinder(RomWithShift("adressen/gold.tsv", 0), Table("adressen/kristall.tsv")).Find("wMoney"));
    }

    [Fact]
    public void ItemKommtInDenBeutelUndVolleTascheBleibt()
    {
        var core = new FakeCore { Regions = { [0xC000] = new byte[0x2000] } };
        core.WriteAddress(0xD31D, [1, 4, 5, 0xFF]);
        Assert.Null(GameBoyCheats.GiveItem(core, 0xD31D, 20, 1, 99));
        Assert.Equal(new byte[] { 2, 4, 5, 1, 99, 0xFF }, core.Bytes(0xD31D, 6));
        Assert.Null(GameBoyCheats.GiveItem(core, 0xD31D, 20, 4, 99)); // schon da: nur die Menge
        Assert.Equal(new byte[] { 2, 4, 99, 1, 99, 0xFF }, core.Bytes(0xD31D, 6));

        core.WriteAddress(0xD31D, [20]);
        core.WriteAddress(0xD31D + 41, [0xFF]);
        Assert.NotNull(GameBoyCheats.GiveItem(core, 0xD31D, 20, 7, 99));
        core.WriteAddress(0xD31D, [0, 0]); // Spiel noch nicht geladen
        Assert.NotNull(GameBoyCheats.GiveItem(core, 0xD31D, 20, 7, 99));
    }

    [Fact]
    public void KampfCheatsWirkenNurImKampf()
    {
        var info = new GameInfo("Rot", Platform.GameBoy, 1, SaveFormat.Gen1, 1);
        var cheats = GameBoyCheats.Create(RomWithShift("adressen/rot.tsv", 0), info, Table).ToDictionary(c => c.Name);
        var core = new FakeCore { Regions = { [0xC000] = new byte[0x2000] } };
        core.WriteAddress(0xCFE6, [0, 50]);
        cheats["Gegner sofort besiegt"].Apply!(core);
        Assert.Equal(new byte[] { 0, 50 }, core.Bytes(0xCFE6, 2));
        core.WriteAddress(0xD057, [1]);
        cheats["Gegner sofort besiegt"].Apply!(core);
        Assert.Equal(new byte[] { 0, 1 }, core.Bytes(0xCFE6, 2));

        Assert.NotNull(cheats["Mewtu"].Apply!(core)); // kein zweiter Kampf im Kampf, kein Kampf ohne Pokémon
        core.WriteAddress(0xD057, [0]);
        core.WriteAddress(0xD163, [1]);
        core.WriteAddress(0xD18C, [42]);
        Assert.Null(cheats["Mewtu"].Apply!(core));
        Assert.Equal(new byte[] { 131 }, core.Bytes(0xD059, 1)); // Mewtus Nummer im Spiel
        Assert.Equal(new byte[] { 42 }, core.Bytes(0xD127, 1));
    }

    // ---------- Gen 3 ----------

    private static readonly byte[] Name = [0xBB, 0xBC, 0xBD, 0xFF, 0, 0, 0, 0], Trainer = [1, 2, 3, 4];

    private static FakeCore Gen3Core(uint gameCode)
    {
        var save = new byte[0x20000];
        for (int s = 0; s < 14; s++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(save.AsSpan(s * 0x1000 + 0xFF4), (ushort)s);
            BinaryPrimitives.WriteUInt32LittleEndian(save.AsSpan(s * 0x1000 + 0xFF8), 0x08012025);
        }
        Name.CopyTo(save, 0);
        Trainer.CopyTo(save, 10);
        BinaryPrimitives.WriteUInt32LittleEndian(save.AsSpan(0xAC), gameCode);
        return new FakeCore { Save = save, Regions = { [0x02000000] = new byte[0x40000], [0x03000000] = new byte[0x8000] } };
    }

    private static uint Word(FakeCore core, ulong address) => BinaryPrimitives.ReadUInt32LittleEndian(core.Bytes(address, 4));
    private static void Word(FakeCore core, ulong address, uint value) => core.WriteAddress(address, BitConverter.GetBytes(value));

    [Theory]
    [InlineData(1u, 0xF20, 0x290, 0x310, 0xEE0 + 0x820 / 8)]      // Feuerrot/Blattgrün
    [InlineData(0xABCD1234u, 0xAC, 0x490, 0x560, 0x1270 + 0x867 / 8)] // Smaragd: an dieser Stelle steht schon der Schlüssel
    public void Gen3FindetVerschobeneVerschluesselteDaten(uint gameCode, int keyOffset, int money, int items, int badges)
    {
        const uint block1 = 0x02025A10, block2 = 0x02024588, key = 0xABCD1234;
        var core = Gen3Core(gameCode);
        core.WriteAddress(0x02030000, Name); // alte Kopie ohne Trainer-ID: nicht darauf hereinfallen
        core.WriteAddress(block2, Name);
        core.WriteAddress(block2 + 10, Trainer);
        Word(core, block2 + (uint)keyOffset, key);
        Word(core, block1 + (uint)money, 3000 ^ key);
        Word(core, 0x03005008, block1);
        Word(core, 0x0300500C, block2);

        var cheats = Gen3Cheats.Create(Table("namen/gen3.tsv")).ToDictionary(c => c.Id);
        Assert.Null(cheats["Bekannte Cheats/Unendlich Geld"].Apply!(core));
        Assert.Equal(999999u, Word(core, block1 + (uint)money) ^ key);
        Assert.Null(cheats["Bekannte Cheats/Sonderbonbons ×99"].Apply!(core));
        Assert.Equal(68u | (99u ^ (key & 0xFFFF)) << 16, Word(core, block1 + (uint)items));
        Assert.Null(cheats["Bekannte Cheats/Alle Orden"].Apply!(core));
        Assert.NotEqual(0, core.Bytes(block1 + (uint)badges, 1)[0]);

        // Kartenwechsel: das Spiel verschiebt beide Blöcke
        core.WriteAddress(block2, new byte[16]);
        core.WriteAddress(block2 + 0x40, Name);
        core.WriteAddress(block2 + 0x40 + 10, Trainer);
        Word(core, block2 + 0x40 + (uint)keyOffset, 77);
        Word(core, block1 + 0x40 + (uint)money, 5 ^ 77);
        Word(core, 0x03005008, block1 + 0x40);
        Word(core, 0x0300500C, block2 + 0x40);
        cheats["Bekannte Cheats/Unendlich Geld"].Apply!(core);
        Assert.Equal(999999u, Word(core, block1 + 0x40 + (uint)money) ^ 77);
    }

    [Fact]
    public void Gen3OhneSpielstandSchreibtNichts()
    {
        var core = Gen3Core(0);
        core.Save = [];
        var cheats = Gen3Cheats.Create(Table("namen/gen3.tsv")).ToDictionary(c => c.Id);
        Assert.NotNull(cheats["Bekannte Cheats/Unendlich Geld"].Apply!(core));
        Assert.All(core.Regions.Values, r => Assert.DoesNotContain(r, b => b != 0));
    }

    [Fact]
    public void Gen3KampfUnterscheidetEigenesUndGegner()
    {
        const uint block2 = 0x02024EA4, block1 = block2 + 0x890, battle = 0x02024A80, party = 0x03004360;
        var core = Gen3Core(0); // Rubin/Saphir
        core.WriteAddress(block2, Name);
        core.WriteAddress(block2 + 10, Trainer);
        uint trainer = BitConverter.ToUInt32(Trainer);
        Word(core, party, 0xCAFE0001);
        Word(core, party + 4, trainer);

        void Mon(uint at, uint pid, uint owner, ushort hp)
        {
            core.WriteAddress(at, [25, 0]);
            core.WriteAddress(at + 0x24, [3, 20, 0, 1]);
            core.WriteAddress(at + 0x28, [(byte)hp, 0, 30, 0, 90, 0]);
            Word(core, at + 0x48, pid);
            Word(core, at + 0x54, owner);
        }
        Mon(battle, 0xCAFE0001, trainer, 12);
        Mon(battle + 0x58, 0x12345678, 99, 80);

        var cheats = Gen3Cheats.Create(Table("namen/gen3.tsv")).ToDictionary(c => c.Id);
        foreach (var name in new[] { "Unendlich KP", "Unendlich AP", "Gegner sofort besiegt" }) cheats["Bekannte Cheats/" + name].Apply!(core);
        Assert.Equal(90, core.Bytes(battle + 0x28, 1)[0]);
        Assert.Equal(new byte[] { 5, 20, 0, 5 }, core.Bytes(battle + 0x24, 4));
        Assert.Equal(1, core.Bytes(battle + 0x58 + 0x28, 1)[0]);
        Assert.Equal(0u, Word(core, block1 + 0x490)); // Geld bleibt unberührt
    }

    // ---------- Sammlung ----------

    [Fact]
    public void AlleSammlungenSindLesbarUndHabenGueltigeCodes()
    {
        using var zip = CheatCatalog.OpenZip();
        var index = CheatCatalog.ReadText(zip, "index.tsv").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).ToList();
        Assert.True(index.Count > 100);
        foreach (var p in index)
        {
            var cheats = CheatCatalog.Parse(CheatCatalog.ReadText(zip, p[0]));
            Assert.NotEmpty(cheats);
            Assert.Equal(cheats.Count, cheats.Select(c => c.Id).Distinct().Count());
            var pattern = p[1] switch
            {
                "gb" => "^(01[0-9A-F]{6}|[0-9A-F-]{7,11})([+](01[0-9A-F]{6}|[0-9A-F-]{7,11}))*$",
                "gba" => "^([0-9A-F]{8}[+]([0-9A-F]{4}|[0-9A-F]{8})([+]|$))+$",
                "n64" => "^([0-9A-F]{8} [0-9A-F]{4}([+]|$))+$",
                _ => "^([0-9A-F]{8}[+][0-9A-F]{8}([+]|$))+$",
            };
            Assert.All(cheats, c => Assert.Matches(pattern, c.Code!));
        }
    }

    [Theory]
    [InlineData("ADAD"), InlineData("APAD"), InlineData("CPUD"), InlineData("IPKD"), InlineData("IPGD")]
    [InlineData("IRBD"), InlineData("IRAD"), InlineData("IRED"), InlineData("IRDD")]
    public void DeutscheDsSpieleHabenDieBekanntenCheats(string id)
    {
        using var zip = CheatCatalog.OpenZip();
        var file = CheatCatalog.Find(zip, new("nds", id, "0"));
        Assert.NotNull(file);
        var known = CheatCatalog.Parse(CheatCatalog.ReadText(zip, file)).Where(c => c.Known).Select(c => c.Name).ToList();
        foreach (var name in new[] { "Unendlich Geld", "Durch Wände gehen", "Jeder Ball fängt sicher", "Unendlich KP", "Alle Items" })
            Assert.Contains(known, k => k.StartsWith(name, StringComparison.Ordinal));
    }

    // ---------- Kennung ----------

    private string Rom(string name, int size, params (int Offset, byte[] Data)[] parts)
    {
        var data = new byte[size];
        foreach (var (offset, bytes) in parts) bytes.CopyTo(data, offset);
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    [Fact]
    public void LiestKennungen()
    {
        var title = BitConverter.GetBytes(0x00040000001B5000UL);
        Assert.Equal("00040000001B5000", CheatRomId.Read(Rom("a.3ds", 0x200, (0x100, "NCSD"u8.ToArray()), (0x108, title)), Platform.Nintendo3DS)?.Id);
        Assert.Equal("00040000001B5000", CheatRomId.Read(Rom("a.cxi", 0x200, (0x100, "NCCH"u8.ToArray()), (0x118, title)), Platform.Nintendo3DS)?.Id);

        // CIA: Kopf 0x2020, Zertifikate 0xA00, Ticket 0x350, danach die Titelbeschreibung mit umgekehrter Byte-Reihenfolge
        int tmd = 0x2040 + 0xA00 + 0x380;
        Assert.Equal("00040000001B5000", CheatRomId.Read(Rom("a.cia", 0x4000, (0, BitConverter.GetBytes(0x2020)), (8, BitConverter.GetBytes(0xA00)),
            (12, BitConverter.GetBytes(0x350)), (tmd, [0, 1, 0, 4]), (tmd + 0x140 + 0x4C, [.. title.Reverse()])), Platform.Nintendo3DS)?.Id);

        Assert.Equal(new CheatRomId("gba", "BPED", "0"), CheatRomId.Read(Rom("a.gba", 0x200, (0xAC, "BPED"u8.ToArray())), Platform.GameBoyAdvance));
        Assert.Equal("GC6P01", CheatRomId.Read(Rom("a.rvz", 0x200, (0, [.. "RVZ"u8, 1]), (0x58, "GC6P01"u8.ToArray())), Platform.GameCube)?.Id);

        var n64 = new byte[0x40];
        n64[0] = 0x80; n64[1] = 0x37;
        Encoding.ASCII.GetBytes("POKEMON STADIUM     ").CopyTo(n64, 0x20);
        n64[0x3E] = (byte)'P';
        for (int i = 0; i < 0x40; i += 2) Array.Reverse(n64, i, 2);
        Assert.Equal("POKEMON STADIUM:P", CheatRomId.Read(Rom("a.v64", 0x40, (0, n64)), Platform.Nintendo64)?.Id);
        Assert.Null(CheatRomId.Read(Rom("kurz.3ds", 4), Platform.Nintendo3DS));
    }

    // ---------- Ein- und Ausschalten ----------

    private static Cheat Code(string name, string code, bool master = false, bool exclusive = false) =>
        new() { Id = name, Group = "G", Name = name, Code = code, Master = master, Exclusive = exclusive };

    [Fact]
    public void SetztImmerAlleCodesNeuUndNurDieEingeschalteten()
    {
        var core = new FakeCore();
        var engine = new CheatEngine(new([Code("Grund", "M", master: true), Code("A", "1+2"), Code("B", "3"), Code("X", "4", exclusive: true), Code("Y", "5", exclusive: true)]),
            Platform.GameBoyAdvance, ["A", "gibt es nicht mehr"]);
        engine.Start(core);
        Assert.Equal(["reset", "0:True:M", "1:True:1+2"], core.Calls);
        core.Calls.Clear();
        engine.SetEnabled(core, "B", true);
        Assert.Equal(["reset", "0:True:M", "1:True:1+2", "2:True:3"], core.Calls);
        engine.Clear(core);
        Assert.Equal("reset", core.Calls[^1]); // ohne Cheats auch kein Grundcode

        engine.SetEnabled(core, "X", true);
        engine.SetEnabled(core, "Y", true); // aus dieser Gruppe kann nur einer an sein
        Assert.Equal(["Y"], engine.Enabled);
        Assert.Equal("1;2", CheatEngine.CodeFor(Platform.GameBoy, "1+2"));
    }

    [Fact]
    public void CheatDateienLassenFremdeEintraegeStehen()
    {
        var list = new CheatList([], NeedsRestart: true) { GameId = "GC6P01" };
        var cheat = Code("60 [FPS]", "04001234+00000001");
        var path = Path.Combine(_dir, "GC6P01.ini");
        const string own = "[Core]\nFPRF = True\n[ActionReplay]\n$Meins\n04000000 00000000\n[ActionReplay_Enabled]\n$Meins\n";
        File.WriteAllText(path, own);
        CheatFiles.Write(_dir, list, "gcn", [cheat]);
        Assert.Equal("[Core]\nFPRF = True\n[ActionReplay]\n$Meins\n04000000 00000000\n$DexHub: 60 (FPS)\n04001234 00000001\n[ActionReplay_Enabled]\n$Meins\n$DexHub: 60 (FPS)\n", File.ReadAllText(path));
        CheatFiles.Write(_dir, list, "gcn", []);
        Assert.Equal(own, File.ReadAllText(path));

        list = list with { GameId = "0004000000055D00" };
        path = Path.Combine(_dir, "0004000000055D00.txt");
        CheatFiles.Write(_dir, list, "3ds", [cheat]);
        Assert.Equal("[DexHub: 60 (FPS)]\n*citra_enabled\n04001234 00000001\n", File.ReadAllText(path));
        CheatFiles.Write(_dir, list, "3ds", []);
        Assert.False(File.Exists(path));
        CheatFiles.Write(_dir, list with { GameId = "../x01" }, "gcn", [cheat]); // Kennung aus der Datei, nie als Pfad benutzen
        Assert.Empty(Directory.GetFiles(_dir).Where(f => f != Path.Combine(_dir, "GC6P01.ini")));
    }

    [Fact]
    public void ControllerTastenImMenue()
    {
        Assert.Null(MenuKeys.From(default));
        Assert.Equal(MenuKey.Select, MenuKeys.From(new InputSnapshot(1 << (int)JoypadButton.A)));
        Assert.Equal(MenuKey.Up, MenuKeys.From(new InputSnapshot(0, LeftY: -30000)));
        Assert.Equal(MenuKey.PageDown, MenuKeys.From(new InputSnapshot(1 << (int)JoypadButton.R)));
    }

    // ---------- Eigene Cheats ----------

    [Theory]
    [InlineData(Platform.GameBoy, "019947d3\n 919948D3 ", "019947D3+019948D3")]
    [InlineData(Platform.GameBoyColor, "00A-17B-C49", "00A-17B-C49")]
    [InlineData(Platform.GameBoyAdvance, "82025838 423F\r\n82025840 000F", "82025838+423F+82025840+000F")]
    [InlineData(Platform.GameBoyAdvance, "117279A985478753", "117279A9+85478753")]
    [InlineData(Platform.NintendoDS, "94000130 FFFB0000\nD2000000 00000000", "94000130+FFFB0000+D2000000+00000000")]
    [InlineData(Platform.NintendoDS, "94000130+FFFB0000+D2000000+00000000", "94000130+FFFB0000+D2000000+00000000")]
    [InlineData(Platform.Nintendo64, "811720D6 9999\n811720D8 9999", "811720D6 9999+811720D8 9999")]
    [InlineData(Platform.GameCube, "0M4B-MYCV-ZJ6NM\nANYW-Z1ER-37JA3", "0M4B-MYCV-ZJ6NM+ANYW-Z1ER-37JA3")]
    public void EigeneCodesWerdenVerstanden(Platform platform, string input, string expected)
    {
        var (code, problem) = OwnCheats.Normalize(platform, input);
        Assert.Null(problem);
        Assert.Equal(expected, code);
        Assert.Equal(expected, OwnCheats.Normalize(platform, OwnCheats.ToLines(platform, code!)).Code); // Bearbeiten ändert nichts
    }

    [Theory]
    [InlineData(Platform.GameBoy, "")]
    [InlineData(Platform.GameBoy, "01XX47D3")]
    [InlineData(Platform.GameBoy, "019947D3\n00A-17B-C49")]
    [InlineData(Platform.NintendoDS, "82025838 423F")]
    [InlineData(Platform.NintendoDS, "Unendlich Geld")]
    [InlineData(Platform.Nintendo3DS, "0M4B-MYCV-ZJ6NM")]
    public void UnbrauchbareCodesWerdenErklaert(Platform platform, string input)
    {
        var (code, problem) = OwnCheats.Normalize(platform, input);
        Assert.Null(code);
        Assert.NotNull(problem);
    }

    [Fact]
    public void EigeneCheatsKommenDazuUndVerschwindenWieder()
    {
        var core = new FakeCore();
        var engine = new CheatEngine(new([Code("A", "1")], "Hinweis"), Platform.GameBoyAdvance, ["A"]);
        engine.Start(core);
        var mine = OwnCheats.Create("Meiner", "2+3");
        engine.ReplaceOwn(core, [mine], mine.Id);
        Assert.Equal(["reset", "0:True:1", "1:True:2+3"], core.Calls.TakeLast(3));
        Assert.Equal("Hinweis", engine.List.Note);
        engine.ReplaceOwn(core, [], null);
        Assert.Equal(["reset", "0:True:1"], core.Calls.TakeLast(2));
        Assert.Equal(["A"], engine.Enabled);
        Assert.Single(engine.List.Cheats);
    }

    [Fact]
    public void VerschluesselteCodesGehenUnveraendertAnDolphin()
    {
        var text = CheatFiles.Dolphin("", [OwnCheats.Create("Geld", "0M4B-MYCV-ZJ6NM+ANYW-Z1ER-37JA3")]);
        Assert.Equal("[ActionReplay]\n$DexHub: Geld\n0M4B-MYCV-ZJ6NM\nANYW-Z1ER-37JA3\n[ActionReplay_Enabled]\n$DexHub: Geld\n", text);
    }
}
