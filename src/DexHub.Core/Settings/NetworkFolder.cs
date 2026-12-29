using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DexHub.Core.Settings;

/// <summary>
/// Findet einen ROM-Ordner auf einem Netzlaufwerk wieder.
/// KDE hängt Freigaben unter /run/user/1000/kio-fuse-XXXXXX/smb/server/… ein, und XXXXXX ist nach jeder
/// Anmeldung ein anderer Zufallsname. Ein gemerkter Pfad stimmt nach einem Neustart also nie mehr.
/// GNOME benutzt feste Pfade (gvfs), dort muss die Freigabe nur wieder verbunden werden.
/// </summary>
public static partial class NetworkFolder
{
    [GeneratedRegex(@"^(?<base>/run/user/\d+)/kio-fuse-[^/]+/(?<rest>(?<scheme>[a-z][a-z0-9+.-]*)/(?<path>.+?))/*$")]
    private static partial Regex KioFuse();

    [GeneratedRegex(@"^/run/user/\d+/gvfs/smb-share:server=(?<server>[^,/]+),share=(?<share>[^,/]+)")]
    private static partial Regex GvfsSmb();

    /// <summary>
    /// Gibt den aktuell gültigen Pfad zurück oder null, wenn der Ordner nicht erreichbar ist.
    /// Kann bei Netzlaufwerken einige Sekunden dauern – nicht im UI-Thread aufrufen.
    /// </summary>
    public static string? Resolve(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        if (Directory.Exists(folder)) return folder;
        if (!OperatingSystem.IsLinux()) return null;

        // Freigabe schon verbunden, nur unter einem neuen Namen?
        if (FindMounted(folder) is { } mounted) return mounted;

        // KDE bitten, die Freigabe zu verbinden (gespeicherte Zugangsdaten nutzt KDE selbst)
        if (KioUrl(folder) is { } url)
        {
            var json = Run("busctl", "--user", "--json=short", "call", "org.kde.KIOFuse", "/org/kde/KIOFuse",
                "org.kde.KIOFuse.VFS", "mountUrl", "s", url);
            return ParseBusctlPath(json) is { } path && Directory.Exists(path) ? path : FindMounted(folder);
        }

        if (GvfsSmb().Match(folder) is { Success: true } gvfs)
        {
            Run("gio", "mount", $"smb://{gvfs.Groups["server"].Value}/{gvfs.Groups["share"].Value}");
            if (Directory.Exists(folder)) return folder;
        }
        return null;
    }

    /// <summary>Derselbe Ordner unter einem anderen kio-fuse-Namen.</summary>
    public static string? FindMounted(string folder)
    {
        var match = KioFuse().Match(folder);
        if (!match.Success) return null;
        try
        {
            return Directory.EnumerateDirectories(match.Groups["base"].Value, "kio-fuse-*")
                .Select(mount => Path.Combine(mount, match.Groups["rest"].Value))
                .FirstOrDefault(Directory.Exists);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>"/run/user/1000/kio-fuse-abc/smb/server/ROMs" -> "smb://server/ROMs"</summary>
    public static string? KioUrl(string folder)
    {
        var match = KioFuse().Match(folder);
        if (!match.Success) return null;
        // Der Rechnername (evtl. "name@server") bleibt, wie er ist; der Rest wird für die Adresse kodiert
        var parts = match.Groups["path"].Value.Split('/');
        return match.Groups["scheme"].Value + "://" + string.Join('/', parts.Select((p, i) => i == 0 ? p : Uri.EscapeDataString(p)));
    }

    /// <summary>Antwort von busctl: {"type":"s","data":["/run/user/…"]}</summary>
    public static string? ParseBusctlPath(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.GetProperty("data")[0].GetString();
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    private static string? Run(string program, params string[] args)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, args)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardInput = true, // keine Rückfragen im Terminal
            });
            if (process is null) return null;
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(20_000))
            {
                process.Kill();
                return null;
            }
            return process.ExitCode == 0 ? output.Result : null;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DexHub] {program}: {ex.Message}");
            return null;
        }
    }
}
