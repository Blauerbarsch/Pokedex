using System.Text;

namespace DexHub.Core.Cheats;

/// <summary>
/// Cheat-Dateien für Emulatoren, die Cheats nur beim Spielstart aus einer Datei lesen: Citra (3DS) und Dolphin (GameCube, Wii).
/// Steht dort schon etwas Eigenes drin, bleibt es unverändert; DexHub fasst nur die eigenen Einträge an.
/// </summary>
public static class CheatFiles
{
    private const string Mark = "DexHub: ";

    /// <summary>Schreibt die eingeschalteten Cheats. Ohne Cheats und ohne fremde Einträge verschwindet die Datei.</summary>
    public static void Write(string folder, CheatList list, string console, IEnumerable<Cheat> active)
    {
        if (!IsSafeId(list.GameId)) return;
        bool citra = console == "3ds";
        var path = Path.Combine(folder, list.GameId + (citra ? ".txt" : ".ini"));
        var old = File.Exists(path) ? File.ReadAllText(path) : "";
        var text = citra ? Citra(old, active) : Dolphin(old, active);
        if (text == old) return;
        if (text.Length == 0) { File.Delete(path); return; }
        Directory.CreateDirectory(folder);
        File.WriteAllText(path + ".tmp", text, new UTF8Encoding(false));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// <summary>Die Kennung stammt aus der Spieldatei und wird zum Dateinamen.</summary>
    private static bool IsSafeId(string id) => id.Length is 6 or 16 && id.All(char.IsAsciiLetterOrDigit);

    private static IEnumerable<string> CodeLines(Cheat cheat) => Lines(cheat.Code!.Split('+'));

    /// <summary>Je zwei Hälften eine Zeile; verschlüsselte Action-Replay-Codes (mit Bindestrich) stehen allein, Dolphin entschlüsselt sie.</summary>
    internal static IEnumerable<string> Lines(string[] words)
    {
        for (int i = 0; i < words.Length; i++)
            if (words[i].Contains('-')) yield return words[i];
            else if (i + 1 < words.Length) yield return words[i] + " " + words[++i];
    }

    private static string Name(Cheat cheat) => Mark + cheat.Name.Replace('[', '(').Replace(']', ')').Replace('$', ' ');

    private static List<string> Lines(string text) => text.Length == 0 ? [] : [.. text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n')];

    /// <summary>[Name], *citra_enabled, Codezeilen.</summary>
    internal static string Citra(string old, IEnumerable<Cheat> active)
    {
        var result = new List<string>();
        bool ours = false;
        foreach (var line in Lines(old))
        {
            if (line.StartsWith('[')) ours = line.StartsWith("[" + Mark, StringComparison.Ordinal);
            if (!ours) result.Add(line);
        }
        foreach (var cheat in active)
        {
            result.Add($"[{Name(cheat)}]");
            result.Add("*citra_enabled");
            result.AddRange(CodeLines(cheat));
            result.Add("");
        }
        return Join(result);
    }

    /// <summary>Codes unter [ActionReplay], eingeschaltete Namen unter [ActionReplay_Enabled].</summary>
    internal static string Dolphin(string old, IEnumerable<Cheat> active)
    {
        var sections = new List<(string Name, List<string> Lines)> { ("", []) };
        bool ours = false;
        foreach (var line in Lines(old))
        {
            if (line.StartsWith('[')) { sections.Add((line.Trim(), [])); ours = false; continue; }
            if (line.StartsWith('$')) ours = line.StartsWith("$" + Mark, StringComparison.Ordinal);
            if (!ours) sections[^1].Lines.Add(line);
        }
        List<string> Section(string name)
        {
            if (!sections.Any(s => s.Name == name)) sections.Add((name, []));
            return sections.First(s => s.Name == name).Lines;
        }
        foreach (var cheat in active)
        {
            var codes = Section("[ActionReplay]");
            codes.Add("$" + Name(cheat));
            codes.AddRange(CodeLines(cheat));
            Section("[ActionReplay_Enabled]").Add("$" + Name(cheat));
        }
        sections.RemoveAll(s => s.Name.StartsWith("[ActionReplay", StringComparison.Ordinal) && s.Lines.All(string.IsNullOrWhiteSpace));
        return Join(sections.SelectMany(s => s.Name.Length == 0 ? s.Lines : s.Lines.Prepend(s.Name)));
    }

    private static string Join(IEnumerable<string> lines)
    {
        var text = string.Join('\n', lines).TrimEnd('\n');
        return text.Length == 0 ? "" : text + "\n";
    }
}
