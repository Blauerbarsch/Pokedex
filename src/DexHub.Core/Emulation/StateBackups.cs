using System.Globalization;
using System.IO.Compression;
using DexHub.Core.Settings;

namespace DexHub.Core.Emulation;

/// <summary>Eine automatische Sicherung während des Spielens.</summary>
public sealed record StateBackup(string Path, DateTime Time)
{
    /// <summary>Vorschaubild (PNG), kann fehlen.</summary>
    public string PreviewPath => Path[..^StateBackups.Suffix.Length] + ".png";
}

/// <summary>
/// Automatische Sicherungen alle paar Minuten, je Spiel und Benutzer in einem eigenen Ordner.
/// Spielstand (.srm), Schnellspeicher-Plätze und die Fortsetzen-Sicherung werden nie angefasst.
///
/// Eine Merkdatei ("laeuft") liegt im Ordner, solange das Spiel läuft. Ist sie beim nächsten Start noch da,
/// wurde das Spiel nicht sauber beendet – nur dann wird die neueste Sicherung von selbst geladen.
/// </summary>
public static class StateBackups
{
    public const int Keep = 10;
    internal const string Suffix = ".state.gz";
    private const string TimeFormat = "yyyy-MM-dd_HH-mm-ss", MarkerName = "laeuft";

    public static string FolderFor(string profile, string romPath) =>
        Path.Combine(AppSettings.StatesFolderFor(profile), "Sicherungen", Path.GetFileNameWithoutExtension(romPath));

    /// <summary>Alle Sicherungen eines Spiels, neueste zuerst.</summary>
    public static List<StateBackup> List(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        var result = new List<StateBackup>();
        foreach (var file in Directory.EnumerateFiles(folder, "*" + Suffix))
        {
            // Nur Dateien mit unserem Namensmuster – alles andere im Ordner gehört uns nicht
            var name = Path.GetFileName(file)[..^Suffix.Length];
            if (DateTime.TryParseExact(name, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                result.Add(new StateBackup(file, time));
        }
        return result.OrderByDescending(b => b.Time).ToList();
    }

    /// <summary>Schreibt eine Sicherung und löscht die ältesten, bis nur noch <see cref="Keep"/> übrig sind.</summary>
    public static string Write(string folder, ReadOnlySpan<byte> state, DateTime time, Action<string>? writePreview = null)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, time.ToString(TimeFormat, CultureInfo.InvariantCulture) + Suffix);
        var tmp = path + ".tmp";
        using (var file = File.Create(tmp))
        using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
            gzip.Write(state);
        writePreview?.Invoke(new StateBackup(path, time).PreviewPath);
        File.Move(tmp, path, overwrite: true);

        foreach (var old in List(folder).Skip(Keep))
        {
            File.Delete(old.PreviewPath);
            File.Delete(old.Path);
        }
        return path;
    }

    public static byte[] Read(string path)
    {
        using var gzip = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        gzip.CopyTo(buffer);
        return buffer.ToArray();
    }

    // ---------- Merkdatei: lief das Spiel zuletzt bis zum Absturz? ----------

    public static void MarkRunning(string folder)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, MarkerName), "");
    }

    /// <summary>Sauber beendet – oder der Spielstand wurde von außen geändert (Tausch, Bank, Import).</summary>
    public static void ClearRunning(string folder)
    {
        var marker = Path.Combine(folder, MarkerName);
        if (File.Exists(marker)) File.Delete(marker);
    }

    /// <summary>
    /// Neueste Sicherung, falls das Spiel zuletzt abgestürzt ist und danach nicht mehr im Spiel gespeichert wurde.
    /// </summary>
    public static StateBackup? AfterCrash(string folder, string saveRamPath)
    {
        var marker = Path.Combine(folder, MarkerName);
        if (!File.Exists(marker) || List(folder).FirstOrDefault() is not { } newest) return null;
        var written = File.GetLastWriteTimeUtc(newest.Path);
        if (written < File.GetLastWriteTimeUtc(marker)) return null;
        if (File.Exists(saveRamPath) && File.GetLastWriteTimeUtc(saveRamPath) > written) return null;
        return newest;
    }
}
