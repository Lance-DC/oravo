namespace Oravo.Core;

/// <summary>Draws the tray icon, so no image file has to be shipped.</summary>
public static class TrayIconImage
{
    /// <summary>
    /// A red dot in a dark disc with a light rim (visible on light and dark taskbars), as
    /// <paramref name="size"/> x <paramref name="size"/> pixels in 0xAARRGGBB order, top row first.
    /// </summary>
    public static int[] Render(int size)
    {
        const int samples = 4; // per pixel in each direction, for smooth edges
        var pixels = new int[size * size];
        var centre = size / 2.0;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                int covered = 0, red = 0, green = 0, blue = 0;
                for (var sy = 0; sy < samples; sy++)
                {
                    for (var sx = 0; sx < samples; sx++)
                    {
                        var dx = x + (sx + 0.5) / samples - centre;
                        var dy = y + (sy + 0.5) / samples - centre;
                        var distance = Math.Sqrt(dx * dx + dy * dy) / centre; // 0 centre, 1 edge
                        if (distance > 1) continue;
                        var (r, g, b) = distance <= 0.48 ? (232, 64, 64)
                            : distance <= 0.80 ? (31, 31, 31)
                            : (200, 200, 200);
                        covered++;
                        red += r;
                        green += g;
                        blue += b;
                    }
                }

                if (covered == 0) continue;
                var alpha = covered * 255 / (samples * samples);
                pixels[y * size + x] =
                    (alpha << 24) | (red / covered << 16) | (green / covered << 8) | (blue / covered);
            }
        }

        return pixels;
    }
}
