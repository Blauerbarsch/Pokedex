using System.Text.Json;
using DexHub.Core.Emulation;
using DexHub.Core.Libretro;
using DexHub.Core.Settings;
using Xunit;

namespace DexHub.Core.Tests;

public sealed class PictureAndRewindTests
{
    [Fact]
    public void ZurueckspulenLiefertJedenZustandGenauWieder()
    {
        var random = new Random(1);
        var state = new byte[1000]; // absichtlich kein Vielfaches der Blockgröße
        var all = new List<byte[]>();
        var buffer = new RewindBuffer(50, 1 << 20);
        for (int i = 0; i < 80; i++)
        {
            for (int n = 0; n < 5; n++) state[random.Next(state.Length)] = (byte)random.Next(256);
            state[^1] = (byte)i;
            all.Add(state.ToArray());
            buffer.Push(state);
        }
        Assert.Equal(50, buffer.Count);
        for (int i = 78; i >= 30; i--) Assert.Equal(all[i], buffer.StepBack());
        Assert.Null(buffer.StepBack());

        buffer.Push(all[0]); // danach geht es normal weiter
        Assert.Equal(all[30], buffer.StepBack());
    }

    [Fact]
    public void ZurueckspulenHaeltDieSpeichergrenzeEin()
    {
        var buffer = new RewindBuffer(1000, 50_000);
        for (int i = 0; i < 100; i++) buffer.Push(Enumerable.Repeat((byte)i, 6400).ToArray());
        Assert.InRange(buffer.Bytes, 1, 50_000);
        Assert.True(buffer.Count > 1);
        buffer.Push(new byte[10]); // andere Größe: von vorn
        Assert.Equal(1, buffer.Count);
    }

    [Theory]
    [InlineData("mupen64plus-43screensize", "320x240|640x480|960x720|1280x960", 3, "960x720")]
    [InlineData("dolphin_efb_scale", "x1 (640 x 528)|x2 (1280 x 1056)|x3 (1920 x 1584)", 2, "x2 (1280 x 1056)")]
    [InlineData("citra_resolution_factor", "1x (Native)|2x|3x|4x", 6, "4x")]
    [InlineData("melonds_render_mode", "software|opengl", 2, "opengl")]
    [InlineData("melonds_render_mode", "software|opengl|compute", 2, "compute")]
    [InlineData("melonds_render_mode", "software|opengl", 1, null)]
    [InlineData("melonds_opengl_resolution", "1|2|3|4", 0, null)]
    [InlineData("citra_layout", "1|2", 2, null)]
    public void InnereAufloesungWaehltAngebotenenWert(string key, string values, int scale, string? expected) =>
        Assert.Equal(expected, InternalResolution.Choose(key, values.Split('|'), scale));

    [Fact]
    public void AltesWeichzeichnenBleibtErhalten()
    {
        var old = JsonSerializer.Deserialize<VideoSettings>("""{"Smooth":true}""")!;
        Assert.Equal(PixelFilter.Smooth, old.ActiveFilter);
        old.ActiveFilter = PixelFilter.Xbr;
        var again = JsonSerializer.Deserialize<VideoSettings>(JsonSerializer.Serialize(old))!;
        Assert.Equal(PixelFilter.Xbr, again.ActiveFilter);
        Assert.False(again.Smooth);
    }

    [Theory]
    [InlineData(2560, 2112, 320, 264)] // GameCube in 4x
    [InlineData(768, 1152, 256, 384)]  // DS in 3x
    [InlineData(160, 144, 160, 144)]
    public void Vorschau_bleibt_erkennbar(int width, int height, int smallWidth, int smallHeight)
    {
        var picture = new uint[width * height];
        for (int i = 0; i < picture.Length; i++)
            picture[i] = i % width < width / 2 ? 0xFFFF0000 : 0xFF0000FF;

        var (pixels, w, h) = MiniPng.Shrink(picture, width, height, 320);

        Assert.Equal((smallWidth, smallHeight), (w, h));
        for (int i = 0; i < pixels.Length; i++)
            Assert.Equal(i % w < w / 2 ? 0xFFFF0000 : 0xFF0000FF, pixels[i]);
    }

    [Fact]
    public void Schwarzblende_taugt_nicht_als_Vorschau()
    {
        var picture = new uint[320 * 264];
        Assert.False(MiniPng.ShowsSomething([]));
        Assert.False(MiniPng.ShowsSomething(picture));
        picture[500] = 0xFF101010; // fast schwarz
        Assert.False(MiniPng.ShowsSomething(picture));
        picture[500] = 0xFFFFFFFF;
        Assert.True(MiniPng.ShowsSomething(picture));
    }

    [Fact]
    public void Diagnose_zaehlt_verspaetete_Bilder()
    {
        long ms = System.Diagnostics.Stopwatch.Frequency / 1000, now = 0, due = 0;
        var stats = new FrameStats();
        stats.Restart(0);
        bool full = false;
        for (int i = 0; i < FrameStats.BlockSize; i++)
        {
            due += 20 * ms;
            now += i == 100 ? 50 * ms : 5 * ms; // Bild 100 braucht 50 ms und kommt 30 ms zu spät
            Assert.False(full);
            full = stats.Add(now, due);
            now = Math.Max(now, due);
            stats.NextFrame(now);
        }
        Assert.True(full);
        // Bild 101 ist nach 55 ms fertig (fällig nach 40), Bild 102 nach 60 ms genau pünktlich
        Assert.Equal(2, stats.Late);
        Assert.Equal(50, stats.LongestMs, 1);
        Assert.InRange(stats.FramesPerSecond, 49.9, 50.3);
    }

    [Fact]
    public unsafe void Bild_mit_negativem_Zeilenabstand_steht_richtig_herum()
    {
        const int width = 37, height = 5; // krumme Breite: der Rest hinter den Vektor-Schritten muss auch stimmen
        var source = new uint[width * height];
        for (int i = 0; i < source.Length; i++) source[i] = (uint)i * 1000;
        var session = new EmulatorSession(new DexHub.Core.Models.GameEntry { RomPath = "test.gb", Info = new("Test", DexHub.Core.Models.Platform.GameBoy, null) }, "test", new NullAudioSink());
        var result = new uint[source.Length];
        long id = -1;

        fixed (uint* from = source, to = result)
        {
            session.OnVideoFrame((IntPtr)(from + (height - 1) * width), width, height, -width * 4, DexHub.Core.Libretro.RetroPixelFormat.XRGB8888);
            Assert.True(session.CopyFrame(ref id, (IntPtr)to, width * 4, width, height));
            Assert.False(session.CopyFrame(ref id, (IntPtr)to, width * 4, width, height)); // nichts Neues
        }

        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                Assert.Equal(source[(height - 1 - y) * width + x] | 0xFF000000, result[y * width + x]);
    }

    [Theory]
    [InlineData(256, 1000, DexHub.Core.Settings.PixelFilter.Xbr, DexHub.Core.Settings.PixelFilter.Xbr)]
    [InlineData(512, 1000, DexHub.Core.Settings.PixelFilter.Xbr, DexHub.Core.Settings.PixelFilter.Xbr)]       // DS in 2x: Wahl gilt auch hier
    [InlineData(1024, 1000, DexHub.Core.Settings.PixelFilter.Xbr, DexHub.Core.Settings.PixelFilter.Smooth)]   // wird verkleinert
    [InlineData(512, 1000, null, DexHub.Core.Settings.PixelFilter.Smooth)]
    [InlineData(256, 1000, null, DexHub.Core.Settings.PixelFilter.Sharp)]
    public void Filter_gilt_auch_bei_hoeherer_Aufloesung(int width, double shown, DexHub.Core.Settings.PixelFilter? chosen, DexHub.Core.Settings.PixelFilter expected) =>
        Assert.Equal(expected, new DexHub.Core.Settings.VideoSettings { Filter = chosen }.FilterFor(width, shown));

    [Fact]
    public void DS_bietet_opengl_nur_ohne_compute_an()
    {
        Assert.Equal(["software", "compute"], InternalResolution.Offered("melonds_render_mode", ["software", "opengl", "compute"]));
        Assert.Equal(["software", "opengl"], InternalResolution.Offered("melonds_render_mode", ["software", "opengl"]));
        Assert.Equal(["a", "opengl", "compute"], InternalResolution.Offered("andere", ["a", "opengl", "compute"]));
    }

    [Theory]
    [InlineData("opengl", null, null)]      // schwarze Punkte: zurück zum Standard
    [InlineData("opengl", "1", null)]
    [InlineData("opengl", "4", "compute")]  // von Hand höher aufgelöst: Auflösung behalten
    [InlineData("software", null, "software")]
    public void Alte_DS_Einstellung_wird_einmal_umgestellt(string renderer, string? scale, string? expected)
    {
        var options = new Dictionary<string, string> { ["melonds_render_mode"] = renderer };
        if (scale is not null) options["melonds_opengl_resolution"] = scale;
        var settings = new DexHub.Core.Settings.AppSettings { CoreOptions = { ["melondsds_libretro"] = options } };

        settings.Upgrade();
        Assert.Equal(expected, options.GetValueOrDefault("melonds_render_mode"));

        options["melonds_render_mode"] = "opengl"; // danach bewusst gewählt: bleibt
        settings.Upgrade();
        Assert.Equal("opengl", options["melonds_render_mode"]);
    }
}
