using System.Buffers.Binary;
using DexHub.Core.Pokemon;

namespace DexHub.Core.Cheats;

/// <summary>
/// Eigene Cheats für Rubin, Saphir, Smaragd, Feuerrot und Blattgrün in jeder Sprache.
/// Codes für diese Spiele gelten immer nur für eine Sprache und Fassung; hier wird stattdessen der Spielstand im
/// Arbeitsspeicher gesucht (über Spielername und Trainer-ID) und dort geschrieben, wo Geld, Items und Orden liegen.
/// </summary>
public static class Gen3Cheats
{
    public static List<Cheat> Create(string nameTable)
    {
        var names = CheatNames.Parse(nameTable);
        var state = new Gen3Memory();
        var cheats = new List<Cheat>();

        void Add(string name, Func<ICheatMemory, string?> apply, bool once = false, string group = CheatCatalog.KnownGroup) =>
            cheats.Add(new Cheat { Id = group + "/" + name, Group = group, Name = name, Known = group == CheatCatalog.KnownGroup, Once = once, Apply = apply });

        Add("Unendlich Geld", m => state.Locate(m) ? state.SetMoney(m, 999999) : Gen3Memory.NotFound);
        Add("Unendlich Münzen", m => state.Locate(m) ? state.SetCoins(m, 9999) : Gen3Memory.NotFound);
        Add("Unendlich KP", m => { state.Battle(m, (mon, me) => { if (me) mon.Heal(m); }); return null; });
        Add("Unendlich AP", m => { state.Battle(m, (mon, me) => { if (me) mon.RefillPp(m); }); return null; });
        Add("Gegner sofort besiegt", m => { state.Battle(m, (mon, me) => { if (!me) mon.Weaken(m); }); return null; });
        Add("Meisterbälle ×99", m => state.Give(m, 'B', 1, 99), once: true);
        Add("Sonderbonbons ×99", m => state.Give(m, 'I', 68, 99), once: true);
        Add("Alle TMs und VMs", m =>
        {
            if (!state.Locate(m)) return Gen3Memory.NotFound;
            for (int tm = 289; tm <= 346; tm++) // TM01–TM50, VM01–VM08
                if (state.Give(m, 'T', tm, tm <= 338 ? 99 : 1) is { } problem) return problem;
            return null;
        }, once: true);
        Add("Alle Orden", m => state.Locate(m) ? state.GiveBadges(m) : Gen3Memory.NotFound, once: true);

        foreach (var (kind, group) in new[] { ('I', "Item in den Beutel legen"), ('B', "Ball in den Beutel legen"), ('R', "Beeren in den Beutel legen") })
            foreach (var (name, index) in names.Of(kind))
                Add(name, m => state.Give(m, kind, index, 99), once: true, group);
        return cheats;
    }
}

/// <summary>Findet und ändert die Daten der Gen-3-Spiele im Arbeitsspeicher. Aufbau nach den pret-Projekten.</summary>
internal sealed class Gen3Memory
{
    public const string NotFound = "Speichere erst einmal im Spiel, dann findet DexHub deine Daten.";
    private const uint Ewram = 0x02000000, Iwram = 0x03000000;
    private const int EwramSize = 0x40000, IwramSize = 0x8000;

    private sealed record Layout(int Money, int Coins, int Items, int ItemSlots, int Balls, int BallSlots, int Machines, int MachineSlots,
        int Berries, int BerrySlots, int Flags, int FirstBadge, int Key);

    private static readonly Layout
        RubySapphire = new(0x490, 0x494, 0x560, 20, 0x600, 16, 0x640, 64, 0x740, 46, 0x1220, 0x807, 0),
        Emerald = new(0x490, 0x494, 0x560, 30, 0x650, 16, 0x690, 64, 0x790, 46, 0x1270, 0x867, 0xAC),
        FireRed = new(0x290, 0x294, 0x310, 42, 0x430, 13, 0x464, 58, 0x54C, 43, 0xEE0, 0x820, 0xF20);

    private Layout? _layout;
    private byte[] _name = [], _trainer = [];
    private uint _pointers;          // IWRAM: Zeiger auf Block 1, direkt danach Zeiger auf Block 2
    private uint _block1, _block2;   // Adressen in diesem Bild (die Spiele verschieben ihre Daten bei jedem Kartenwechsel)
    private int _wait;

    private static uint Word(ICheatMemory m, uint address)
    {
        Span<byte> b = stackalloc byte[4];
        return m.ReadAddress(address, b) ? BinaryPrimitives.ReadUInt32LittleEndian(b) : 0;
    }

    private static int Half(ICheatMemory m, uint address)
    {
        Span<byte> b = stackalloc byte[2];
        return m.ReadAddress(address, b) ? BinaryPrimitives.ReadUInt16LittleEndian(b) : 0;
    }

    private static void PutHalf(ICheatMemory m, uint address, int value)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)value);
        m.WriteAddress(address, b);
    }

    private static void PutWord(ICheatMemory m, uint address, uint value)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, value);
        m.WriteAddress(address, b);
    }

    private static bool InEwram(uint address, int size) => address >= Ewram && address + (uint)size <= Ewram + EwramSize && address % 4 == 0;

    /// <summary>Steht an dieser Adresse der Block mit Name und Trainer-ID aus dem Spielstand?</summary>
    private bool IsBlock2(ICheatMemory m, uint address)
    {
        Span<byte> b = stackalloc byte[14];
        return _name.Length == 8 && InEwram(address, 0xF24) && m.ReadAddress(address, b) && b[..8].SequenceEqual(_name) && b[10..].SequenceEqual(_trainer);
    }

    /// <summary>Adressen für dieses Bild bestimmen. Der langsame Teil (Suche) läuft höchstens etwa alle zwei Sekunden.</summary>
    public bool Locate(ICheatMemory m)
    {
        if (_layout is not null && Resolve(m)) return true;
        if (_wait-- > 0) return false;
        _wait = 120;
        return Search(m) && Resolve(m);
    }

    private bool Resolve(ICheatMemory m)
    {
        if (_pointers != 0) (_block1, _block2) = (Word(m, _pointers), Word(m, _pointers + 4));
        if (!IsBlock2(m, _block2) || !InEwram(_block1, 0x2000)) return false;
        return Money(m) <= 999999; // falsch entschlüsselt oder falsche Stelle: nichts anfassen
    }

    private bool Search(ICheatMemory m)
    {
        var save = Gen3Save.Load(m.SaveRam.ToArray());
        if (save is null) return false;
        (_name, _trainer) = save.TrainerAnchor();
        _layout = save.GameCode switch { 0 => RubySapphire, 1 => FireRed, _ => Emerald };

        var ram = new byte[EwramSize];
        if (!m.ReadAddress(Ewram, ram)) return false;
        for (int o = 0; (o = Next(ram, _name, o)) >= 0; o += 4)
        {
            if (o % 4 != 0 || !IsBlock2(m, Ewram + (uint)o)) { o -= o % 4; continue; }
            (_pointers, _block2) = (0, Ewram + (uint)o);
            if (_layout.Key == 0) { _block1 = _block2 + 0x890; if (Resolve(m)) return true; continue; } // Rubin/Saphir: feste Lage

            var iwram = new byte[IwramSize];
            if (!m.ReadAddress(Iwram, iwram)) return false;
            for (int p = 4; p + 4 <= IwramSize; p += 4)
                if (BinaryPrimitives.ReadUInt32LittleEndian(iwram.AsSpan(p)) == _block2)
                {
                    _pointers = Iwram + (uint)p - 4;
                    if (Resolve(m)) return true;
                }
        }
        _layout = null;
        return false;
    }

    private static int Next(byte[] data, byte[] pattern, int from)
    {
        if (from >= data.Length) return -1;
        int i = data.AsSpan(from).IndexOf(pattern);
        return i < 0 ? -1 : from + i;
    }

    private uint Key(ICheatMemory m) => _layout!.Key == 0 ? 0 : Word(m, _block2 + (uint)_layout.Key);
    private uint Money(ICheatMemory m) => Word(m, _block1 + (uint)_layout!.Money) ^ Key(m);

    public string? SetMoney(ICheatMemory m, uint amount)
    {
        PutWord(m, _block1 + (uint)_layout!.Money, amount ^ Key(m));
        return null;
    }

    public string? SetCoins(ICheatMemory m, int amount)
    {
        PutHalf(m, _block1 + (uint)_layout!.Coins, amount ^ (int)(Key(m) & 0xFFFF));
        return null;
    }

    public string? GiveBadges(ICheatMemory m)
    {
        Span<byte> b = stackalloc byte[1];
        for (int flag = _layout!.FirstBadge; flag < _layout.FirstBadge + 8; flag++)
        {
            uint address = _block1 + (uint)(_layout.Flags + flag / 8);
            m.ReadAddress(address, b);
            b[0] |= (byte)(1 << flag % 8);
            m.WriteAddress(address, b);
        }
        return null;
    }

    /// <summary>Item in seine Tasche legen; die Menge ist bei Smaragd, Feuerrot und Blattgrün verschlüsselt.</summary>
    public string? Give(ICheatMemory m, char pocket, int item, int amount)
    {
        _wait = 0; // auf Knopfdruck immer sofort suchen
        if (!Locate(m)) return NotFound;
        var l = _layout!;
        var (offset, slots) = pocket switch
        {
            'B' => (l.Balls, l.BallSlots),
            'T' => (l.Machines, l.MachineSlots),
            'R' => (l.Berries, l.BerrySlots),
            _ => (l.Items, l.ItemSlots),
        };
        int key = (int)(Key(m) & 0xFFFF);
        uint free = 0;
        for (int i = 0; i < slots; i++)
        {
            uint slot = _block1 + (uint)(offset + i * 4);
            int id = Half(m, slot);
            if (id == item) { PutHalf(m, slot + 2, amount ^ key); return null; }
            if (id == 0 && free == 0) free = slot;
        }
        if (free == 0) return "Die Tasche ist voll. Lege erst etwas ab.";
        PutHalf(m, free, item);
        PutHalf(m, free + 2, amount ^ key);
        return null;
    }

    // ---------- Kampf ----------

    private const int MonSize = 0x58, Pid = 0x48, Trainer = 0x54, PartyMon = 100;
    private uint _battlers; // Adresse der Kampfdaten (bis zu vier Pokémon, abwechselnd eigenes und gegnerisches)
    private int _battleWait;

    public readonly record struct BattleMon(uint Address)
    {
        private const uint Pp = 0x24, Hp = 0x28, MaxHp = 0x2C;

        public bool Plausible(ICheatMemory m)
        {
            int hp = Half(m, Address + Hp), max = Half(m, Address + MaxHp), species = Half(m, Address);
            Span<byte> level = stackalloc byte[1];
            return m.ReadAddress(Address + 0x2A, level) && level[0] is >= 1 and <= 100 && species is >= 1 and <= 411 && max is >= 1 and <= 999 && hp <= max;
        }

        public void Heal(ICheatMemory m) { if (Half(m, Address + Hp) > 0) PutHalf(m, Address + Hp, Half(m, Address + MaxHp)); }
        public void Weaken(ICheatMemory m) { if (Half(m, Address + Hp) > 1) PutHalf(m, Address + Hp, 1); }
        public void RefillPp(ICheatMemory m)
        {
            Span<byte> pp = stackalloc byte[4];
            if (!m.ReadAddress(Address + Pp, pp)) return;
            for (int i = 0; i < 4; i++) if (pp[i] is > 0 and < 5) pp[i] = 5;
            m.WriteAddress(Address + Pp, pp);
        }
    }

    /// <summary>Ruft <paramref name="change"/> für die Pokémon im Kampf auf; true = eigenes.</summary>
    public void Battle(ICheatMemory m, Action<BattleMon, bool> change)
    {
        if (!Locate(m)) return;
        uint trainer = BinaryPrimitives.ReadUInt32LittleEndian(_trainer);
        if (_battlers == 0 || Word(m, _battlers + Trainer) != trainer)
        {
            // Nicht im Kampf – oder ein getauschtes Pokémon kämpft: dann bleibt die gefundene Adresse gültig
            if (_battlers == 0 && (_battleWait-- > 0 || !FindBattle(m, trainer))) return;
        }
        for (uint i = 0; i < 4; i++)
        {
            var mon = new BattleMon(_battlers + i * MonSize);
            if (mon.Plausible(m)) change(mon, i % 2 == 0);
        }
    }

    /// <summary>
    /// Im Kampf liegt das eigene Pokémon zweimal im Speicher: im Team (Wesenswert und Trainer-ID hintereinander) und in
    /// den Kampfdaten (mit Abstand). Nur wo beides zusammenpasst und auch der Gegner daneben stimmt, sind es die Kampfdaten.
    /// </summary>
    private bool FindBattle(ICheatMemory m, uint trainer)
    {
        _battleWait = 30;
        var ram = new byte[EwramSize];
        if (!m.ReadAddress(Ewram, ram)) return false;
        var team = new HashSet<uint>();
        CollectTeam(ram, trainer, team);
        var iwram = new byte[IwramSize]; // Rubin/Saphir: das Team liegt im anderen Speicher
        if (m.ReadAddress(Iwram, iwram)) CollectTeam(iwram, trainer, team);

        for (int o = 0; o + 2 * MonSize <= EwramSize; o += 4)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(ram.AsSpan(o + Trainer)) != trainer) continue;
            if (!team.Contains(BinaryPrimitives.ReadUInt32LittleEndian(ram.AsSpan(o + Pid)))) continue;
            uint address = Ewram + (uint)o;
            if (!new BattleMon(address).Plausible(m) || !new BattleMon(address + MonSize).Plausible(m)) continue;
            _battlers = address;
            return true;
        }
        return false;
    }

    private static void CollectTeam(byte[] ram, uint trainer, HashSet<uint> team)
    {
        for (int o = 0; o + PartyMon <= ram.Length; o += 4)
            if (BinaryPrimitives.ReadUInt32LittleEndian(ram.AsSpan(o + 4)) == trainer && BinaryPrimitives.ReadUInt32LittleEndian(ram.AsSpan(o)) is not 0 and var pid) team.Add(pid);
    }
}
