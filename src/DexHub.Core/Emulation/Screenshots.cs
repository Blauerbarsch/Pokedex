using System.Globalization;
using DexHub.Core.Settings;

namespace DexHub.Core.Emulation;

/// <summary>Bildschirmfotos aus dem Spiel (PNG in Originalauflösung), je Benutzer und Spiel in einem Ordner.</summary>
public static class Screenshots
{
    public static string FolderFor(string profile, string romPath) =>
        Path.Combine(AppSettings.ScreenshotsFolderFor(profile), Path.GetFileNameWithoutExtension(romPath));

    /// <summary>Alle Fotos eines Spiels, neueste zuerst.</summary>
    public static List<string> List(string folder) =>
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.png").OrderByDescending(Path.GetFileName, StringComparer.Ordinal).ToList()
            : [];

    public static string Write(string folder, ReadOnlySpan<uint> pixels, int width, int height, DateTime time)
    {
        Directory.CreateDirectory(folder);
        var name = time.ToString("yyyy-MM-dd_HH-mm-ss-fff", CultureInfo.InvariantCulture);
        var path = Path.Combine(folder, name + ".png");
        MiniPng.Write(path + ".tmp", pixels, width, height);
        File.Move(path + ".tmp", path, overwrite: true);
        return path;
    }

    /// <summary>Aufnahmezeit aus dem Dateinamen; bei fremden Bildern die Dateizeit.</summary>
    public static DateTime TimeOf(string path) =>
        DateTime.TryParseExact(Path.GetFileNameWithoutExtension(path), "yyyy-MM-dd_HH-mm-ss-fff",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : File.GetLastWriteTime(path);
}
