using System.Text.Json;
using DexHub.Core.Settings;

namespace DexHub.Core.Cheats;

/// <summary>Welche Cheats eingeschaltet sind: eine kleine Datei pro Benutzer und Spiel.</summary>
public static class CheatStore
{
    private static string PathFor(string profile, string romPath) =>
        Path.Combine(AppSettings.AppDataFolder, "cheats", AppSettings.SafeName(profile) + "_" + Path.GetFileName(romPath) + ".json");

    /// <summary>Wurden in diesem Spiel schon einmal Cheats benutzt?</summary>
    public static bool Exists(string profile, string romPath) => File.Exists(PathFor(profile, romPath));

    public static HashSet<string> Read(string profile, string romPath)
    {
        try
        {
            var path = PathFor(profile, romPath);
            if (File.Exists(path)) return [.. JsonSerializer.Deserialize<string[]>(File.ReadAllText(path)) ?? []];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.WriteLine("[DexHub] Cheats nicht gelesen: " + ex.Message);
        }
        return [];
    }

    public static void Write(string profile, string romPath, IEnumerable<string> enabled)
    {
        try
        {
            var path = PathFor(profile, romPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(enabled.Order(StringComparer.Ordinal)));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine("[DexHub] Cheats nicht gemerkt: " + ex.Message);
        }
    }

    /// <summary>Alles ausschalten, falls in diesem Spiel etwas an war. true, wenn etwas an war.</summary>
    public static bool TurnOff(string profile, string romPath)
    {
        if (Read(profile, romPath).Count == 0) return false;
        Write(profile, romPath, []);
        return true;
    }
}
