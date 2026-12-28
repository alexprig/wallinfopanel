using SkiaSharp;
using WallIServer.Imaging;
using WallIServer.Widgets;

namespace WallIServer.Boards;

/// <summary>
/// Draws a board as a gray2 body. Each component is turned into the 4 levels on its own, so a change in
/// one never alters pixels of another. The same input always gives the same bytes.
/// </summary>
public static class BoardRenderer
{
    private static readonly SKTypeface Regular = LoadFont("NotoSans-Regular.ttf");
    private static readonly SKTypeface Bold = LoadFont("NotoSans-Bold.ttf");
    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    /// <param name="pictures">Encoded pictures by id. A missing or broken one is drawn as an empty frame.</param>
    /// <param name="widgets">
    /// Widget drawings by the index of their component. A missing or throwing one is drawn as an empty frame.
    /// </param>
    public static byte[] Render(Board board, IReadOnlyDictionary<string, Parameter> parameters, IReadOnlyDictionary<string, byte[]> pictures,
        IReadOnlyDictionary<int, WidgetDrawing>? widgets = null)
    {
        var levels = new byte[Gray2.PixelCount];
        Array.Fill(levels, Gray2.White);
        using var layer = new SKBitmap(new SKImageInfo(Gray2.Width, Gray2.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(layer);
        var drawnPictures = DrawPictures(board, pictures, layer, canvas);

        for (int index = 0; index < board.Components.Count; index++)
        {
            var component = board.Components[index];
            canvas.Clear(SKColors.Transparent);
            canvas.Save();
            switch (component)
            {
                case TextComponent text:
                    if (text.Background is { } background) FillBox(levels, text, (byte)background);
                    DrawText(canvas, text, Placeholders.Fill(text.Text, parameters));
                    if (text.Smooth) Blend(layer, levels, text.Level);
                    else ApplyMask(layer, levels, (byte)text.Level);
                    break;
                case ImageComponent image when drawnPictures.TryGetValue(image, out var drawn):
                    Paste(drawn, levels);
                    break;
                case ImageComponent image:
                    DrawEmptyFrame(canvas, image);
                    ApplyMask(layer, levels, Gray2.Black);
                    break;
                case WidgetComponent widget:
                    if (widgets?.GetValueOrDefault(index) is { } drawing && TryDrawWidget(canvas, layer, widget, drawing) is { } pixels)
                    {
                        Paste(pixels, levels);
                        break;
                    }
                    DrawEmptyFrame(canvas, widget);
                    ApplyMask(layer, levels, Gray2.Black);
                    break;
            }
            canvas.Restore();
        }
        return Gray2.Pack(levels);
    }

    /// <summary>Marks pixels that a picture or widget doesn't cover.</summary>
    private const byte Untouched = 0xFF;

    /// <summary>
    /// The levels of every picture component. Decoding is the slow part, so each picture is decoded once,
    /// and only one is in memory at a time.
    /// </summary>
    private static Dictionary<ImageComponent, byte[]> DrawPictures(
        Board board, IReadOnlyDictionary<string, byte[]> pictures, SKBitmap layer, SKCanvas canvas)
    {
        var result = new Dictionary<ImageComponent, byte[]>(); // equal components look the same
        foreach (var group in board.Components.OfType<ImageComponent>().Distinct().GroupBy(c => c.PictureId))
        {
            using var picture = TryDecode(group.Key, pictures);
            if (picture is null) continue;
            foreach (var component in group)
            {
                canvas.Clear(SKColors.Transparent);
                canvas.Save();
                DrawPicture(canvas, component, picture);
                canvas.Restore();
                result[component] = ToLevels(layer, component.Dither);
            }
        }
        return result;
    }

    private static void DrawText(SKCanvas canvas, TextComponent c, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        using var font = new SKFont(c.Bold ? Bold : Regular, c.Size)
        {
            Edging = c.Smooth ? SKFontEdging.Antialias : SKFontEdging.Alias,
            Subpixel = c.Smooth, // letters at their exact place; sharp ones need whole pixels
        };
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = c.Smooth };
        canvas.ClipRect(Box(c));

        var lines = text.ReplaceLineEndings("\n").Split('\n');
        float lineHeight = font.Spacing;
        float baseline = c.Y + (c.H - lineHeight * lines.Length) / 2f - font.Metrics.Ascent;
        foreach (var line in lines)
        {
            float free = c.W - font.MeasureText(line);
            float x = c.X + c.Align switch { TextAlign.Center => free / 2f, TextAlign.Right => free, _ => 0f };
            canvas.DrawText(line, MathF.Round(x), MathF.Round(baseline), SKTextAlign.Left, font, paint);
            baseline += lineHeight;
        }
    }

    private static void DrawPicture(SKCanvas canvas, ImageComponent c, SKImage picture)
    {
        canvas.RotateDegrees(c.Rotation, c.X + c.W / 2f, c.Y + c.H / 2f);
        canvas.ClipRect(Box(c));
        var dest = ImageComposer.FitRect(picture.Width, picture.Height, c.W, c.H, c.Fit);
        dest.Offset(c.X, c.Y);
        using var paint = new SKPaint { IsAntialias = true };
        canvas.DrawImage(picture, dest, Sampling, paint);
    }

    /// <summary>
    /// The levels of a widget, or null when its drawing throws; then the layer is left empty.
    /// Soft edges snap to the 4 levels.
    /// </summary>
    private static byte[]? TryDrawWidget(SKCanvas canvas, SKBitmap layer, WidgetComponent c, WidgetDrawing drawing)
    {
        int saved = canvas.Save();
        try
        {
            canvas.ClipRect(Box(c));
            if (c.Background is { } level)
            {
                byte grey = Gray2.LevelToGrey[level];
                canvas.Clear(new SKColor(grey, grey, grey)); // only inside the clip
            }
            drawing(canvas, Box(c));
            canvas.RestoreToCount(saved); // also closes what the widget left open
            return ToLevels(layer, dither: false);
        }
        catch (Exception) // the caller of Render logs it
        {
            canvas.RestoreToCount(saved);
            canvas.Clear(SKColors.Transparent);
            return null;
        }
    }

    /// <summary>Copies the covered pixels.</summary>
    private static void Paste(byte[] drawn, byte[] levels)
    {
        for (int i = 0; i < levels.Length; i++)
            if (drawn[i] != Untouched) levels[i] = drawn[i];
    }

    private static void DrawEmptyFrame(SKCanvas canvas, BoardComponent c)
    {
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = false, Style = SKPaintStyle.Stroke, StrokeWidth = 1 };
        float left = c.X + 0.5f, top = c.Y + 0.5f, right = c.X + c.W - 0.5f, bottom = c.Y + c.H - 0.5f;
        canvas.DrawRect(new SKRect(left, top, right, bottom), paint);
        canvas.DrawLine(left, top, right, bottom, paint);
        canvas.DrawLine(left, bottom, right, top, paint);
    }

    private static SKImage? TryDecode(string id, IReadOnlyDictionary<string, byte[]> pictures)
    {
        if (!pictures.TryGetValue(id, out var encoded)) return null;
        try { return ImageComposer.Decode(encoded); }
        catch (ImageDecodeException) { return null; }
    }

    private static void FillBox(byte[] levels, BoardComponent c, byte level)
    {
        int left = Math.Max(0, c.X), right = Math.Min(Gray2.Width, c.X + c.W);
        int top = Math.Max(0, c.Y), bottom = Math.Min(Gray2.Height, c.Y + c.H);
        if (right <= left) return;
        for (int y = top; y < bottom; y++)
            levels.AsSpan(y * Gray2.Width + left, right - left).Fill(level);
    }

    /// <summary>Sets every pixel the layer covers to one level.</summary>
    private static void ApplyMask(SKBitmap layer, byte[] levels, byte level)
    {
        var pixels = layer.GetPixelSpan();
        for (int i = 0; i < levels.Length; i++)
            if (pixels[i * 4 + 3] >= ImageComposer.OpaqueAlpha) levels[i] = level;
    }

    /// <summary>Mixes one level into the pixels below, by how much of each pixel the layer covers.</summary>
    private static void Blend(SKBitmap layer, byte[] levels, int level)
    {
        var pixels = layer.GetPixelSpan();
        for (int i = 0; i < levels.Length; i++)
        {
            int alpha = pixels[i * 4 + 3];
            if (alpha > 0) levels[i] = (byte)((levels[i] * (255 - alpha) + level * alpha + 127) / 255);
        }
    }

    private static byte[] ToLevels(SKBitmap layer, bool dither)
    {
        var levels = new byte[Gray2.PixelCount];
        Quantizer.Quantize(ImageComposer.ToLuminance(layer), levels, Gray2.Width, Gray2.Height, dither);
        var pixels = layer.GetPixelSpan();
        for (int i = 0; i < levels.Length; i++)
            if (pixels[i * 4 + 3] < ImageComposer.OpaqueAlpha) levels[i] = Untouched;
        return levels;
    }

    private static SKRect Box(BoardComponent c) => new(c.X, c.Y, c.X + c.W, c.Y + c.H);

    private static SKTypeface LoadFont(string name)
    {
        using var stream = typeof(BoardRenderer).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Font {name} is not embedded.");
        return SKTypeface.FromStream(stream) ?? throw new InvalidOperationException($"Font {name} can't be read.");
    }
}
