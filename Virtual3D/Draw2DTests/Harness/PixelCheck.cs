namespace Draw2DTests;

/// <summary>Pixel comparisons on BGRA8 canvases returned by <see cref="OffscreenCanvas"/>.</summary>
public static class PixelCheck
{
    /// <summary>Default canvas edge length for integrity tests.</summary>
    public const int Size = 64;

    /// <summary>Fails unless the pixel at (x,y) is within <paramref name="tol"/> of the colour on every channel.</summary>
    public static void Rgb(byte[] img, int w, int x, int y, int r, int g, int b, int tol, string what)
    {
        var p = OffscreenCanvas.Pixel(img, w, x, y);
        bool close = Math.Abs(p.R - r) <= tol && Math.Abs(p.G - g) <= tol && Math.Abs(p.B - b) <= tol;
        Check.That(close, $"{what} at ({x},{y}): expected rgb({r},{g},{b}) +/-{tol}, got rgb({p.R},{p.G},{p.B})");
    }

    /// <summary>True when any pixel within <paramref name="radius"/> of (x,y) matches the colour.</summary>
    public static bool Near(byte[] img, int w, int h, int x, int y, int radius, int r, int g, int b, int tol)
    {
        for (int dy = -radius; dy <= radius; dy++)
            for (int dx = -radius; dx <= radius; dx++)
            {
                int px = x + dx, py = y + dy;
                if (px < 0 || py < 0 || px >= w || py >= h)
                    continue;
                var p = OffscreenCanvas.Pixel(img, w, px, py);
                if (Math.Abs(p.R - r) <= tol && Math.Abs(p.G - g) <= tol && Math.Abs(p.B - b) <= tol)
                    return true;
            }
        return false;
    }

    /// <summary>Number of pixels in the canvas that match the colour within <paramref name="tol"/>.</summary>
    public static int Count(byte[] img, int w, int h, int r, int g, int b, int tol)
    {
        int n = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var p = OffscreenCanvas.Pixel(img, w, x, y);
                if (Math.Abs(p.R - r) <= tol && Math.Abs(p.G - g) <= tol && Math.Abs(p.B - b) <= tol)
                    n++;
            }
        return n;
    }

    /// <summary>Brightest green value within a 5x5 window around (x,y).</summary>
    public static int BrightestGreen(byte[] img, int w, int x, int y)
    {
        int best = 0;
        for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
            {
                int px = x + dx, py = y + dy;
                if (px < 0 || py < 0 || px >= w || py * w + px >= img.Length / 4)
                    continue;
                best = Math.Max(best, OffscreenCanvas.Pixel(img, w, px, py).G);
            }
        return best;
    }
}
