using Avalonia;

namespace DexHub.App;

/// <summary>
/// Startparameter für ein einzelnes Spiel. Jedes Spiel läuft als eigener Prozess, weil ein
/// Emulator-Core pro Programm nur einmal geladen sein kann – so laufen mehrere Spiele gleichzeitig.
/// Aufruf: DexHub --play "rom.nds" --profile "Name" [--fresh] [--option key=value …]
/// </summary>
public sealed record PlayRequest(string RomPath, string Profile, bool Resume, Dictionary<string, string> Options, bool Fullscreen = false)
{
    public static PlayRequest? Parse(string[] args)
    {
        int i = Array.IndexOf(args, "--play");
        if (i < 0 || i + 1 >= args.Length) return null;

        string rom = args[i + 1], profile = Core.Settings.AppSettings.DefaultProfile;
        bool resume = true;
        var options = new Dictionary<string, string>();
        for (int a = 0; a < args.Length; a++)
        {
            if (args[a] == "--profile" && a + 1 < args.Length) profile = args[++a];
            else if (args[a] == "--fresh") resume = false;
            else if (args[a] == "--option" && a + 1 < args.Length)
            {
                var pair = args[++a];
                int eq = pair.IndexOf('=');
                if (eq > 0) options[pair[..eq]] = pair[(eq + 1)..];
            }
        }
        return new PlayRequest(rom, profile, resume, options, args.Contains("--fullscreen"));
    }
}

internal static class Program
{
    /// <summary>Gesetzt, wenn dieser Prozess nur ein Spiel zeigen soll.</summary>
    public static PlayRequest? Play { get; private set; }

    /// <summary>Mit "--bigpicture" startet DexHub direkt im Großbild-Modus (z. B. als Steam-Verknüpfung).</summary>
    public static bool StartInBigPicture { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        // Beim Schließen bricht Avalonia seine D-Bus-Verbindung ab, und deren Meldung kommt nach dem Ende des
        // UI-Threads an. Unbehandelt würde sie den Prozess beenden, bevor das Spiel fertig gesichert ist.
        System.Runtime.ExceptionServices.ExceptionHandling.SetUnhandledExceptionHandler(ex =>
            ex is TaskCanceledException && ex.StackTrace?.Contains("Tmds.DBus", StringComparison.Ordinal) == true);

        Play = PlayRequest.Parse(args);
        StartInBigPicture = args.Contains("--bigpicture");
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Wird auch vom Avalonia-Designer in der IDE benutzt
    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
        // Zum Testen der Shader ohne Grafikkarte (Mesa llvmpipe) – Avalonia lehnt Software-OpenGL sonst ab
        if (Environment.GetEnvironmentVariable("DEXHUB_SOFTWARE_GL") == "1")
            builder.With(new X11PlatformOptions { GlxRendererBlacklist = [] });
        return builder;
    }
}
