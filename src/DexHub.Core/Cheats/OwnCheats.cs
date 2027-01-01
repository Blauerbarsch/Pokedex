using System.Text.Json;
using System.Text.RegularExpressions;
using DexHub.Core.Models;
using DexHub.Core.Settings;

namespace DexHub.Core.Cheats;

/// <summary>Selbst eingegebene Cheats, gespeichert pro Benutzer und Spiel.</summary>
public static partial class OwnCheats
{
    public const string Group = "Eigene Cheats";

    private sealed record Entry(string Name, string Code);

    public static Cheat Create(string name, string code) => new() { Id = Group + "/" + name, Group = Group, Name = name, Code = code };

    public static bool IsSupported(Platform platform) => platform is not (Platform.PokemonMini or Platform.Unknown);

    /// <summary>Welche Schreibweise der Emulator dieser Konsole versteht.</summary>
    public static string FormatHint(Platform platform) => platform switch
    {
        Platform.GameBoy or Platform.GameBoyColor => "GameShark (019947D3) oder Game Genie (00A-17B-C49), je Zeile ein Code",
        Platform.GameBoyAdvance => "GameShark/Action Replay (XXXXXXXX YYYYYYYY) oder CodeBreaker (XXXXXXXX YYYY), je Zeile ein Code. Braucht der Cheat einen Master-Code, gehört der in die ersten Zeilen.",
        Platform.NintendoDS => "Action Replay (XXXXXXXX YYYYYYYY), je Zeile ein Code",
        Platform.Nintendo64 => "GameShark (XXXXXXXX YYYY), je Zeile ein Code",
        Platform.GameCube or Platform.Wii => "Action Replay, entschlüsselt (XXXXXXXX YYYYYYYY) oder verschlüsselt (XXXX-XXXX-XXXXX), je Zeile ein Code. Gecko-Codes gehen nicht.",
        Platform.Nintendo3DS => "Gateway/Action Replay (XXXXXXXX YYYYYYYY), je Zeile ein Code",
        _ => "",
    };

    [GeneratedRegex("^[0-9A-F]{8} ?[0-9A-F]{8}$")] private static partial Regex Long();
    [GeneratedRegex("^[0-9A-F]{8} ?[0-9A-F]{4}$")] private static partial Regex Short();
    [GeneratedRegex("^[0-9A-F]{8}$")] private static partial Regex GameShark();
    [GeneratedRegex("^[0-9A-F]{3}-[0-9A-F]{3}(-[0-9A-F]{3})?$")] private static partial Regex GameGenie();
    [GeneratedRegex("^[0-9A-Z]{4}-[0-9A-Z]{4}-[0-9A-Z]{5}$")] private static partial Regex Encrypted();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    /// <summary>Bringt einen eingetippten oder eingefügten Code in die Form der Sammlung. Genau eins von beiden ist gesetzt.</summary>
    public static (string? Code, string? Problem) Normalize(Platform platform, string text)
    {
        var lines = text.ToUpperInvariant().Split(['\n', '\r', '+', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(l => Spaces().Replace(l.Replace(':', ' '), " ")).ToList();
        if (lines.Count == 0) return (null, "Es fehlt noch der Code.");

        // Aus der Sammlung kopiert: dort trennt das Plus auch die beiden Hälften einer Zeile
        if (platform is not (Platform.GameBoy or Platform.GameBoyColor) && lines.Count % 2 == 0
            && lines.Where((_, i) => i % 2 == 0).All(l => GameShark().IsMatch(l)) && lines.Where((_, i) => i % 2 == 1).All(l => l.Length is 4 or 8))
            lines = [.. lines.Chunk(2).Select(p => p[0] + " " + p[1])];

        var result = new List<string>();
        foreach (var line in lines)
        {
            if (Convert(platform, line) is { } code) { result.Add(code); continue; }
            if (line.Contains("XX") || line.Contains("YY") || line.Contains('?'))
                return (null, $"In „{line}“ stehen noch Platzhalter. Ersetze sie durch den Wert, den du willst.");
            return (null, $"„{line}“ ist kein Code, den diese Konsole versteht.");
        }
        if (platform is Platform.GameBoy or Platform.GameBoyColor && result.Select(c => c.Contains('-')).Distinct().Count() > 1)
            return (null, "GameShark und Game Genie bitte als zwei getrennte Cheats eingeben.");
        return (string.Join('+', result), null);
    }

    private static string? Convert(Platform platform, string line)
    {
        string Split(string separator) => line.Replace(" ", "").Insert(8, separator);
        switch (platform)
        {
            case Platform.GameBoy or Platform.GameBoyColor:
                if (GameGenie().IsMatch(line)) return line;
                // Der Core führt nur die Codeart 01 aus; 9x ist dasselbe mit Speicherbank
                if (!GameShark().IsMatch(line) || !(line.StartsWith("01", StringComparison.Ordinal) || line[0] == '9')) return null;
                return "01" + line[2..];
            case Platform.GameBoyAdvance: return Long().IsMatch(line) || Short().IsMatch(line) ? Split("+") : null;
            case Platform.Nintendo64: return Short().IsMatch(line) ? Split(" ") : null;
            case Platform.GameCube or Platform.Wii when Encrypted().IsMatch(line): return line;
            case Platform.GameCube or Platform.Wii or Platform.NintendoDS or Platform.Nintendo3DS: return Long().IsMatch(line) ? Split("+") : null;
            default: return null;
        }
    }

    /// <summary>Zum Bearbeiten wieder eine Zeile je Code.</summary>
    public static string ToLines(Platform platform, string code)
    {
        var words = code.Split('+');
        if (platform is Platform.GameBoy or Platform.GameBoyColor or Platform.Nintendo64) return string.Join('\n', words);
        return string.Join('\n', CheatFiles.Lines(words));
    }

    private static string PathFor(string profile, string romPath) =>
        Path.Combine(AppSettings.AppDataFolder, "cheats", AppSettings.SafeName(profile) + "_" + Path.GetFileName(romPath) + ".eigene.json");

    public static List<Cheat> Read(string profile, string romPath)
    {
        try
        {
            var path = PathFor(profile, romPath);
            if (File.Exists(path))
                return [.. (JsonSerializer.Deserialize<Entry[]>(File.ReadAllText(path)) ?? []).Where(e => e is { Name: not null, Code: not null })
                    .DistinctBy(e => e.Name).Select(e => Create(e.Name, e.Code))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.WriteLine("[DexHub] Eigene Cheats nicht gelesen: " + ex.Message);
        }
        return [];
    }

    /// <summary>Wirft bei Schreibfehlern: Der Benutzer soll erfahren, dass seine Eingabe nicht gespeichert ist.</summary>
    public static void Write(string profile, string romPath, IEnumerable<Cheat> cheats)
    {
        var path = PathFor(profile, romPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(cheats.Select(c => new Entry(c.Name, c.Code!))));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
