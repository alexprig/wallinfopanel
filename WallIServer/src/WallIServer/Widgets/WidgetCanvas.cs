using System.Globalization;
using System.Text;
using SkiaSharp;
using WallIServer.Boards;
using WallIServer.Imaging;

namespace WallIServer.Widgets;

/// <summary>What all widgets draw with: the greys of the panel, texts and sharp lines.</summary>
internal static class WidgetCanvas
{
    public static readonly SKColor Black = SKColors.Black;
    public static readonly SKColor DarkGrey = new(85, 85, 85);
    public static readonly SKColor LightGrey = new(170, 170, 170);

    /// <summary>The grey of a level, 0 (black) to 3 (white).</summary>
    public static SKColor Grey(int level)
    {
        byte grey = Gray2.LevelToGrey[level];
        return new SKColor(grey, grey, grey);
    }

    /// <summary>Height of digits and capitals, as a share of the font size.</summary>
    public const float CapHeight = 0.714f;

    /// <summary>One line in the middle of the box, instead of the content.</summary>
    public static void Message(SKCanvas canvas, SKRect box, string message, bool sharp = false, SKColor? color = null)
    {
        float size = Math.Min(15, box.Height * 0.7f);
        Text(canvas, message, box.MidX, box.MidY + size * CapHeight / 2, size, color ?? Black,
            align: SKTextAlign.Center, maxWidth: box.Width * 0.9f, sharp: sharp);
    }

    /// <summary>Text on the baseline y. Text wider than <paramref name="maxWidth"/> gets a smaller font.</summary>
    /// <param name="spacing">Extra space between letters, as a share of the font size.</param>
    /// <param name="sharp">Hard edges: only pixels of exactly this colour.</param>
    /// <param name="dithered">Leaves out every other pixel: grey for the eye, without using grey. For sharp text.</param>
    public static void Text(SKCanvas canvas, string text, float x, float y, float size, SKColor color, bool bold = false,
        SKTextAlign align = SKTextAlign.Left, float spacing = 0, float maxWidth = float.PositiveInfinity, bool sharp = false, bool dithered = false)
    {
        size = FittingSize(text, size, bold, spacing, maxWidth);
        using var font = Font(size, bold);
        if (sharp) (font.Edging, font.Subpixel) = (SKFontEdging.Alias, false); // sharp letters need whole pixels
        using var pattern = dithered ? EveryOtherPixel(color) : null;
        using var paint = new SKPaint { Color = color, IsAntialias = !sharp, Shader = pattern };
        x -= align switch { SKTextAlign.Center => 0.5f, SKTextAlign.Right => 1f, _ => 0f } * Width(text, size, bold, spacing);
        y = MathF.Round(y); // sharper letters
        if (sharp) x = MathF.Round(x);
        if (spacing == 0)
        {
            canvas.DrawText(text, x, y, SKTextAlign.Left, font, paint);
            return;
        }
        foreach (char letter in text)
        {
            canvas.DrawText(letter.ToString(), x, y, SKTextAlign.Left, font, paint);
            x += font.MeasureText(letter.ToString()) + spacing * size;
        }
    }

    /// <summary>The text, or its beginning and "…" when it is too wide.</summary>
    public static string Shortened(string text, float size, bool bold, float maxWidth)
    {
        if (Width(text, size, bold) <= maxWidth) return text;
        var letters = StringInfo.ParseCombiningCharacters(text); // where each one starts
        for (int i = letters.Length - 1; i > 0; i--)
        {
            var start = text[..letters[i]].TrimEnd() + "…";
            if (Width(start, size, bold) <= maxWidth) return start;
        }
        return "";
    }

    /// <summary>
    /// The text on one line, without the characters that the fonts lack, such as emoji: they would be drawn as
    /// empty squares.
    /// </summary>
    public static string Printable(string text)
    {
        using SKFont regular = Font(12, bold: false), bold = Font(12, bold: true);
        var result = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune)) result.Append(' ');
            else if (Rune.GetUnicodeCategory(rune) != UnicodeCategory.Format && rune.Value is not (>= 0xFE00 and <= 0xFE0F)
                && regular.ContainsGlyph(rune.Value) && bold.ContainsGlyph(rune.Value))
                result.Append(rune);
        }
        return string.Join(' ', result.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public static float FittingSize(string text, float size, bool bold, float spacing, float maxWidth) =>
        size * Math.Min(1, maxWidth / Width(text, size, bold, spacing));

    public static float Width(string text, float size, bool bold, float spacing = 0)
    {
        using var font = Font(size, bold);
        return font.MeasureText(text) + spacing * size * (text.Length - 1);
    }

    /// <summary>A checkerboard of the colour and nothing, in pixels of the panel.</summary>
    private static SKShader EveryOtherPixel(SKColor color)
    {
        using var tile = new SKBitmap(2, 2);
        tile.Erase(SKColors.Transparent);
        tile.SetPixel(0, 0, color);
        tile.SetPixel(1, 1, color);
        return SKShader.CreateBitmap(tile, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat);
    }

    /// <summary>A line of dots, for a light line without grey.</summary>
    public static void DottedLine(SKCanvas canvas, float left, float right, float y, SKColor color, int gap)
    {
        using var paint = new SKPaint { Color = color, IsAntialias = false };
        int end = (int)MathF.Round(right);
        for (int x = (int)MathF.Round(left); x < end; x += gap + 1) canvas.DrawRect(x, MathF.Round(y), 1, 1, paint);
    }

    private static SKFont Font(float size, bool bold) => new(bold ? BoardFonts.Bold : BoardFonts.Regular, size)
    {
        Edging = SKFontEdging.Antialias,
        Subpixel = true,
    };

    /// <summary>On whole pixels, so that it doesn't fade into the next lighter grey.</summary>
    public static void HorizontalLine(SKCanvas canvas, float left, float right, float y, float scale, SKColor color)
    {
        y = MathF.Round(y);
        Rectangle(canvas, MathF.Round(left), y, MathF.Round(right), y + Math.Max(1, MathF.Round(scale)), color);
    }

    public static void Rectangle(SKCanvas canvas, float left, float top, float right, float bottom, SKColor color)
    {
        using var paint = new SKPaint { Color = color, IsAntialias = false };
        canvas.DrawRect(new SKRect(left, top, right, bottom), paint);
    }
}
