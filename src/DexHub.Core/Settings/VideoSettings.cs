namespace DexHub.Core.Settings;

/// <summary>Wie das Spielbild ins Fenster eingepasst wird.</summary>
public enum ScalingMode
{
    /// <summary>So groß wie möglich, Seitenverhältnis bleibt erhalten.</summary>
    Fit,
    /// <summary>Nur ganze Vielfache (2x, 3x, …): alle Pixel exakt gleich groß.</summary>
    Integer,
    /// <summary>Füllt das ganze Fenster, Bild wird verzerrt.</summary>
    Stretch,
}

/// <summary>Effekt, der über das Spielbild gelegt wird.</summary>
public enum OverlayEffect
{
    None,
    /// <summary>Dunkle Zeilen wie bei einem Röhrenfernseher.</summary>
    Scanlines,
    /// <summary>Feines Raster wie beim Display von Game Boy/GBA.</summary>
    LcdGrid,
    /// <summary>Röhrenfernseher per Shader: Bildzeilen, Leuchten und Lochmaske.</summary>
    Crt,
}

/// <summary>Wie Spielpixel vergrößert werden (typisches „Upscaling“ für 2D-Konsolen).</summary>
public enum PixelFilter
{
    /// <summary>Scharfe Pixel wie im Original.</summary>
    Sharp,
    /// <summary>Weichgezeichnet.</summary>
    Smooth,
    /// <summary>Scharf, aber alle Pixel gleich groß, auch bei krummer Vergrößerung.</summary>
    Even,
    /// <summary>Kanten glätten (xBR).</summary>
    Xbr,
}

/// <summary>Anordnung der beiden DS-Bildschirme.</summary>
public enum DsLayout
{
    TopBottom,
    SideBySide,
    /// <summary>Hauptbildschirm groß, der andere klein daneben.</summary>
    Hybrid,
    /// <summary>Nur der Hauptbildschirm (oben, bzw. unten wenn getauscht).</summary>
    MainOnly,
    /// <summary>Nur der zweite Bildschirm (Touchscreen, bzw. oben wenn getauscht).</summary>
    SecondOnly,
}

/// <summary>Bild-Einstellungen für eine Konsole.</summary>
public sealed class VideoSettings
{
    /// <summary>Weichzeichnen – aus älteren Versionen und für die Android-App.</summary>
    public bool Smooth { get; set; }

    /// <summary>Gewählter Pixelfilter; null = noch nie gewählt, dann gilt <see cref="Smooth"/>.</summary>
    public PixelFilter? Filter { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public PixelFilter ActiveFilter
    {
        get => Filter ?? (Smooth ? PixelFilter.Smooth : PixelFilter.Sharp);
        set { Filter = value; Smooth = value == PixelFilter.Smooth; }
    }

    /// <summary>Welcher Filter für ein Bild dieser Breite gilt.</summary>
    /// <param name="width">Breite des Spielbilds in Pixeln.</param>
    /// <param name="shownWidth">Breite auf dem Bildschirm in echten Pixeln.</param>
    public PixelFilter FilterFor(int width, double shownWidth)
    {
        if (width <= 400) return ActiveFilter;
        // Hoch aufgelöst (3D-Konsolen, DS ab 2x): ohne eigene Wahl weich, und beim Verkleinern immer
        return Filter is null || shownWidth <= width ? PixelFilter.Smooth : ActiveFilter;
    }

    /// <summary>Innere Auflösung (3D-Konsolen, DS) als Vielfaches des Originals, 0 = Standard des Emulators.</summary>
    public int InternalScale { get; set; }

    public ScalingMode Scaling { get; set; } = ScalingMode.Fit;
    public OverlayEffect Effect { get; set; } = OverlayEffect.None;
    public DsLayout DsLayout { get; set; } = DsLayout.TopBottom;
    public bool DsSwapScreens { get; set; }

    // ---------- Beschriftungen (Reihenfolge = Enum-Reihenfolge) ----------

    public static readonly string[] ScalingLabels =
        ["Seitenverhältnis beibehalten", "Ganzzahlig (gleichmäßige Pixel)", "Fenster füllen (verzerrt)"];

    public static readonly string[] EffectLabels =
        ["Kein Effekt", "Scanlines (Röhren-TV)", "LCD-Raster (Handheld-Display)", "Röhrenfernseher (CRT-Shader)"];

    public static readonly string[] FilterLabels =
        ["Scharfe Pixel (Original)", "Weichgezeichnet", "Scharf und gleichmäßig", "Kanten glätten (xBR-Upscaling)"];

    public static readonly int[] InternalScales = [0, 1, 2, 3, 4, 6];
    public static readonly string[] InternalScaleLabels =
        ["Standard des Emulators", "1x (Original)", "2x", "3x", "4x", "6x"];

    public static readonly string[] DsLayoutLabels =
        ["Übereinander", "Nebeneinander", "Groß + klein", "Nur Hauptbildschirm", "Nur Touchscreen"];
}
