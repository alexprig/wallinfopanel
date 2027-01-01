namespace WallIServer.Imaging;

/// <summary>
/// Turns a drawing into pure black and white, for the refresh without flashing. Grey areas and lines become
/// patterns of dots; the soft edges of texts and shapes become hard ones, because dots would blur them.
/// A pixel depends only on its close surroundings and its place on the panel, so a change stays local.
/// </summary>
public static class BlackWhite
{
    /// <summary>Soft edges up to this luminance become black: one third covered, so that thin letters stay whole.</summary>
    private const float EdgeThreshold = 180;

    /// <summary>How far rounding may move the colour of a grey area. Most soft edges are further off.</summary>
    private const float Rounding = 3;

    public static byte[] Convert(ReadOnlySpan<float> luminance, int width, int height)
    {
        if (luminance.Length != width * height) throw new ArgumentException("Buffer size does not match width × height.");
        var levels = new byte[luminance.Length];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                float value = luminance[i];
                bool white =
                    Is(value, Gray2.LightGrey) && IsFilled(luminance, width, height, x, y) ? (x + y) % 3 != 0
                    : Is(value, Gray2.DarkGrey) && IsArea(luminance, width, height, x, y) ? (x + y) % 3 == 0
                    : value > EdgeThreshold;
                levels[i] = white ? Gray2.White : Gray2.Black;
            }
        return levels;
    }

    private static bool Is(float luminance, byte level) => Math.Abs(luminance - Gray2.LevelToGrey[level]) <= Rounding;

    /// <summary>Whether the pixel belongs to an area, or to a line of at least 3 pixels: a light line would vanish.</summary>
    private static bool IsFilled(ReadOnlySpan<float> luminance, int width, int height, int x, int y) =>
        IsArea(luminance, width, height, x, y)
        || HasRun(luminance, width, height, x, y, 1, 0) || HasRun(luminance, width, height, x, y, 0, 1);

    /// <summary>Whether the pixel is in a square of 3 × 3 equal pixels. Thin dark lines and letters aren't: they become black.</summary>
    private static bool IsArea(ReadOnlySpan<float> luminance, int width, int height, int x, int y)
    {
        for (int top = y - 2; top <= y; top++)
            for (int left = x - 2; left <= x; left++)
            {
                bool all = true;
                for (int i = 0; i < 9 && all; i++)
                    all = IsSame(luminance, width, height, x, y, left + i % 3, top + i / 3);
                if (all) return true;
            }
        return false;
    }

    private static bool HasRun(ReadOnlySpan<float> luminance, int width, int height, int x, int y, int dx, int dy)
    {
        int length = 1;
        for (int i = 1; i <= 2 && IsSame(luminance, width, height, x, y, x + i * dx, y + i * dy); i++) length++;
        for (int i = 1; i <= 2 && IsSame(luminance, width, height, x, y, x - i * dx, y - i * dy); i++) length++;
        return length >= 3;
    }

    private static bool IsSame(ReadOnlySpan<float> luminance, int width, int height, int x, int y, int otherX, int otherY) =>
        otherX >= 0 && otherX < width && otherY >= 0 && otherY < height
        && Math.Abs(luminance[otherY * width + otherX] - luminance[y * width + x]) <= Rounding;
}
