// Baut die Cheat-Sammlung src/DexHub.Core/Cheats/cheats.zip aus öffentlichen Sammlungen neu.
//
// Aufruf im Projektordner (benötigt .NET 10 und git):
//     git clone --depth 1 https://github.com/libretro/libretro-database quellen/libretro-database
//     git clone --depth 1 https://github.com/FlagBrew/Sharkive quellen/Sharkive
//     git clone --depth 1 https://github.com/PokeAPI/pokeapi quellen/pokeapi
//     für s in pokered, pokeyellow, pokegold, pokecrystal (nur Adressen, kein Code wird übernommen):
//         git clone --depth 1 https://github.com/pret/$s quellen/$s
//         git clone --depth 1 -b symbols https://github.com/pret/$s quellen/$s-sym
//     dotnet run scripts/BuildCheats.cs -- quellen [Ordner mit Dolphin Sys/GameSettings]
//
// Quellen und Lizenzen: THIRD-PARTY-NOTICES.md
//
// Aufbau der ZIP: index.tsv (Datei, Konsole, Kennungen, Revision oder *, Herkunft) und je Spiel eine Textdatei:
//     #Gruppe            ("#!" = davon kann immer nur ein Cheat an sein)
//     Name<Tab>Code<Tab>Tasten<Tab>s/m    (s = bekannter Cheat, m = Grundcode, läuft bei jedem anderen mit)

using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

if (args.Length < 1) { Console.Error.WriteLine("Aufruf: dotnet run scripts/BuildCheats.cs -- <Quellordner> [Dolphin-GameSettings]"); return 1; }
var target = Path.GetFullPath(Path.Combine("src", "DexHub.Core", "Cheats", "cheats.zip"));
if (!Directory.Exists(Path.GetDirectoryName(target))) { Console.Error.WriteLine("Bitte im Hauptordner des Projekts ausführen."); return 1; }

var db = Path.Combine(args[0], "libretro-database");
var names = LoadNames(Path.Combine(args[0], "pokeapi", "data", "v2", "csv"));
var files = new SortedDictionary<string, (string Console, string Ids, string Revision, string Source, List<Group> Groups)>(StringComparer.Ordinal);

// ---------- libretro-database ----------
var serials = Regex.Matches(File.ReadAllText(Path.Combine(db, "metadat", "no-intro", "Nintendo - Nintendo DS.dat")),
        """name "(Pok[^"]*)\.nds" .*serial "(\w{4})" """.TrimEnd())
    .GroupBy(m => Plain(m.Groups[1].Value)).ToDictionary(g => g.Key, g => g.First().Groups[2].Value);

// Europa zuerst: gleiche Kennung wie USA, die Codes sind bis auf die Geheimgeschenke gleich – eine Fassung genügt
foreach (var path in Directory.GetFiles(Path.Combine(db, "cht", "Nintendo - Nintendo DS"), "Pokemon*.cht")
             .OrderBy(p => p.Contains("(Europe)") ? 0 : 1).ThenBy(p => p, StringComparer.Ordinal))
{
    var name = Path.GetFileNameWithoutExtension(path);
    // Nur die Originalspiele: keine Fan-Umbauten, Demos und Videos
    if (Regex.IsMatch(name, @"\(Pok|\(Demo\)|\(Video\)|Parody|Recovery|\+ Pok")) continue;
    if (!serials.TryGetValue(Plain(name), out var id)) { Console.WriteLine("ohne Kennung: " + name); continue; }
    var revision = id[3] == 'J' ? Regex.Match(name, @"\(Rev (\d+)\)").Groups[1].Value.PadLeft(1, '0') : "*";
    if (files.ContainsKey($"nds/{id}{(revision == "*" ? "" : "-r" + revision)}.txt")) continue;
    Add("nds", id, revision, name, ReadCht(path));
}

(string File, string Id, string Revision)[] gba =
[
    ("Pokemon - Rubin-Edition (G) (V1.1) [!]", "AXVD", "1"),
    ("Pokemon - Saphir-Edition (G) (V1.1) [!]", "AXPD", "1"),
    ("Pokemon - Smaragd-Edition (G)", "BPED", "0"),
    ("Pokemon - Feuerrote Edition (G)", "BPRD", "0"),
    ("Pokemon - Ruby Version (Code Breaker)(USA)", "AXVE", "*"),
    ("Pokemon - Sapphire Version (USA)(Code Breaker)", "AXPE", "*"),
    ("Pokemon - Emerald Version (USA, Europe) (Code Breaker)", "BPEE", "*"),
    ("Pokemon - FireRed Version (USA, Europe) (Rev 1)", "BPRE", "1"),
    ("Pokemon - Leaf Green Version (V1.1)(USA)(Code Breaker)", "BPGE", "1"),
    ("Pokemon Mystery Dungeon - Red Rescue Team (USA, Europe) (Code Breaker)", "B24E", "*"),
    ("Pokemon Pinball - Ruby _ Sapphire (World) (Code Breaker)", "BPPE", "*"),
];
foreach (var (file, id, rev) in gba) Add("gba", id, rev, file, ReadCht(Path.Combine(db, "cht", "Nintendo - Game Boy Advance", file + ".cht")));

// Game Boy: die Hauptspiele baut GameBoyCheats.cs selbst, passend zur Sprache. Hier nur die Ableger.
(string File, string Id)[] gb =
[
    ("Pokemon Pinball (USA, Australia) (Rumble Version) (SGB Enhanced) (GB Compatible)", "VPHE"),
    ("Pokemon Pinball (Europe) (En,Fr,De,Es,It) (Rumble Version) (SGB Enhanced) (GB Compatible)", "VPHP"),
    ("Pokemon Trading Card Game (USA, Australia) (SGB Enhanced) (GB Compatible)", "AXQE"),
    ("Pokemon Puzzle Challenge (USA, Australia)", "BPNE"),
];
foreach (var (file, id) in gb) Add("gb", id, "*", file, ReadCht(Path.Combine(db, "cht", "Nintendo - Game Boy Color", file + ".cht")));

// N64: Spielname im Kopf + Regionsbuchstabe
(string File, string Id)[] n64 =
[
    ("Pokemon Stadium (USA)", "POKEMON STADIUM:E"), ("Pokemon Stadium (Europe)", "POKEMON STADIUM:P"), ("Pokemon Stadium (E)", "POKEMON STADIUM:P"),
    ("Pokemon Stadium 2 (USA)", "POKEMON STADIUM 2:E"), ("Pokemon Stadium 2 (E)", "POKEMON STADIUM 2:P"),
    ("Pokemon Snap (USA)", "POKEMON SNAP:E"), ("Pokemon Snap (Europe)", "POKEMON SNAP:P"),
    ("Pokemon Puzzle League (USA)", "POKEMON PUZZLE:E"),
];
foreach (var g in n64.GroupBy(x => x.Id))
    Add("n64", g.Key, "*", string.Join(" + ", g.Select(x => x.File)),
        g.SelectMany(x => ReadCht(Path.Combine(db, "cht", "Nintendo - Nintendo 64", x.File + ".cht"))).ToList());

// ---------- Sharkive (3DS) ----------
(string Id, string Title)[] ctr =
[
    ("0004000000055D00", "Pokémon X"), ("0004000000055E00", "Pokémon Y"),
    ("000400000011C400", "Pokémon Omega Rubin"), ("000400000011C500", "Pokémon Alpha Saphir"),
    ("0004000000164800", "Pokémon Sonne"), ("0004000000175E00", "Pokémon Mond"),
    ("00040000001B5000", "Pokémon Ultrasonne"), ("00040000001B5100", "Pokémon Ultramond"),
    ("0004000000066C00", "Pokémon Rumble Blast (USA)"), ("0004000000185A00", "Pokémon Rumble World"),
    ("0004000000174600", "Pokémon Super Mystery Dungeon (USA)"), ("000400000017C100", "Pokémon Picross"),
];
foreach (var (id, title) in ctr) Add("3ds", id, "*", "Sharkive: " + title, ReadGateway(Path.Combine(args[0], "Sharkive", "3ds", id + ".txt")));

// ---------- GameCube: europäische Codes, dazu 60 Bilder/s und Breitbild aus Dolphin ----------
foreach (var id in new[] { "GC6E01", "GC6P01", "GC6J01", "GXXE01", "GXXP01", "GXXJ01" })
{
    var dolphin = args.Length > 1 ? ReadDolphin(Path.Combine(args[1], id + ".ini")) : [];
    Add("gcn", id, "*", "GameCube: " + id, dolphin);
    var own = Tables.GameCube.Where(c => c.Id == id).Select(c => new Cheat(c.Name, c.Code, c.Keys, "s")).ToList();
    if (own.Count == 0) continue;
    var key = $"gcn/{id}.txt";
    if (files.TryGetValue(key, out var file)) file.Groups[0].Cheats.InsertRange(0, own);
    else files[key] = ("gcn", id, "*", "GameCube: " + id, [new("Bekannte Cheats", false, own)]);
}

// ---------- Namen und Speicheradressen für die Cheats, die DexHub selbst baut (Game Boy bis Game Boy Advance) ----------
var extra = new SortedDictionary<string, string>(StringComparer.Ordinal);
for (int gen = 1; gen <= 3; gen++) extra[$"namen/gen{gen}.tsv"] = IndexNames(gen);
foreach (var (game, repo) in new[] { ("rot", "pokered"), ("gelb", "pokeyellow"), ("gold", "pokegold"), ("kristall", "pokecrystal") })
    extra[$"adressen/{game}.tsv"] = Anchors(Path.Combine(args[0], repo), Path.Combine(args[0], repo + "-sym", repo + ".sym"));

// ---------- schreiben ----------
using (var zip = new ZipArchive(File.Create(target), ZipArchiveMode.Create))
{
    void Write(string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.SmallestSize);
        entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero); // gleiche Quellen, gleiche Datei
        using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        w.Write(text);
    }
    Write("index.tsv", string.Concat(files.Select(f => $"{f.Key}\t{f.Value.Console}\t{f.Value.Ids}\t{f.Value.Revision}\t{f.Value.Source}\n")));
    foreach (var (name, text) in extra) Write(name, text);
    foreach (var (name, f) in files)
    {
        var sb = new StringBuilder();
        foreach (var g in f.Groups)
        {
            sb.Append(g.Exclusive ? "#!" : "#").Append(g.Name).Append('\n');
            foreach (var c in g.Cheats) sb.Append(c.Name).Append('\t').Append(c.Code).Append('\t').Append(c.Keys).Append('\t').Append(c.Flag).Append('\n');
        }
        Write(name, sb.ToString());
    }
}
foreach (var (name, f) in files)
    Console.WriteLine($"{name}: {f.Groups.Sum(g => g.Cheats.Count)} Cheats, davon bekannt: {string.Join(" | ", f.Groups.SelectMany(g => g.Cheats).Where(c => c.Flag == "s").Select(c => c.Name))}");
Console.WriteLine($"{files.Count} Sammlungen, {files.Sum(f => f.Value.Groups.Sum(g => g.Cheats.Count))} Cheats, {new FileInfo(target).Length / 1024} KB");
return 0;

// =====================================================================

// Zeilen: Art, Nummer im Spiel, deutscher Name. Art: S = Pokémon, sonst die Tasche (I Items, B Bälle, T TMs, R Beeren, K Basis-Items)
string IndexNames(int gen)
{
    var csv = Path.Combine(args[0], "pokeapi", "data", "v2", "csv");
    Dictionary<string, string> German(string file) => File.ReadLines(Path.Combine(csv, file)).Select(l => l.Split(','))
        .Where(p => p.Length >= 3 && p[1] == "6").ToDictionary(p => p[0], p => p[2].Trim('"'));
    var species = German("pokemon_species_names.csv");
    var items = German("item_names.csv");
    var pocketOfCategory = File.ReadLines(Path.Combine(csv, "item_categories.csv")).Skip(1).Select(l => l.Split(',')).ToDictionary(p => p[0], p => p[1]);
    var pocket = File.ReadLines(Path.Combine(csv, "items.csv")).Skip(1).Select(l => l.Split(',')).ToDictionary(p => p[0], p => pocketOfCategory[p[2]]);

    var gen2Pockets = File.ReadLines(Path.Combine(args[0], "pokegold", "data", "items", "attributes.asm"))
        .Select(l => Regex.Match(l, @"item_attribute\s+(.*)")).Where(m => m.Success).Select(m => m.Groups[1].Value.Split(',')[4].Trim()).ToArray();
    var gen1Keys = File.ReadLines(Path.Combine(args[0], "pokered", "data", "items", "key_items.asm"))
        .Select(l => Regex.Match(l, @"dbit (TRUE|FALSE)")).Where(m => m.Success).Select(m => m.Groups[1].Value == "TRUE").ToArray();

    var sb = new StringBuilder();
    string version = gen switch { 1 => "1", 2 => "4", _ => "9" }; // Rot, Gold, Smaragd
    foreach (var p in File.ReadLines(Path.Combine(csv, "pokemon_game_indices.csv")).Select(l => l.Split(',')).Where(p => p[1] == version))
        if (species.TryGetValue(p[0], out var name)) sb.Append($"S\t{p[2]}\t{name}\n");
    foreach (var p in File.ReadLines(Path.Combine(csv, "item_game_indices.csv")).Select(l => l.Split(',')).Where(p => p[1] == gen.ToString()).OrderBy(p => int.Parse(p[2])))
    {
        if (!items.TryGetValue(p[0], out var name)) continue;
        int index = int.Parse(p[2]);
        string kind = gen switch
        {
            1 => index <= gen1Keys.Length && gen1Keys[index - 1] ? "K" : "I",
            2 => index > gen2Pockets.Length ? "T" : gen2Pockets[index - 1] switch { "BALL" => "B", "KEY_ITEM" => "K", "TM_HM" => "T", _ => "I" },
            _ => pocket[p[0]] switch { "3" => "B", "4" => "T", "5" => "R", "8" => "K", _ => "I" },
        };
        sb.Append($"{kind}\t{index}\t{name}\n");
    }
    return sb.ToString();
}

// Wie oft das Spiel welche Speicheradresse womit anspricht (ld a,[x] / ld [x],a / ld hl,x / ld de,x / ld bc,x).
// Damit findet GameBoyAddressFinder dieselbe Adresse in anderen Sprachen wieder. Zeilen: Name (nur gebrauchte), Adresse, fünf Anzahlen.
static string Anchors(string repo, string symbols)
{
    var address = new Dictionary<string, int>();
    foreach (var line in File.ReadLines(symbols))
        if (Regex.Match(line, @"^[0-9a-f]{2}:([cd][0-9a-f]{3}) (w\w+)$") is { Success: true } m) address.TryAdd(m.Groups[2].Value, Convert.ToInt32(m.Groups[1].Value, 16));
    var patterns = new[] { @"\bld a, \[E\]", @"\bld \[E\], a", @"\bld hl, E", @"\bld de, E", @"\bld bc, E" }
        .Select(p => new Regex(p.Replace("E", @"(w\w+)(?: \+ (\d+))?") + @"\s*(;|$)", RegexOptions.Compiled)).ToArray();
    var counts = new SortedDictionary<int, int[]>();
    foreach (var file in Directory.GetFiles(repo, "*.asm", SearchOption.AllDirectories))
        foreach (var line in File.ReadLines(file))
        {
            if (!line.Contains("ld ")) continue;
            for (int i = 0; i < patterns.Length; i++)
                if (patterns[i].Match(line) is { Success: true } m && address.TryGetValue(m.Groups[1].Value, out int a))
                {
                    a += m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
                    if (!counts.TryGetValue(a, out var c)) counts[a] = c = new int[5];
                    c[i]++;
                }
        }
    var sb = new StringBuilder();
    foreach (var name in Tables.GameBoyVariables)
        if (address.TryGetValue(name, out int a)) sb.Append($"{name}\t{a:X4}\n");
    foreach (var (a, c) in counts) sb.Append($"\t{a:X4}\t{string.Join('\t', c)}\n");
    return sb.ToString();
}

static string Plain(string name) => Regex.Replace(name, @" \((?!USA|Europe|Germany|France|Italy|Spain|Japan|Korea)[^)]*\)", "").Replace("(USA, Australia)", "(USA)").Trim();

void Add(string console, string id, string revision, string source, List<Group> raw)
{
    var known = new List<(int Order, string Original, string Group, Cheat Cheat)>();
    var groups = new List<Group>();
    var tower = new List<Cheat>();
    var seen = new HashSet<string>();
    foreach (var g in raw)
    {
        var list = new List<Cheat>();
        foreach (var c in g.Cheats)
        {
            var name = CleanName(c.Name);
            if (IsUseless(console, g.Name, name, c.Code)) continue;
            if (console == "gba" && source.Contains("USA") && !Regex.IsMatch(c.Code, @"^(\w{8}\+\w{4}(\+|$))+$")) continue; // nur ein Codeformat je Spiel mischen
            if (NormalizeCode(console, c.Code) is not { } code) { Console.WriteLine($"  {source}: unbrauchbar: {name} = {c.Code[..Math.Min(40, c.Code.Length)]}"); continue; }
            if (!seen.Add(code)) continue;

            var keys = Keys(console, code);
            if (Regex.IsMatch(name, @"Master Code|Must Be On", RegexOptions.IgnoreCase))
            {
                list.Add(new("Grundcode", code, "", "m"));
                continue;
            }
            // Stadium: Codes für die Game-Boy-Spiele im GB-Turm wirken auf dessen nachgebauten Game Boy, nicht auf Stadium selbst
            if (console == "n64" && id.Contains("STADIUM") && Regex.IsMatch(code, "^8[01]17[0-3]"))
            {
                tower.Add(new(name, code, keys, ""));
                continue;
            }
            int k = Array.FindIndex(Tables.Known, x => x.Pattern.IsMatch(g.Name + "/" + name));
            if (k >= 0) known.Add((k, name, GroupName(g.Name), new(Tables.Known[k].German + Suffix(name, console), code, keys, "s")));
            else list.Add(new(Translate(name), code, keys, ""));
        }
        if (list.Count > 0) groups.Add(new(GroupName(g.Name), Regex.IsMatch(g.Name, Tables.ExclusiveGroups, RegexOptions.IgnoreCase), list));
    }
    if (tower.Count > 0) groups.Add(new("Game-Boy-Spiel im GB-Turm", false, tower));
    // Gleich benannte unterscheidbar machen. Gibt es sehr viele (ein Code je Team-Platz), gehören sie in ihre Gruppe.
    var stars = new List<Cheat>();
    foreach (var same in known.OrderBy(x => x.Order).GroupBy(x => x.Cheat.Name).Select(x => x.ToList()))
    {
        bool distinct = same.Select(x => x.Original).Distinct().Count() == same.Count;
        if (same.Count > 4)
            foreach (var x in same) groups.Add(new(x.Group, false, [x.Cheat with { Name = x.Original, Flag = "" }]));
        else
            stars.AddRange(same.Select((x, i) => same.Count == 1 ? x.Cheat
                : x.Cheat with { Name = x.Cheat.Name + (distinct ? $" – {x.Original}" : $" (Variante {i + 1})") }));
    }
    if (stars.Count > 0) groups.Insert(0, new("Bekannte Cheats", false, stars));
    // Gleichnamige Gruppen zusammenlegen
    groups = groups.GroupBy(g => g.Name).Select(g => new Group(g.Key, g.First().Exclusive, g.SelectMany(x => x.Cheats).ToList())).ToList();
    if (groups.All(g => g.Cheats.All(c => c.Flag == "m"))) return;

    var key = $"{console}/{id.Replace(':', '-').Replace(' ', '_')}{(revision == "*" ? "" : "-r" + revision)}";
    files[key + ".txt"] = (console, id, revision, source, groups);
}

static string CleanName(string s)
{
    s = WebUtility.HtmlDecode(s);
    s = s.Replace("é", "é").Replace("è", "é").Replace("PokÃ©", "Poké").Replace("PokÃÂ©", "Poké");
    return Regex.Replace(s, @"\s+", " ").Trim();
}

static bool IsUseless(string console, string group, string name, string code)
{
    if (code.Length == 0 || code.Contains('?') || Regex.IsMatch(code, "[XxYy]{2}")) return true;
    // Nur für echte Hardware, fremde Server oder andere Emulatoren
    if (Regex.IsMatch(group + "/" + name, @"Anti-Piracy|WFC|no\$gba|Game Enabler|Overlay Check|Activator|Lockout", RegexOptions.IgnoreCase)) return true;
    if (Regex.IsMatch(name, @"Crash|Apocalypse|Glitches", RegexOptions.IgnoreCase)) return true;
    // Vorlagen, in die man den Wert selbst eintragen müsste
    if (console is "gb" or "n64" or "gba" && Regex.IsMatch(name, @"Modifier|Multiplyer", RegexOptions.IgnoreCase)) return true;
    return console == "n64" && Regex.IsMatch(name, "Enable Code|Master Code|Debug", RegexOptions.IgnoreCase);
}

static string? NormalizeCode(string console, string code)
{
    code = code.Replace(';', '+').Replace("$", "").Trim().Trim('+').ToUpperInvariant();
    code = Regex.Replace(code, @"\+{2,}", "+");
    switch (console)
    {
        case "gb":
        {
            var parts = code.Split('+');
            for (int i = 0; i < parts.Length; i++)
            {
                // Gambatte führt nur die Codeart 01 aus; 9x ist dasselbe mit Speicherbank
                if (Regex.IsMatch(parts[i], "^9[0-7][0-9A-F]{6}$")) parts[i] = "01" + parts[i][2..];
                if (!Regex.IsMatch(parts[i], "^(01[0-9A-F]{6}|[0-9A-F]{3}-[0-9A-F]{3}(-[0-9A-F]{3})?)$")) return null;
            }
            // Gambatte erkennt am Bindestrich, welche Codeart es ist: nicht mischen
            return parts.Select(p => p.Contains('-')).Distinct().Count() == 1 ? string.Join('+', parts) : null;
        }
        case "gba":
        {
            if (Regex.IsMatch(code, @"^([0-9A-F]{8}\+[0-9A-F]{4}(\+|$))+$")) return code;
            var hex = code.Replace("+", "").Replace(" ", "");
            if (!Regex.IsMatch(hex, "^([0-9A-F]{16})+$")) return null;
            return string.Join('+', hex.Chunk(8).Select(c => new string(c)));
        }
        case "n64":
            return Regex.IsMatch(code, @"^([0-9A-F]{8} [0-9A-F]{4}(\+|$))+$") ? code : null;
        default: // DS, 3DS, GameCube: Paare aus je 8 Stellen
        {
            var hex = Regex.Replace(code, @"[+\s]", "");
            if (!Regex.IsMatch(hex, "^([0-9A-F]{16})+$")) return null;
            return string.Join('+', hex.Chunk(8).Select(c => new string(c)));
        }
    }
}

// Viele Codes wirken nur, während man bestimmte Tasten hält. Das steht im Code, aber meist nicht im Namen.
static string Keys(string console, string code)
{
    string[] buttons = ["A", "B", "Select", "Start", "Rechts", "Links", "Hoch", "Runter", "R", "L", "X", "Y"];
    var words = code.Split('+');
    var combos = new List<string>();
    for (int i = 0; i + 1 < words.Length; i += 2)
    {
        int pressed;
        if (console == "nds" && words[i] == "94000130")
        {
            int value = Convert.ToInt32(words[i + 1], 16), tested = ~(value >> 16) & 0x3FF;
            pressed = tested & ~value;
        }
        else if (console == "3ds" && words[i] == "DD000000") pressed = Convert.ToInt32(words[i + 1], 16) & 0xFFF;
        else continue;
        var text = string.Join("+", buttons.Where((_, b) => (pressed & (1 << b)) != 0));
        if (text.Length > 0 && !combos.Contains(text)) combos.Add(text);
    }
    return combos.Count > 4 ? "verschiedene" : string.Join(" oder ", combos);
}

static List<Group> ReadCht(string path)
{
    var text = File.ReadAllText(path);
    var desc = new SortedDictionary<int, string>();
    var code = new Dictionary<int, string>();
    foreach (Match m in Regex.Matches(text, "^cheat(\\d+)_desc = \"(.*?)\"\\s*$", RegexOptions.Multiline)) desc[int.Parse(m.Groups[1].Value)] = m.Groups[2].Value;
    foreach (Match m in Regex.Matches(text, "^cheat(\\d+)_code = \"(.*?)\"\\s*$", RegexOptions.Multiline)) code[int.Parse(m.Groups[1].Value)] = m.Groups[2].Value;
    bool headings = path.Contains("Nintendo DS"); // nur dort sind Einträge ohne Code Überschriften
    var groups = new List<Group> { new("", false, []) };
    foreach (var (i, name) in desc)
    {
        if (string.IsNullOrEmpty(code.GetValueOrDefault(i)))
        {
            if (headings) groups.Add(new(CleanName(name), false, []));
            continue;
        }
        groups[^1].Cheats.Add(new(name, code[i], "", ""));
    }
    return groups;
}

static List<Group> ReadGateway(string path)
{
    var group = new Group("", false, []);
    string? name = null;
    var lines = new List<string>();
    void Flush() { if (name is not null && lines.Count > 0) group.Cheats.Add(new(name, string.Join('+', lines), "", "")); lines.Clear(); }
    foreach (var raw in File.ReadLines(path).Select(l => l.Trim()))
    {
        if (raw.StartsWith('[')) { Flush(); name = raw.Trim('[', ']'); }
        else if (raw.Length > 0 && !raw.StartsWith('*')) lines.Add(raw.Replace(' ', '+'));
    }
    Flush();
    return [group];
}

static List<Group> ReadDolphin(string path)
{
    var group = new Group("", false, []);
    string section = "";
    foreach (var line in File.ReadLines(path).Select(l => l.Trim()))
    {
        if (line.StartsWith('[')) section = line;
        else if (section != "[ActionReplay]") continue;
        else if (line.StartsWith('$')) group.Cheats.Add(new(Regex.Replace(line[1..], @"\s*\[.*\]", ""), "", "", ""));
        else if (Regex.IsMatch(line, "^[0-9A-Fa-f]{8} [0-9A-Fa-f]{8}$"))
            group.Cheats[^1] = group.Cheats[^1] with { Code = (group.Cheats[^1].Code + "+" + line.Replace(' ', '+')).Trim('+') };
    }
    return [group];
}

static string Suffix(string name, string console)
{
    var parts = new List<string>();
    if (Regex.Match(name, @"\bv(\d\.\d)", RegexOptions.IgnoreCase) is { Success: true } version && console == "3ds") parts.Add("Spielversion " + version.Groups[1].Value);
    else if (Regex.Match(name, @"\bv(\d)\b", RegexOptions.IgnoreCase) is { Success: true } variant) parts.Add("Variante " + variant.Groups[1].Value);
    if (Regex.IsMatch(name, "Always On", RegexOptions.IgnoreCase)) parts.Add("dauerhaft");
    if (Regex.IsMatch(name, @"\(male\)", RegexOptions.IgnoreCase)) parts.Add("Junge");
    if (Regex.IsMatch(name, @"\(female\)", RegexOptions.IgnoreCase)) parts.Add("Mädchen");
    if (Regex.IsMatch(name, "Unobtainable|Unused", RegexOptions.IgnoreCase)) parts.Add("auch unerhältliche");
    return parts.Count == 0 ? "" : $" ({string.Join(", ", parts)})";
}

string Translate(string name)
{
    if (names.TryGetValue(Key(name), out var de)) return de;
    // "Hardy (=)", "Slot #1 - Liechi Berry", "Battle: Mew", "Pikachu (Male)"
    var m = Regex.Match(name, @"^(Slot #\d - |Battle: )?(.+?)( \([^)]*\))?$");
    if (m.Success && names.TryGetValue(Key(m.Groups[2].Value), out de))
        return m.Groups[1].Value.Replace("Slot #", "Platz ").Replace("Battle: ", "Kampf gegen ") + de + m.Groups[3].Value.Replace("(Male)", "(♂)").Replace("(Female)", "(♀)");
    return name;
}

static string GroupName(string name)
{
    if (name.Length == 0) return "Weitere Cheats";
    foreach (var (en, de) in Tables.GroupWords) name = Regex.Replace(name, en, de, RegexOptions.IgnoreCase);
    return Regex.Replace(name, @"\s+", " ").Trim(' ', '-');
}

static string Key(string s) => Regex.Replace(s.ToLowerInvariant().Replace("é", "e"), "[^a-z0-9♀♂%]", "");

static Dictionary<string, string> LoadNames(string folder)
{
    var result = new Dictionary<string, string>();
    foreach (var file in new[] { "pokemon_species_names", "item_names", "move_names", "nature_names", "type_names", "ability_names" })
    {
        var rows = File.ReadLines(Path.Combine(folder, file + ".csv")).Skip(1).Select(l => l.Split(',')).Where(p => p.Length >= 3 && p[1] is "6" or "9").ToList();
        var german = rows.Where(r => r[1] == "6").GroupBy(r => r[0]).ToDictionary(g => g.Key, g => g.First()[2].Trim('"'));
        foreach (var r in rows.Where(r => r[1] == "9"))
            if (german.TryGetValue(r[0], out var de) && de.Length > 0) result.TryAdd(Key(r[2].Trim('"')), de);
    }
    return result;
}

record Cheat(string Name, string Code, string Keys, string Flag);
record Group(string Name, bool Exclusive, List<Cheat> Cheats);

static class Tables
{
    /// <summary>Variablen, die src/DexHub.Core/Cheats/GameBoyCheats.cs benutzt.</summary>
    public static readonly string[] GameBoyVariables =
    [
        "wPlayerMoney", "wPlayerCoins", "wObtainedBadges", "wNumBagItems", "wPokedexOwned", "wPokedexSeen", "wNumSafariBalls", "wSafariSteps",
        "wIsInBattle", "wCurOpponent", "wCurEnemyLevel", "wEnemyMonActualCatchRate", "wStatusFlags5", "wSimulatedJoypadStatesIndex", "wNumberOfNoRandomBattleStepsLeft",
        "wMoney", "wCoins", "wJohtoBadges", "wKantoBadges", "wNumItems", "wNumBalls", "wTMsHMs", "wPokedexCaught", "wSafariBallsRemaining",
        "wBattleMode", "wBattleType", "wTempWildMonSpecies", "wEnemyMonCatchRate", "wTilePermissions", "wTileDown", "wWildEncounterCooldown", "wLinkMode", "wLinkState",
        "wBattleMonHP", "wBattleMonMaxHP", "wBattleMonPP", "wEnemyMonHP", "wPartyCount", "wPartySpecies", "wPartyMon1Level", "wPartyMon1Happiness",
    ];

    /// <summary>Die bekannten Cheats, in der Reihenfolge der Anzeige. Muster gilt für "Gruppe/Name".</summary>
    public static readonly (Regex Pattern, string German)[] Known = Array.ConvertAll<(string, string), (Regex, string)>(
    [
        (@"/(Max/Infinite Money|Max\.? Money|Max\. Geld.*|Infinite Money|Infinite Cash|Money 999998|99\.999 Pokedollar)( \(AR.*| v\d\.\d|, Game.*)?$", "Unendlich Geld"),
        (@"/(Max/Infinite Coins|Infinite Coins( For Coin Case)?|9999 Spielmunzen|Max Coins|9,999 Coins)$", "Unendlich Münzen"),
        (@"/(Max/Infinite Battle Points|Max BP( \(Select\))?|BP9999.*|9999 GP für die Kampfzone)$", "Unendlich Gewinnpunkte"),
        (@"/(Walk Thr(ough|u) Walls.*|\(Hold R\) ?Walk ?through Walls?.*)$", "Durch Wände gehen"),
        (@"/(100% ?Catch( Rate)?|100% Capture Ratio)( v\d\.\d| Unknown Version)?$", "Jeder Ball fängt sicher"),
        (@"/(Catch Trainer'?s Pok[eé]mon.*)$", "Trainer-Pokémon fangen"),
        (@"/(.*Wild Shiny Encounters.*|Wild Pok[eé]mon are Shiny|Wilde Pokemon sind Shiny|Hold Select to Encounter Shiny Pokemon|\(START\+L\) ?Wild Pokemon Shiny.*|Shiny Pokemon with radar \(Always\).*|Poke Radar Shiny Pokemon)$", "Wilde Pokémon schillern"),
        (@"/(Remove Shiny Lock)$", "Schillernd auch bei gesperrten Pokémon"),
        (@"/(No Random Battles?|No Wild Battles if Running|No Wild Pok[eé]mon( Encounters| \(.*)?|No Encounters?(, .*)?|Disable Pokemon Spawning)( v\d\.\d)?$", "Keine wilden Pokémon"),
        (@"/(Ignore Trainer Battles|No Forced Trainer Battles.*|Can't Be Stopped By Trainers|Never Get Stopped by Trainers.*|Skip Trainer Battles)$", "Trainer übersehen dich"),
        (@"/(Rebattle Trainers.*|Rematch Trainers.*)$", "Trainer erneut bekämpfen"),
        (@"/(Max/Inf(inite)? HP.*|Infinite (HP|Health)( \(In Battle\)| Stadium.*)?|HP Never Decrease|Full HP|P1 Infinite Health)$", "Unendlich KP"),
        (@"/(Infinite PP|PP Never Decreases?|Max/Inf AP.*)$", "Unendlich AP"),
        (@"/(One Hit Kills?.*|1-Hit Kill|Instant Kill|Set Opponent's Pokemon HP to One|Enemy 1 HP)$", "Gegner sofort besiegt"),
        (@"/(Maximize Stats in Battle|Max Stats)$", "Maximale Werte"),
        (@"/(Instant Level 100.*|Level 100|All Lvl 100 after Battle.*)$", "Level 100"),
        (@"Experience Multiplier Codes/x?(2|10|100|16)$|/EXP x10 after battle.*", "Mehr Erfahrung"),
        (@"/(Experience Share.*|Exp Share)$", "EP-Teiler für alle"),
        (@"/(Complete Badges|All Badges|Have All Badges)$", "Alle Orden"),
        (@"/(Sonderbonbon x99 im PC|Top Lv Up Items x999)$", "Sonderbonbons ×99"),
        (@"/(Meisterball x99.*|999 master balls in slot 1)$", "Meisterbälle ×99"),
        (@"All Items Codes/Items$|/(All Items( \(.*)?|\(SELECT \+ UP\)All ITEMS.*|Items and Balls you own x255|99x Owned Items|All Items in Storage|Item Pack.*)$", "Alle Items"),
        (@"All Items Codes/Medicines$|/(All Medicines|\(SELECT \+ UP\)All MEDICINE.*|Med pack items you own.*|99x Owned Medicine Items)$", "Alle Medizin-Items (auch Sonderbonbons)"),
        (@"All Items Codes/Poke Balls.*|/(Have All Pokeballs.*)$", "Alle Bälle"),
        (@"All Items Codes/(TMs and HMs|TMs/HMs)$|/(Have All TMs/HMs.*|All TMs|All HMs|\(SELECT \+ UP\)All TMs.*|Have/Infinite All Tms.*)$", "Alle TMs und VMs"),
        (@"All Items Codes/Berries$|/(All Berries|\(SELECT \+ UP\)All BERRIES.*|Berries you own.*|99x Owned Berries)$", "Alle Beeren"),
        (@"All Items Codes/Key Items.*", "Alle Basis-Items"),
        (@"/(\(SELECT \+ UP\)All Z-Crystal.*)$", "Alle Z-Kristalle"),
        (@"/(\(SELECT \+ UP\)All Clothes.*)$", "Alle Kleidungsstücke"),
        (@"/(Complete (National )?Pokedex|All Pokemon Seen and Caught.*)$", "Pokédex vollständig"),
        (@"/(Enable National (Pokedex|Dex).*|Obtain National Dex.*)$", "Nationaler Pokédex"),
        (@"/(Fast Egg Hatch.*|Quick Egg Hatch(ing)?|Egg Instant Hatch.*|Schnell Eier schlüpfen|Egg Hatch)$", "Eier schlüpfen sofort"),
        (@"/(Instant Egg in Day Care.*|Receive Egg from Day ?Care.*|\((Hold )?START\)Receive Egg.*|Get An Egg from Egg/Day Care.*)$", "Sofort ein Ei in der Pension"),
        (@"/(Any Pok[eé]mon Can Learn Any TM/HM|Pok[eé]mon Can Learn Any HM/TM.*|Learn Any TM/HM)$", "Jedes Pokémon lernt jede TM/VM"),
        (@"/(HM Moves Are Erasable)$", "VM-Attacken verlernbar"),
        (@"/(Max Happiness)$", "Maximale Freundschaft"),
        (@"/(Have Pokerus|Pokerus( Code)?)$", "Pokérus"),
        (@"/(Wild Pokemon Have Max IVs)$", "Wilde Pokémon mit perfekten DV"),
        (@"/(Enable 250 Repel Steps|Repel 255 Steps)$", "Schutz hält 250 Schritte"),
        (@"/(Enable Running Shoes|Immer Rennen)$", "Turbotreter"),
        (@"/(x2 Movement Speed|Double Walking Speed|Have Bike Movement Speed|Walk ?& ?Run Speed.*)$|Movement Speed Multiplier Codes/x2$", "Schneller laufen"),
        (@"/(Instant Messages?|Instant Text Display|Increase Text Speed|Instant Messages v\d\.\d)$", "Texte sofort anzeigen"),
        (@"/(Fly Anywhere|Can Fly Even.*|All Flying Locations)$", "Überallhin fliegen"),
        (@"/(.*Access (the )?PC from .*)$", "PC überall öffnen"),
        (@"/(Box Pok[eé]mon Clone.*|Clone Pok[eé]mon in PC|Party Pok[eé]mon Clone.*)$", "Pokémon klonen"),
        (@"/(Pokemon Become Shiny.*|Shiny Pokemon|Hatch Shiny Pokemon)$", "Pokémon schillernd machen"),
        (@"/(Battle Pokemon Modifier|Wild Pokemon( and Level)? Modifier.*)$", "Wildes Pokémon aussuchen (über Taschenrechner/Geld)"),
        (@"/(1st Pokemon - Infinite HP)$", "Unendlich KP (Anführer)"),
        (@"/(Disable Hunger|Max/Infinite Belly|Max Belly.*|Full Belly)$", "Nie Hunger"),
        (@"/(Easy Recruit|100% Recruit Rate)$", "Jedes Pokémon schließt sich an"),
        (@"/(Enable All Dungeons.*)$", "Alle Dungeons"),
        (@"/(View Everything on Dungeon Map|Start Every Floor With Full Map)$", "Ganze Karte sichtbar"),
        (@"/(Always Revive if Knocked Out)$", "Immer wiederbelebt"),
        (@"/(Infinite (Balls|Pokéballs))$", "Unendlich Bälle"),
        (@"/(Infinite (Time|Tries.*))$", "Unendlich Zeit"),
        (@"/(Have All Levels|All Levels)$", "Alle Strecken"),
        (@"/(All Pokm?[eé]?mon Have Max Hp|P1 All Pokemon Level 100)$", "Alle eigenen Pokémon auf Level 100"),
        (@"/(60 FPS)$", "60 Bilder pro Sekunde"),
        (@"/(16:9 Widescreen|Widescreen \(16:9\))$", "Breitbild (16:9)"),
    ], x => (new Regex(x.Item1, RegexOptions.IgnoreCase | RegexOptions.Compiled), x.Item2));

    /// <summary>
    /// Action-Replay-Codes für die europäischen Versionen von Colosseum und XD, entschlüsselt (Prüfsummen stimmen).
    /// Quelle: almarsguides.com. Die Master-Codes braucht Dolphin nicht.
    /// </summary>
    public static readonly (string Id, string Name, string Keys, string Code)[] GameCube =
    [
        ("GC6P01", "Unendlich Geld", "", "424C8268+057A05F5+424C8268+057BE0FF"),
        ("GC6P01", "Unendlich Poké-Coupons", "", "424C8268+057C05F5+424C8268+057DE0FF"),
        ("GC6P01", "Unendlich KP", "", "024BBE32+000003E7+024BBF86+000003E7"),
        ("GC6P01", "Gegner sofort besiegt", "", "324C107A+00000001+024C107A+00000001+324C11CC+00000001+024C11CC+00000001"),
        ("GC6P01", "Gegner haben nur 1 KP", "", "144C1078+00000000+044C1078+00000001+144C11CC+00000000+044C11CC+00000001"),
        ("GC6P01", "Jedes gegnerische Pokémon lässt sich krallen", "", "024C10C8+00000007+044C10CC+00000BB8+024C121C+00000007+044C121C+00000BB8"),
        ("GC6P01", "Jede Attacke gewinnt sofort", "", "00000000+824C107A+00000000+000600AA"),
        ("GC6P01", "Ein Schritt zählt als 256", "", "041F1CC4+28000001"),
        ("GC6P01", "Item im Beutel ändern", "L oder R, Menge: Z+L oder Z+R", "04018CD8+4BFE9F28+04146DB8+38000001+04002C00+7C16B800+04002C04+40820060+04002C08+3D008000+04002C0C+61082CF0+04002C10+82C80000+04002C14+2C030000+04002C18+41820020+04002C1C+8ADEFFD4+04002C20+56C30FBE+04002C24+8ADEFFDA+04002C28+72D60006+04002C2C+41820038+04002C30+3AD6FFFD+04002C34+92C80000+04002C38+7CB81A2E+04002C3C+7CA5B214+04002C40+28050223+04002C44+40810008+04002C48+38A00001+04002C4C+2C050001+04002C50+40800008+04002C54+38A00223+04002C58+7CB81B2E+04002C5C+60630002+04002C60+7CB81B2E+04002C64+38600000+04002C68+48016074"),
        ("GXXP01", "Höchstes Geld", "L", "7A47F10C+00000040+4247F338+047205F5+4247F33C+0473E0FF"),
        ("GXXP01", "Höchste Poké-Coupons", "L", "7A47F10C+00000040+4247F338+047405F5+4247F338+0475E0FF"),
        ("GXXP01", "Viel mehr Erfahrung", "R", "3A47F10C+00000020+4247F0C8+0025270F"),
    ];

    public const string ExclusiveGroups = @"Modifier|Multiplier|Nature Codes|Text Speed|Weather Codes|Encounter Rate|Game Time|Chances|Play As|Music Mod|Season|Movement Codes$";

    public static readonly (string, string)[] GroupWords =
    [
        ("Union Room and Wi-Fi Club Character Modifier Codes", "Figur im Kontaktklub"),
        ("Wi-Fi Arena Background Modifier Codes", "Hintergrund der Wi-Fi-Arena"),
        ("Other Miscellaneous Codes", "Sonstiges 2"), ("Miscellaneous Codes", "Sonstiges"),
        (@"Wild Pokemon IV Modifier For Hidden Powers", "Kraftreserve wilder Pokémon"),
        ("Wild Pokemon Nature Modifier Codes", "Wesen wilder Pokémon"), ("Wild Pokemon Level Modifier Codes", "Level wilder Pokémon"),
        ("Wild Pokemon Modifier( Codes)?", "Wildes Pokémon aussuchen"),
        (@"Starter #(\d) Modifier", "Starter $1 aussuchen"), ("Starter Modifier", "Starter aussuchen"),
        (@"Pokemon #(\d) Move #(\d) Modifier Codes", "Pokémon $1, Attacke $2"), (@"Pokemon #(\d) Modifier Codes", "Pokémon $1 aussuchen"),
        (@"Pokemon Marking Codes - Move (\d) Modifier", "Attacke $1 (per Markierung in der Box)"),
        ("Marking Codes - Nature Modifier", "Wesen (per Markierung in der Box)"), ("Ability Marking Codes", "Fähigkeit (per Markierung in der Box)"),
        ("Pokemon Marking Codes", "Pokémon ändern (per Markierung in der Box)"),
        ("Trainer Gender Modifier Codes", "Geschlecht der Spielfigur"), ("Experience Multiplier Codes", "Erfahrung vervielfachen"),
        ("Reward Money Multiplier Codes", "Belohnung vervielfachen"), ("Rescue Points Multiplier Codes", "Retterpunkte vervielfachen"),
        ("EV Multiplier Codes", "Fleiß-Punkte vervielfachen"), ("Money Multiplier Codes", "Preisgeld vervielfachen"), ("Movement Speed Multiplier Codes", "Lauftempo"),
        ("Battle Frontier Codes", "Kampfzone"), ("Battle Subway Codes", "Kampfmetro"), ("Game Enhancer Codes", "Spiel beschleunigen"), ("Game Time Codes", "Spielzeit"),
        ("Egg and Day Care Codes|Egg and Clone Codes|Day Care Codes", "Eier und Pension"), ("Check/View Stats Codes", "Werte ansehen"), ("Currency Codes", "Geld und Münzen"),
        ("Bypass Stat Limit Codes", "Grenzen für Werte aufheben"), ("Encounter Rate Codes", "Häufigkeit wilder Pokémon"), ("Chances of Encounter Codes", "Häufigkeit wilder Pokémon"),
        ("Encounter Codes", "Begegnungen"), ("Overworld Codes", "Unterwegs"), ("Pokemon Related Codes|Pokemon Codes", "Pokémon"), ("All Items Codes|Items and Unlock Codes", "Items und Freischalten"),
        ("Rebattle Codes", "Legendäre erneut bekämpfen"), ("Pokedex Codes", "Pokédex"), ("Underground Item Codes", "Untergrund: Items"), ("Underground Codes", "Untergrund"),
        ("Secret Base Codes", "Geheimbasis"), ("Battle and Trainer Codes|Battle Codes", "Kampf"), (@"Pokemon Type #(\d) Modifier Codes \(Battle\)", "Typ $1 im Kampf"),
        ("Hallowed Tower Codes", "Turm der Ruhenden"), ("Poke Radar/Vs. Seeker Codes", "Pokéradar und Kampffahnder"), ("Change Text Speed Codes", "Textgeschwindigkeit"),
        (@"(Male|Female) \+ Nature Modifier", "Wesen und Geschlecht ($1)"), ("Nature Codes", "Wesen"), ("Movement Codes", "Bewegung"), ("Contest Codes", "Wettbewerb"), ("Great Marsh Codes", "Großmoor"),
        ("Safari Zone Codes", "Safari-Zone"), ("Badge Polish Modifier Codes", "Orden polieren"), (@"Mystery Gift Items \(Battle Revolution\)", "Geheimgeschenk: Items (Battle Revolution)"),
        ("Mystery Gift Items", "Geheimgeschenk: Items"), ("Mystery Gift Pokemon", "Geheimgeschenk: Pokémon"), ("Trainer Battle Music Mod Codes", "Kampfmusik"),
        ("Cute Charm Glitch Codes", "Charmebolzen-Trick für Schillernde"), (@"Honey Tree - (.*) Codes", "Honigbaum: $1"), ("Widescreen Codes", "Breitbild"), ("Season Modifier", "Jahreszeit"),
        ("View and Camera Codes|View Codes", "Kamera"), ("Join Avenue Codes", "Einklang-Allee"), ("Weather Codes", "Wetter"), ("Event Codes", "Ereignisse"), ("Entralink Items", "Kontaktebene: Items"),
        ("Pokewalker Codes", "Pokéwalker"), ("Pokeathlon Codes", "Pokéathlon"), ("PokeGear Color Theme Codes", "PokéCom-Farben"), ("PokeGear Codes", "PokéCom"), ("RNG Abuse Codes", "Zufallszahlen"),
        ("Voltorb Flip Codes", "Voltofalle"), ("Play As", "Spielfigur:"), ("Dungeon Party Codes", "Dein Team im Dungeon"), ("Dungeon Modifier Codes", "Dungeon aussuchen"), ("Dungeon Codes", "Dungeon"),
        ("Dungeons Floor Modifier Codes", "Ebene aussuchen"), ("Team Stats Codes", "Werte des Teams"), ("Guild Rank Modifier Codes", "Gildenrang"), ("Adventure Log Codes", "Abenteuer-Logbuch"), ("Bonus Abilities", "Bonusfähigkeiten"),
        ("Black City and White Forest Dwellers Modifier Codes", "Bewohner von Schwarzer Stadt und Weißem Wald"), ("Black City and White Forest Codes", "Schwarze Stadt und Weißer Wald"),
        ("Generation", "Gen"), ("Legendary", "Legendäre"), ("Pokemon", "Pokémon"), (" Modifier Codes| Codes$", ""),
    ];
}
