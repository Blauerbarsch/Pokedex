using System.Diagnostics;

namespace DexHub.Core.Emulation;

/// <summary>Zählt für die Diagnose, wie viele Bilder zu spät kamen und wie lange das langsamste dauerte.</summary>
public sealed class FrameStats
{
    /// <summary>So viele Bilder ergeben eine Zeile im Protokoll.</summary>
    public const int BlockSize = 300;

    private static readonly long Tolerance = Stopwatch.Frequency / 1000; // unter 1 ms sieht niemand
    private long _blockStart = -1, _frameStart;

    public int Frames { get; private set; }
    public int Late { get; private set; }
    public double LongestMs { get; private set; }
    public double FramesPerSecond { get; private set; }

    /// <summary>Neu anfangen, z. B. nach Pause, Zurückspulen oder Schnellvorlauf: die würden die Messung verfälschen.</summary>
    public void Restart(long now)
    {
        (_blockStart, _frameStart) = (now, now);
        (Frames, Late, LongestMs) = (0, 0, 0);
    }

    /// <param name="done">Zeitpunkt, an dem das Bild fertig war.</param>
    /// <param name="due">Zeitpunkt, an dem es fertig sein musste.</param>
    /// <returns>true, wenn ein Block voll ist. Danach auslesen und Restart aufrufen.</returns>
    public bool Add(long done, long due)
    {
        if (_blockStart < 0) Restart(done);
        Frames++;
        if (done - due > Tolerance) Late++;
        LongestMs = Math.Max(LongestMs, (done - _frameStart) * 1000.0 / Stopwatch.Frequency);
        FramesPerSecond = Frames * (double)Stopwatch.Frequency / Math.Max(1, done - _blockStart);
        return Frames >= BlockSize;
    }

    /// <summary>Nach dem Warten: ab jetzt wird am nächsten Bild gerechnet.</summary>
    public void NextFrame(long now) => _frameStart = now;
}
