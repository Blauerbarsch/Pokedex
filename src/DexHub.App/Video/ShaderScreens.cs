using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace DexHub.App.Video;

/// <summary>Zeichnet das Spielbild mit einem Shader von der Grafikkarte (Kantenglättung, Röhrenfernseher …).</summary>
public sealed class ShaderScreens : Control
{
    private WriteableBitmap? _bitmap;
    private List<(PixelRect Source, Rect Dest)> _screens = [];
    private bool _xbr, _crt;

    public void Update(WriteableBitmap? bitmap, List<(PixelRect Source, Rect Dest)> screens, bool xbr, bool crt, bool newFrame)
    {
        bool changed = newFrame || bitmap != _bitmap || xbr != _xbr || crt != _crt || !screens.SequenceEqual(_screens);
        (_bitmap, _screens, _xbr, _crt) = (bitmap, screens, xbr, crt);
        if (changed) InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_bitmap is null || _screens.Count == 0) return;
        using var fb = _bitmap.Lock();
        // Eigene Kopie: gezeichnet wird später in einem anderen Thread, während hier schon das nächste Bild ankommt
        var image = SKImage.FromPixelCopy(new SKImageInfo(fb.Size.Width, fb.Size.Height, SKColorType.Bgra8888, SKAlphaType.Opaque),
            fb.Address, fb.RowBytes);
        if (image is not null) context.Custom(new Drawing(image, _screens, new Rect(Bounds.Size), _xbr, _crt));
    }

    private sealed class Drawing(SKImage image, List<(PixelRect Source, Rect Dest)> screens, Rect bounds, bool xbr, bool crt)
        : ICustomDrawOperation
    {
        private static bool _loggedSoftware;

        public Rect Bounds => bounds;
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);
        public void Dispose() => image.Dispose();

        public void Render(ImmediateDrawingContext context)
        {
            using var lease = context.TryGetFeature<ISkiaSharpApiLeaseFeature>()?.Lease();
            if (lease is null) return;
            var canvas = lease.SkCanvas;
            bool gpu = lease.GrContext is not null; // ohne Grafikkarte stürzt Skia mit Shadern ab, siehe ScreenShaders
            if (!gpu && !_loggedSoftware)
            {
                _loggedSoftware = true;
                Console.WriteLine("[DexHub] Keine Grafikkarte für die Anzeige – Bildfilter ausgelassen");
            }

            using var paint = new SKPaint();
            foreach (var (s, d) in screens)
            {
                var source = new SKRectI(s.X, s.Y, s.Right, s.Bottom);
                var target = new SKRect((float)d.X, (float)d.Y, (float)d.Right, (float)d.Bottom);
                using var shader = gpu ? ScreenShaders.Create(image, source, target, canvas.TotalMatrix.ScaleX, xbr, crt) : null;
                if (shader is null)
                {
                    canvas.DrawImage(image, source, target);
                    continue;
                }
                paint.Shader = shader;
                canvas.DrawRect(target, paint);
                paint.Shader = null;
            }
        }
    }
}
