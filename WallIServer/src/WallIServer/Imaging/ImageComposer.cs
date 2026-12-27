using SkiaSharp;

namespace WallIServer.Imaging;

public enum FitMode
{
    /// <summary>Scale to fit inside the box, keep the aspect ratio.</summary>
    Contain,
    /// <summary>Scale to fill the box, keep the aspect ratio, crop the centre.</summary>
    Cover,
    /// <summary>Scale to exactly the box, ignoring the aspect ratio.</summary>
    Stretch,
}

/// <summary>Thrown when an uploaded file can't be decoded as an image.</summary>
public sealed class ImageDecodeException(string message) : Exception(message);

/// <summary>Decodes, scales and converts uploaded pictures (SkiaSharp).</summary>
public static class ImageComposer
{
    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    /// <summary>Longest side of a stored picture. Keeps drawing fast even for large photos.</summary>
    public const int MaxStoredSide = 1600;

    /// <summary>Decodes an uploaded file, turns it upright, shrinks it if needed and encodes it as PNG.</summary>
    public static (byte[] Png, int Width, int Height) Normalize(ReadOnlySpan<byte> encoded)
    {
        using var source = Decode(encoded);
        float scale = Math.Min(1f, MaxStoredSide / (float)Math.Max(source.Width, source.Height));
        int w = Math.Max(1, (int)MathF.Round(source.Width * scale)), h = Math.Max(1, (int)MathF.Round(source.Height * scale));
        using var bitmap = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawImage(source, new SKRect(0, 0, w, h), scale < 1f ? Sampling : new SKSamplingOptions(SKFilterMode.Nearest));
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return (png.ToArray(), w, h);
    }

    /// <summary>Fit rectangle for a source of the given size inside a box at 0,0.</summary>
    internal static SKRect FitRect(int srcW, int srcH, float boxW, float boxH, FitMode fit)
    {
        switch (fit)
        {
            case FitMode.Stretch:
                return new SKRect(0, 0, boxW, boxH);
            case FitMode.Cover:
            {
                float scale = Math.Max(boxW / srcW, boxH / srcH);
                float w = srcW * scale, h = srcH * scale;
                float l = (boxW - w) / 2f, t = (boxH - h) / 2f;
                return new SKRect(l, t, l + w, t + h);
            }
            default:
            {
                float scale = Math.Min(boxW / srcW, boxH / srcH);
                float w = srcW * scale, h = srcH * scale;
                float l = (boxW - w) / 2f, t = (boxH - h) / 2f;
                return new SKRect(l, t, l + w, t + h);
            }
        }
    }

    internal static SKImage Decode(ReadOnlySpan<byte> encoded)
    {
        if (encoded.IsEmpty) throw new ImageDecodeException("The uploaded file is empty.");
        using var data = SKData.CreateCopy(encoded);
        using var codec = SKCodec.Create(data)
            ?? throw new ImageDecodeException("The file is not a supported image (PNG, JPEG, BMP, GIF, WebP).");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > 50_000_000)
            throw new ImageDecodeException("The image dimensions are invalid or too large.");

        using var bitmap = new SKBitmap(info);
        var result = codec.GetPixels(info, bitmap.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            throw new ImageDecodeException($"The image could not be decoded ({result}).");

        // Honour EXIF orientation (phone photos).
        var origin = codec.EncodedOrigin;
        if (origin == SKEncodedOrigin.TopLeft)
            return SKImage.FromBitmap(bitmap);
        using var oriented = ApplyOrigin(bitmap, origin);
        return SKImage.FromBitmap(oriented);
    }

    private static SKBitmap ApplyOrigin(SKBitmap src, SKEncodedOrigin origin)
    {
        bool swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        int w = swap ? src.Height : src.Width;
        int h = swap ? src.Width : src.Height;
        // x' = ScaleX·x + SkewX·y + TransX ; y' = SkewY·x + ScaleY·y + TransY
        var m = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, w, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, w, -1, 0, h, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, h, 0, 0, 1),
            _ => SKMatrix.Identity,
        };
        var dst = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(dst);
        canvas.Clear(SKColors.Transparent);
        canvas.SetMatrix(m);
        canvas.DrawBitmap(src, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest), null);
        return dst;
    }

    /// <summary>
    /// Rec. 709 luma of each pixel's own colour. Half-transparent pixels aren't blended with anything, so
    /// smooth edges get no light or dark border. Pixels below <see cref="OpaqueAlpha"/> count as white.
    /// </summary>
    internal static float[] ToLuminance(SKBitmap bitmap)
    {
        var pixels = bitmap.GetPixelSpan();
        var lum = new float[bitmap.Width * bitmap.Height];
        for (int i = 0; i < lum.Length; i++)
        {
            int o = i * 4, alpha = pixels[o + 3];
            lum[i] = alpha < OpaqueAlpha
                ? 255f
                : (0.2126f * pixels[o] + 0.7152f * pixels[o + 1] + 0.0722f * pixels[o + 2]) * 255f / alpha; // premultiplied
        }
        return lum;
    }

    /// <summary>From this alpha on a pixel is drawn; below it, what lies underneath stays.</summary>
    internal const byte OpaqueAlpha = 128;
}
