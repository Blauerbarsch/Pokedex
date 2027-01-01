using DexHub.Core.Models;

namespace DexHub.Core.Cheats;

/// <summary>
/// Cheats für Rot, Blau, Gelb, Gold, Silber und Kristall. Die üblichen GameShark-Codes stimmen nur für die
/// amerikanischen Versionen; hier werden die Adressen für die vorliegende Sprache gesucht (<see cref="GameBoyAddressFinder"/>).
/// Geschrieben wird vor jedem Bild direkt in den Arbeitsspeicher. Grundlage ist der Aufbau der Spiele, wie ihn die
/// pret-Projekte beschreiben.
/// </summary>
public static class GameBoyCheats
{
    public static List<Cheat> Create(byte[] rom, GameInfo info, Func<string, string> readText)
    {
        bool gen1 = info.SaveFormat == SaveFormat.Gen1;
        var table = info.SaveFormat switch
        {
            SaveFormat.Gen1 => info.Version == 3 ? "gelb" : "rot",
            SaveFormat.Gen2Crystal => "kristall",
            _ => "gold",
        };
        var finder = new GameBoyAddressFinder(rom, readText($"adressen/{table}.tsv"));
        var names = CheatNames.Parse(readText($"namen/gen{(gen1 ? 1 : 2)}.tsv"));
        var builder = new Builder(finder);
        if (gen1) Gen1(builder, names); else Gen2(builder, names);
        return builder.Cheats;
    }

    /// <summary>Legt einen Cheat nur an, wenn alle Adressen dafür gefunden wurden.</summary>
    internal sealed class Builder(GameBoyAddressFinder finder)
    {
        public List<Cheat> Cheats { get; } = [];

        public void Add(string name, string[] variables, Func<ICheatMemory, int[], string?> apply, bool once = false,
            string group = CheatCatalog.KnownGroup, bool exclusive = false)
        {
            var found = Array.ConvertAll(variables, finder.Find);
            if (found.Any(a => a is null)) return;
            Add(name, Array.ConvertAll(found, a => a!.Value), apply, once, group, exclusive);
        }

        private void Add(string name, int[] a, Func<ICheatMemory, int[], string?> apply, bool once, string group, bool exclusive) =>
            Cheats.Add(new Cheat
            {
                Id = group + "/" + name, Group = group, Name = name, Known = group == CheatCatalog.KnownGroup,
                Once = once, Exclusive = exclusive, Apply = m => apply(m, a),
            });

        /// <summary>Viele gleichartige (Items, Pokémon): Adressen nur einmal suchen.</summary>
        public void AddAll(string group, IEnumerable<(string Name, int Index)> entries, string[] variables,
            Func<ICheatMemory, int[], int, string?> apply, bool once = true)
        {
            var found = Array.ConvertAll(variables, finder.Find);
            if (found.Any(a => a is null)) return;
            var addresses = Array.ConvertAll(found, a => a!.Value);
            foreach (var (name, index) in entries) Add(name, addresses, (m, a) => apply(m, a, index), once, group, exclusive: !once);
        }
    }

    // ---------- Speicher ----------

    private static int Byte(ICheatMemory m, int address)
    {
        Span<byte> b = stackalloc byte[1];
        return m.ReadAddress((ulong)address, b) ? b[0] : -1;
    }

    private static string? Put(ICheatMemory m, int address, params ReadOnlySpan<byte> data) =>
        m.WriteAddress((ulong)address, data) ? null : "Der Spielspeicher ist gerade nicht erreichbar.";

    private static void Fill(ICheatMemory m, int address, int count, byte value)
    {
        Span<byte> data = stackalloc byte[count];
        data.Fill(value);
        m.WriteAddress((ulong)address, data);
    }

    /// <summary>KP im Kampf auf den Höchstwert setzen (zwei Byte, höheres zuerst).</summary>
    private static void CopyWord(ICheatMemory m, int from, int to)
    {
        Span<byte> b = stackalloc byte[2];
        if (m.ReadAddress((ulong)from, b) && (b[0] | b[1]) != 0) m.WriteAddress((ulong)to, b);
    }

    private static void WeakenEnemy(ICheatMemory m, int hp)
    {
        Span<byte> b = stackalloc byte[2];
        if (m.ReadAddress((ulong)hp, b) && (b[0] << 8 | b[1]) > 1) Put(m, hp, 0, 1); // 0 heißt besiegt: so lassen
    }

    private static void RefillPp(ICheatMemory m, int pp)
    {
        Span<byte> b = stackalloc byte[4];
        if (!m.ReadAddress((ulong)pp, b)) return;
        for (int i = 0; i < 4; i++)
            if ((b[i] & 0x3F) is > 0 and < 5) b[i] = (byte)(b[i] & 0xC0 | 5); // obere zwei Bit: benutzte AP-Plus; 5 hat jede Attacke
        m.WriteAddress((ulong)pp, b);
    }

    private const string NotSaved = "Starte oder lade erst dein Spiel.";

    /// <summary>
    /// Item in eine Tasche legen: Anzahl, dann Paare aus Nummer und Menge, am Ende 0xFF.
    /// </summary>
    internal static string? GiveItem(ICheatMemory m, int pocket, int capacity, int item, int amount)
    {
        Span<byte> bag = stackalloc byte[2 + capacity * 2];
        if (!m.ReadAddress((ulong)pocket, bag)) return "Der Spielspeicher ist gerade nicht erreichbar.";
        int count = bag[0];
        if (count > capacity || bag[1 + count * 2] != 0xFF) return NotSaved;
        for (int i = 0; i < count; i++)
            if (bag[1 + i * 2] == item) return Put(m, pocket + 2 + i * 2, (byte)amount);
        if (count == capacity) return "Die Tasche ist voll. Lege erst etwas ab.";
        bag[1 + count * 2] = (byte)item;
        bag[2 + count * 2] = (byte)amount;
        bag[3 + count * 2] = 0xFF;
        bag[0]++;
        return Put(m, pocket, bag[..(4 + count * 2)]);
    }

    // ---------- Gen 1 ----------

    private static void Gen1(Builder b, CheatNames names)
    {
        b.Add("Unendlich Geld", ["wPlayerMoney"], (m, a) => Put(m, a[0], 0x99, 0x99, 0x99));
        b.Add("Unendlich Münzen", ["wPlayerCoins"], (m, a) => Put(m, a[0], 0x99, 0x99));
        b.Add("Durch Wände gehen", ["wSimulatedJoypadStatesIndex", "wStatusFlags5"],
            // Bewegt das Spiel die Figur gerade selbst (Zwischenszene), nicht dazwischenfunken
            (m, a) => (Byte(m, a[1]) & 0x80) == 0 ? Put(m, a[0], 1) : null);
        b.Add("Keine wilden Pokémon", ["wNumberOfNoRandomBattleStepsLeft"], (m, a) => Put(m, a[0], 3));
        b.Add("Höchste Fangrate", ["wEnemyMonActualCatchRate", "wIsInBattle"], (m, a) => Byte(m, a[1]) == 1 ? Put(m, a[0], 0xFF) : null);
        b.Add("Unendlich KP", ["wBattleMonMaxHP", "wBattleMonHP", "wIsInBattle"],
            (m, a) => { if (Byte(m, a[2]) is 1 or 2) CopyWord(m, a[0], a[1]); return null; });
        b.Add("Unendlich AP", ["wBattleMonPP", "wIsInBattle"], (m, a) => { if (Byte(m, a[1]) is 1 or 2) RefillPp(m, a[0]); return null; });
        b.Add("Gegner sofort besiegt", ["wEnemyMonHP", "wIsInBattle"], (m, a) => { if (Byte(m, a[1]) is 1 or 2) WeakenEnemy(m, a[0]); return null; });
        b.Add("Safari-Zone: unendlich Bälle und Schritte", ["wNumSafariBalls", "wSafariSteps"], (m, a) =>
        {
            if (Byte(m, a[0]) is <= 0 or > 30) return null; // nur während einer Safari
            Put(m, a[0], 30);
            return Put(m, a[1], 0x01, 0xF4);
        });
        b.Add("Meisterbälle ×99", ["wNumBagItems"], (m, a) => GiveItem(m, a[0], 20, 1, 99), once: true);
        b.Add("Sonderbonbons ×99", ["wNumBagItems"], (m, a) => GiveItem(m, a[0], 20, 40, 99), once: true);
        b.Add("Alle Orden", ["wObtainedBadges"], (m, a) => Put(m, a[0], 0xFF), once: true);
        b.Add("Pokédex vollständig", ["wPokedexOwned", "wPokedexSeen"], (m, a) =>
        {
            foreach (int dex in a) { Fill(m, dex, 18, 0xFF); Put(m, dex + 18, 0x7F); } // 151 Pokémon
            return null;
        }, once: true);

        b.AddAll("Item in den Beutel legen", names.Of('I'), ["wNumBagItems"], (m, a, item) => GiveItem(m, a[0], 20, item, 99));
        b.AddAll("Basis-Item in den Beutel legen", names.Of('K'), ["wNumBagItems"], (m, a, item) => GiveItem(m, a[0], 20, item, 1));
        b.AddAll("Kampf gegen ein wildes Pokémon (Level wie dein erstes)", names.Of('S'),
            ["wCurOpponent", "wCurEnemyLevel", "wIsInBattle", "wPartyMon1Level", "wPartyCount"], (m, a, species) =>
            {
                int level = Byte(m, a[3]);
                if (Byte(m, a[4]) is < 1 or > 6 || level is < 1 or > 100) return "Dafür brauchst du erst ein eigenes Pokémon.";
                if (Byte(m, a[2]) != 0) return "Erst den laufenden Kampf beenden.";
                Put(m, a[1], (byte)level);
                return Put(m, a[0], (byte)species); // dasselbe machen die festen Begegnungen (Relaxo, Mewtu …)
            });
    }

    // ---------- Gen 2 ----------

    private static void Gen2(Builder b, CheatNames names)
    {
        b.Add("Unendlich Geld", ["wMoney"], (m, a) => Put(m, a[0], 0x0F, 0x42, 0x3F));
        b.Add("Unendlich Münzen", ["wCoins"], (m, a) => Put(m, a[0], 0x27, 0x0F));
        b.Add("Durch Wände gehen", ["wTileDown", "wTilePermissions"], (m, a) =>
        {
            Put(m, a[0], 0, 0, 0, 0); // die vier Felder um die Figur: freier Boden
            return Put(m, a[1], 0);
        });
        b.Add("Keine wilden Pokémon", ["wWildEncounterCooldown"], (m, a) => Put(m, a[0], 3));
        b.Add("Höchste Fangrate", ["wEnemyMonCatchRate", "wBattleMode"], (m, a) => Byte(m, a[1]) == 1 ? Put(m, a[0], 0xFF) : null);
        b.Add("Wilde Pokémon schillern", ["wBattleType", "wBattleMode", "wEnemyMonHP"], (m, a) =>
        {
            const byte shiny = 7; // wie beim roten Garados
            int mode = Byte(m, a[1]), type = Byte(m, a[0]);
            if (mode == 0 && type == 0) return Put(m, a[0], shiny);
            // Sobald das Pokémon da ist, wieder ein normaler Kampf – sonst könnte man nicht flüchten
            if (type == shiny && (mode == 2 || mode == 1 && (Byte(m, a[2]) | Byte(m, a[2] + 1)) > 0)) return Put(m, a[0], 0);
            return null;
        });
        b.Add("Unendlich KP", ["wBattleMonMaxHP", "wBattleMonHP", "wBattleMode"],
            (m, a) => { if (Byte(m, a[2]) is 1 or 2) CopyWord(m, a[0], a[1]); return null; });
        b.Add("Unendlich AP", ["wBattleMonPP", "wBattleMode"], (m, a) => { if (Byte(m, a[1]) is 1 or 2) RefillPp(m, a[0]); return null; });
        b.Add("Gegner sofort besiegt", ["wEnemyMonHP", "wBattleMode"], (m, a) => { if (Byte(m, a[1]) is 1 or 2) WeakenEnemy(m, a[0]); return null; });
        b.Add("Eier schlüpfen sofort", ["wPartyCount", "wPartySpecies", "wPartyMon1Happiness"], (m, a) =>
        {
            const int egg = 253, size = 48; // beim Ei zählt dieses Feld die restlichen Schritte (je 256)
            for (int i = 0, count = Byte(m, a[0]); i < Math.Min(count, 6); i++)
                if (Byte(m, a[1] + i) == egg && Byte(m, a[2] + i * size) > 1) Put(m, a[2] + i * size, 1);
            return null;
        });
        b.Add("Meisterbälle ×99", ["wNumBalls"], (m, a) => GiveItem(m, a[0], 12, 1, 99), once: true);
        b.Add("Sonderbonbons ×99", ["wNumItems"], (m, a) => GiveItem(m, a[0], 20, 32, 99), once: true);
        b.Add("Alle TMs und VMs", ["wTMsHMs"], (m, a) => { Fill(m, a[0], 50, 99); Fill(m, a[0] + 50, 7, 1); return null; }, once: true);
        b.Add("Alle Orden", ["wJohtoBadges", "wKantoBadges"], (m, a) => Put(m, a[0], 0xFF) ?? Put(m, a[1], 0xFF), once: true);
        b.Add("Pokédex vollständig", ["wPokedexCaught", "wPokedexSeen"], (m, a) =>
        {
            foreach (int dex in a) { Fill(m, dex, 31, 0xFF); Put(m, dex + 31, 0x07); } // 251 Pokémon
            return null;
        }, once: true);

        b.AddAll("Item in den Beutel legen", names.Of('I'), ["wNumItems"], (m, a, item) => GiveItem(m, a[0], 20, item, 99));
        b.AddAll("Ball in den Beutel legen", names.Of('B'), ["wNumBalls"], (m, a, item) => GiveItem(m, a[0], 12, item, 99));
        b.AddAll("Wildes Pokémon aussuchen", names.Of('S'), ["wTempWildMonSpecies", "wBattleMode"],
            (m, a, species) => Byte(m, a[1]) == 0 && Byte(m, a[0]) > 0 ? Put(m, a[0], (byte)species) : null, once: false);
    }
}

/// <summary>Deutsche Namen zu den Nummern im Spiel (namen/gen*.tsv).</summary>
internal sealed class CheatNames
{
    private readonly List<(char Kind, int Index, string Name)> _rows = [];

    public static CheatNames Parse(string text)
    {
        var names = new CheatNames();
        foreach (var line in text.Split('\n'))
            if (line.Split('\t') is [[var kind], var index, var name]) names._rows.Add((kind, int.Parse(index), name));
        return names;
    }

    public IEnumerable<(string Name, int Index)> Of(char kind) => _rows.Where(r => r.Kind == kind).Select(r => (r.Name, r.Index));
}
