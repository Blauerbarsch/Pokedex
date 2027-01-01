using SkiaSharp;

namespace DexHub.App.Video;

/// <summary>
/// Bild-Shader in SkSL (der Shader-Sprache von Skia). Skia übersetzt sie für die jeweilige Grafikschnittstelle
/// (OpenGL unter Linux, Direct3D über ANGLE unter Windows) – deshalb gleiches Ergebnis auf AMD, NVIDIA und Intel.
/// </summary>
/// <remarks>
/// Nur mit Grafikkarte benutzen: Zeichnet Skia 2.88 mit dem Prozessor, beendet ein SkSL-Shader das ganze Programm.
/// Diese SkSL-Fassung kennt außerdem weder step, smoothstep noch mod.
/// </remarks>
internal static class ScreenShaders
{
    /// <summary>Grundfarbe an Stelle p (in Spielpixeln): gleichmäßige Pixel, nur die Kanten sind einen Bildschirmpunkt weich.</summary>
    private static string EvenPixels(string at, string result) => $$"""
        {
            float2 p = {{at}};
            float2 cell = floor(p);
            float2 f = p - cell;
            float2 near = clamp(f * scale, 0.0, 0.5) + clamp((f - 1.0) * scale + 0.5, 0.0, 0.5);
            float2 q = cell + near - 0.5;
            float2 c = floor(q);
            half2 t = half2(q - c);
            half4 top = mix({{Texel("c")}}, {{Texel("c + float2(1.0, 0.0)")}}, t.x);
            half4 bottom = mix({{Texel("c + float2(0.0, 1.0)")}}, {{Texel("c + float2(1.0, 1.0)")}}, t.x);
            {{result}} = mix(top, bottom, t.y);
        }
        """;

    /// <summary>
    /// Kantenglättung nach dem Verfahren xBR (Stufe 2) von Hyllian, siehe THIRD-PARTY-NOTICES.md.
    /// Für jede der vier Ecken eines Pixels: Läuft dort eine Kante schräg durch, wird die Ecke mit der Nachbarfarbe gefüllt.
    /// Die vier Werte eines float4 stehen für die vier Ecken (unten rechts, oben rechts, oben links, unten links).
    /// </summary>
    private static string Xbr(string at, string result) => $$"""
        {
            float2 p = {{at}};
            float2 c = floor(p);
            float2 f = p - c;
            half4 B = {{Texel("c + float2( 0.0, -1.0)")}}, D = {{Texel("c + float2(-1.0, 0.0)")}};
            half4 E = {{Texel("c")}};
            half4 F = {{Texel("c + float2( 1.0, 0.0)")}}, H = {{Texel("c + float2( 0.0, 1.0)")}};

            float4 b = float4(luma(B), luma(D), luma(H), luma(F));
            float4 k = float4(luma({{Texel("c + float2(1.0, -1.0)")}}), luma({{Texel("c + float2(-1.0, -1.0)")}}),
                              luma({{Texel("c + float2(-1.0, 1.0)")}}), luma({{Texel("c + float2(1.0, 1.0)")}}));
            float4 e = float4(luma(E));
            float4 d = b.yzwx, r = b.wxyz, g = k.zwxy, h = b.zwxy, i = k.wxyz;
            float4 i4 = float4(luma({{Texel("c + float2( 2.0, 1.0)")}}), luma({{Texel("c + float2( 1.0, -2.0)")}}),
                               luma({{Texel("c + float2(-2.0, -1.0)")}}), luma({{Texel("c + float2(-1.0, 2.0)")}}));
            float4 i5 = float4(luma({{Texel("c + float2( 1.0, 2.0)")}}), luma({{Texel("c + float2( 2.0, -1.0)")}}),
                               luma({{Texel("c + float2(-1.0, -2.0)")}}), luma({{Texel("c + float2(-2.0, 1.0)")}}));
            float4 h5 = float4(luma({{Texel("c + float2( 0.0, 2.0)")}}), luma({{Texel("c + float2( 2.0, 0.0)")}}),
                               luma({{Texel("c + float2( 0.0, -2.0)")}}), luma({{Texel("c + float2(-2.0, 0.0)")}}));
            float4 f4 = h5.yzwx;

            // Liegt der Punkt jenseits der Kante? (45°, flach und steil)
            float4 w = float4(1.0 / min(scale.x, scale.y));
            float4 diag = float4(1.0, -1.0, -1.0, 1.0) * f.y + float4(1.0, 1.0, -1.0, -1.0) * f.x;
            float4 flat_ = float4(1.0, -1.0, -1.0, 1.0) * f.y + float4(0.5, 2.0, -0.5, -2.0) * f.x;
            float4 steep = float4(1.0, -1.0, -1.0, 1.0) * f.y + float4(2.0, 0.5, -2.0, -0.5) * f.x;
            float4 cDiag = float4(1.5, 0.5, -0.5, 0.5), cFlat = float4(1.0, 1.0, -0.5, 0.0), cSteep = float4(2.0, 0.0, -1.0, 0.5);
            float4 inDiag = ramp(cDiag - w, cDiag + w, diag);
            float4 inFlat = ramp(cFlat - w, cFlat + w, flat_);
            float4 inSteep = ramp(cSteep - w, cSteep + w, steep);

            // Ist da überhaupt eine Kante, und in welche Richtung läuft sie?
            float4 across = abs(e - k) + abs(e - g) + abs(i - h5) + abs(i - f4) + 4.0 * abs(h - r);
            float4 along  = abs(h - d) + abs(h - i5) + abs(r - i4) + abs(r - b) + 4.0 * abs(e - i);
            float4 open = max(max(max((1.0 - same(r, b)) * (1.0 - same(r, k)), (1.0 - same(h, d)) * (1.0 - same(h, g))),
                                  same(e, i) * max((1.0 - same(r, f4)) * (1.0 - same(r, i4)), (1.0 - same(h, h5)) * (1.0 - same(h, i5)))),
                              max(same(e, g), same(e, k)));
            float4 edge = (1.0 - upTo(along, across)) * differs(e, r) * differs(e, h) * open;
            float4 useFlat = edge * upTo(2.0 * abs(r - g), abs(h - k)) * differs(e, g) * differs(d, g);
            float4 useSteep = edge * upTo(2.0 * abs(h - k), abs(r - g)) * differs(e, k) * differs(b, k);
            float4 amount = max(max(inDiag * edge, inFlat * useFlat), inSteep * useSteep);
            float4 pick = upTo(abs(e - r), abs(e - h));

            half4 one = mix(E, mix(H, F, half(pick.x)), half(amount.x));
            one = mix(one, mix(B, D, half(pick.z)), half(amount.z));
            half4 two = mix(E, mix(F, B, half(pick.y)), half(amount.y));
            two = mix(two, mix(D, H, half(pick.w)), half(amount.w));
            {{result}} = abs(luma(E) - luma(two)) > abs(luma(E) - luma(one)) ? two : one;
        }
        """;

    private const string Head = """
        uniform shader image;
        uniform float4 source;     // Ausschnitt im Spielbild: x, y, Breite, Höhe
        uniform float4 target;     // Ziel im Fenster
        uniform float2 scale;      // Bildschirmpunkte je Spielpixel
        uniform float density;     // Bildschirmpunkte je Fenster-Einheit
        uniform float lineHeight;  // Spielpixel je Röhrenzeile
        uniform float strength;    // wie deutlich die Röhrenzeilen sind

        float luma(half4 c) { return dot(float3(c.rgb), float3(76.2, 149.7, 29.1)); }
        // 1, wo a <= b
        float4 upTo(float4 a, float4 b) {
            return float4(a.x <= b.x ? 1.0 : 0.0, a.y <= b.y ? 1.0 : 0.0, a.z <= b.z ? 1.0 : 0.0, a.w <= b.w ? 1.0 : 0.0);
        }
        float4 ramp(float4 from, float4 to, float4 x) {
            float4 t = clamp((x - from) / (to - from), 0.0, 1.0);
            return t * t * (3.0 - 2.0 * t);
        }
        float4 same(float4 a, float4 b) { return upTo(abs(a - b), float4(12.0)); }
        float4 differs(float4 a, float4 b) { return upTo(float4(0.5), abs(a - b)); }
        half3 beam(half3 c, float d) {
            c = c * c;
            half3 x = half3(half(d)) / (0.28 + 0.22 * c);
            return c * exp(-x * x);
        }
        """;

    /// <summary>
    /// Ein Spielpixel lesen. Als Textbaustein statt als SkSL-Funktion, weil diese Skia-Fassung sample() nur direkt in
    /// main() zuverlässig übersetzt.
    /// </summary>
    private static string Texel(string at) =>
        $"sample(image, source.xy + clamp({at}, float2(0.0), source.zw - 1.0) + 0.5)";

    private static string Plain(Func<string, string, string> color) => $$"""
        half4 main(float2 xy) {
            float2 pos = (xy - target.xy) / target.zw * source.zw;
            half4 result;
            {{color("pos", "result")}}
            return result;
        }
        """;

    /// <summary>
    /// Röhrenfernseher: jede Bildzeile ist ein heller Strahl, der an hellen Stellen breiter wird,
    /// dazu die feinen Farbstreifen der Lochmaske. Gerechnet wird mit linearem Licht.
    /// </summary>
    private static string Crt(Func<string, string, string> color) => $$"""
        half4 main(float2 xy) {
            float2 pos = (xy - target.xy) / target.zw * source.zw;
            float y = pos.y / lineHeight;
            float row = floor(y - 0.5);
            half4 here; half4 above; half4 below;
            {{color("pos", "here")}}
            {{color("float2(pos.x, (row + 0.5) * lineHeight)", "above")}}
            {{color("float2(pos.x, (row + 1.5) * lineHeight)", "below")}}
            half3 lines = (beam(above.rgb, y - row - 0.5) + beam(below.rgb, y - row - 1.5)) * 1.25;
            half3 c = mix(here.rgb * here.rgb, lines, half(strength));
            float m = floor(xy.x * density);
            m = m - 3.0 * floor(m / 3.0);
            half3 mask = m < 1.0 ? half3(1.12, 0.92, 0.92) : (m < 2.0 ? half3(0.92, 1.12, 0.92) : half3(0.92, 0.92, 1.12));
            c = c * mix(half3(1.0), mask, half(strength));
            return half4(sqrt(clamp(c, 0.0, 1.0)), 1.0);
        }
        """;

    private static readonly Dictionary<(bool Xbr, bool Crt), SKRuntimeEffect?> Compiled = [];

    /// <summary>null, wenn der Shader hier nicht läuft (dann wird normal gezeichnet).</summary>
    public static SKRuntimeEffect? Get(bool xbr, bool crt)
    {
        lock (Compiled)
        {
            if (Compiled.TryGetValue((xbr, crt), out var effect)) return effect;
            effect = SKRuntimeEffect.Create(Head + '\n' + (crt ? Crt(xbr ? Xbr : EvenPixels) : Plain(xbr ? Xbr : EvenPixels)), out var errors);
            if (effect is null) Console.WriteLine("[DexHub] Shader nicht nutzbar: " + errors);
            return Compiled[(xbr, crt)] = effect;
        }
    }

    public static SKShader? Create(SKImage image, SKRectI source, SKRect target, float density, bool xbr, bool crt)
    {
        if (Get(xbr, crt) is not { } effect) return null;
        float sx = target.Width * density / source.Width, sy = target.Height * density / source.Height;
        // Hoch aufgelöste 3D-Bilder: so viele Röhrenzeilen wie im Original, nicht wie im Bild
        float lineHeight = Math.Max(1, MathF.Round(source.Height / 240f));
        using var pixels = image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        var uniforms = new SKRuntimeEffectUniforms(effect)
        {
            ["source"] = new[] { (float)source.Left, source.Top, source.Width, source.Height },
            ["target"] = new[] { target.Left, target.Top, target.Width, target.Height },
            ["scale"] = new[] { sx, sy },
        };
        uniforms["density"] = density;
        if (crt)
        {
            uniforms["lineHeight"] = lineHeight;
            uniforms["strength"] = Math.Clamp(sy * lineHeight - 1.5f, 0, 1); // zu klein: Zeilen gäben nur Moiré
        }
        var children = new SKRuntimeEffectChildren(effect) { ["image"] = pixels };
        return effect.ToShader(true, uniforms, children);
    }
}
