using System.IO.Compression;
using DexHub.Core.Models;

namespace DexHub.Core.Cheats;

/// <summary>
/// Sucht die Cheats zu einem Spiel zusammen: aus der eingebauten Sammlung (cheats.zip, gebaut mit scripts/BuildCheats.cs)
/// und die selbst gebauten für Gen 1 bis 3, die in jeder Sprache laufen.
/// </summary>
public static class CheatCatalog
{
    public const string KnownGroup = "Bekannte Cheats";

    public static CheatList Load(GameEntry game)
    {
        var platform = game.Info.Platform;
        if (platform == Platform.PokemonMini)
            return new([], "Für Pokémon Mini gibt es keine bekannten Cheats, und der Emulator kann auch keine.");

        using var zip = OpenZip();
        var id = CheatRomId.Read(game.RomPath, platform);
        var cheats = new List<Cheat>();
        string? note = null;
        switch (game.Info.SaveFormat)
        {
            case SaveFormat.Gen1 or SaveFormat.Gen2GoldSilver or SaveFormat.Gen2Crystal:
                cheats.AddRange(GameBoyCheats.Create(File.ReadAllBytes(game.RomPath), game.Info, name => ReadText(zip, name)));
                break;
            case SaveFormat.Gen3:
                cheats.AddRange(Gen3Cheats.Create(ReadText(zip, "namen/gen3.tsv")));
                note = "Geld, Items und Orden wirken, sobald du im Spiel einmal gespeichert hast.";
                break;
        }

        if (id is { } rom && Find(zip, rom) is { } file)
        {
            var own = cheats.Select(c => c.Name).ToHashSet();
            // Gleichnamige eigene Cheats gehen vor: Sie prüfen den Speicher, bevor sie schreiben
            cheats.AddRange(Parse(ReadText(zip, file)).Where(c => !(c.Known && own.Contains(c.Name))));
        }
        cheats = Order(cheats);

        bool restart = platform is Platform.GameCube or Platform.Wii or Platform.Nintendo3DS;
        if (!cheats.Any(c => !c.Master)) return new([], NothingFound(platform), restart) { GameId = id?.Id ?? "" };
        if (platform == Platform.GameBoyAdvance)
            note = (note + " Ausgeschaltete Codes wirken bei manchen Spielen bis zum nächsten Spielstart nach.").Trim();
        return new(cheats, note, restart) { GameId = id?.Id ?? "" };
    }

    private static string NothingFound(Platform platform) => platform switch
    {
        Platform.Nintendo64 => "Für diese Fassung gibt es keine bekannten Cheats. Codes gibt es nur für die englischen und die allgemeinen europäischen Versionen.",
        Platform.Wii => "Für dieses Spiel sind keine Cheats bekannt.",
        _ => "Für dieses Spiel oder diese Sprachversion sind keine passenden Cheats bekannt.",
    };

    // ---------- Sammlung ----------

    internal static ZipArchive OpenZip() =>
        new(typeof(CheatCatalog).Assembly.GetManifestResourceStream("DexHub.Core.Cheats.cheats.zip")
            ?? throw new InvalidOperationException("Cheat-Sammlung fehlt im Programm."));

    internal static string ReadText(ZipArchive zip, string name)
    {
        using var reader = new StreamReader(zip.GetEntry(name)?.Open() ?? throw new FileNotFoundException(name));
        return reader.ReadToEnd();
    }

    internal static string? Find(ZipArchive zip, CheatRomId id)
    {
        foreach (var line in ReadText(zip, "index.tsv").Split('\n'))
        {
            var p = line.Split('\t');
            if (p.Length >= 4 && p[1] == id.Console && p[2] == id.Id && (p[3] == "*" || p[3] == id.Revision)) return p[0];
        }
        return null;
    }

    /// <summary>Aufbau der Textdateien: siehe scripts/BuildCheats.cs.</summary>
    internal static List<Cheat> Parse(string text)
    {
        var result = new List<Cheat>();
        string group = "";
        bool exclusive = false;
        var used = new HashSet<string>();
        foreach (var line in text.Split('\n'))
        {
            if (line.Length == 0) continue;
            if (line[0] == '#' && !line.Contains('\t'))
            {
                exclusive = line.StartsWith("#!", StringComparison.Ordinal);
                group = line[(exclusive ? 2 : 1)..];
                continue;
            }
            var p = line.Split('\t');
            if (p.Length < 4) continue;
            string id = group + "/" + p[0], unique = id;
            for (int n = 2; !used.Add(unique); n++) unique = $"{id}#{n}";
            result.Add(new Cheat
            {
                Id = unique, Group = group, Name = p[0], Code = p[1], Keys = p[2],
                Known = p[3] == "s", Master = p[3] == "m", Exclusive = exclusive,
            });
        }
        return result;
    }

    /// <summary>Bekannte zuerst, danach die Gruppen in der Reihenfolge, in der sie auftauchen; Kennungen eindeutig.</summary>
    private static List<Cheat> Order(List<Cheat> cheats)
    {
        var order = new Dictionary<string, int> { [KnownGroup] = -1 };
        foreach (var c in cheats) order.TryAdd(c.Group, order.Count);
        return cheats.DistinctBy(c => c.Id).OrderBy(c => order[c.Group]).ToList();
    }
}
