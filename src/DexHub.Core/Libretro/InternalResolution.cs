using System.Text.RegularExpressions;

namespace DexHub.Core.Libretro;

/// <summary>
/// Übersetzt „innere Auflösung 2x, 3x …“ in die Option des jeweiligen Cores. Gewählt wird nur aus den Werten,
/// die der Core selbst anbietet; gibt es den genauen Faktor nicht, der nächstkleinere.
/// </summary>
public static partial class InternalResolution
{
    private const string N64 = "mupen64plus-43screensize", GameCube = "dolphin_efb_scale", N3ds = "citra_resolution_factor";
    public const string DsScale = "melonds_opengl_resolution", DsRenderer = "melonds_render_mode", DsCompute = "compute", DsOpenGl = "opengl";

    public static readonly string[] Keys = [N64, GameCube, N3ds, DsScale, DsRenderer];

    public static bool Supports(string coreName) =>
        coreName.StartsWith("mupen64plus", StringComparison.Ordinal) || coreName.StartsWith("dolphin", StringComparison.Ordinal)
        || coreName.StartsWith("citra", StringComparison.Ordinal) || coreName.StartsWith("melondsds", StringComparison.Ordinal);

    /// <summary>
    /// Werte, die in den Einstellungen zur Wahl stehen. „opengl“ fehlt beim DS: Es hat gegenüber „compute“ nur den
    /// Nachteil der schwarzen Punkte und wird von selbst benutzt, wenn die Grafikkarte „compute“ nicht kann.
    /// </summary>
    public static string[] Offered(string key, string[] values) =>
        key == DsRenderer && values.Contains(DsCompute) ? values.Where(v => v != DsOpenGl).ToArray() : values;

    /// <summary>null = diese Option hat nichts mit der Auflösung zu tun oder soll beim Standard bleiben.</summary>
    public static string? Choose(string key, IReadOnlyList<string> values, int scale)
    {
        if (scale <= 0 || !Keys.Contains(key)) return null;
        // DS: nur die Grafikkarte kann höher auflösen; das Original rechnet weiter der Prozessor. „opengl“ lässt an
        // schrägen Kanten Lücken zwischen Bodenstücken (schwarze Punkte), „compute“ nicht, braucht aber OpenGL 4.3
        if (key == DsRenderer) return scale > 1 ? values.Contains(DsCompute) ? DsCompute : values.FirstOrDefault(v => v == DsOpenGl) : null;

        return values
            .Select(v => (Value: v, Factor: FactorOf(key, v)))
            .Where(v => v.Factor > 0 && v.Factor <= scale)
            .OrderByDescending(v => v.Factor)
            .Select(v => v.Value)
            .FirstOrDefault();
    }

    /// <summary>„x2 (1280 x 1056)“, „2x“, „2“ → 2; beim N64 „640x480“ → 2 (Original: 240 Zeilen).</summary>
    private static double FactorOf(string key, string value)
    {
        if (key == N64) return SizePattern().Match(value) is { Success: true } size ? int.Parse(size.Groups[1].Value) / 240.0 : 0;
        return NumberPattern().Match(value) is { Success: true } number ? int.Parse(number.Value) : 0;
    }

    [GeneratedRegex(@"^\d+x(\d+)")] private static partial Regex SizePattern();
    [GeneratedRegex(@"\d+")] private static partial Regex NumberPattern();
}
