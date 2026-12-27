using SkiaSharp;
using WallIServer.Imaging;

namespace WallIServer.Tests;

public class QuantizerTests
{
    [Theory]
    [InlineData(0f, 0)]
    [InlineData(42f, 0)]
    [InlineData(43f, 1)]
    [InlineData(85f, 1)]
    [InlineData(127f, 1)]
    [InlineData(128f, 2)]
    [InlineData(212f, 2)]
    [InlineData(213f, 3)]
    [InlineData(255f, 3)]
    [InlineData(-30f, 0)]
    [InlineData(400f, 3)]
    public void NearestLevel(float lum, int expected) => Assert.Equal(expected, Quantizer.NearestLevel(lum));

    [Fact]
    public void Dithering_UsesOnlyLevels0To3()
    {
        int w = 200, h = 50;
        var lum = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                lum[y * w + x] = x * 255f / (w - 1);
        var levels = new byte[w * h];
        Quantizer.Quantize(lum, levels, w, h, dither: true);
        Assert.All(levels, l => Assert.InRange(l, (byte)0, (byte)3));
        Assert.Equal(4, levels.Distinct().Count());
    }

    [Fact]
    public void FlatHalfGrey_DithersToAMix_WithMatchingMean()
    {
        int w = 100, h = 100;
        var lum = Enumerable.Repeat(127.5f, w * h).ToArray();
        var levels = new byte[w * h];
        Quantizer.Quantize(lum, levels, w, h, dither: true);
        Assert.Contains((byte)1, levels);
        Assert.Contains((byte)2, levels);
        Assert.InRange(levels.Average(l => l * 85.0), 124.0, 131.0);

        var nearest = new byte[w * h];
        Quantizer.Quantize(lum, nearest, w, h, dither: false);
        Assert.Single(nearest.Distinct());
    }

    [Fact]
    public void Quantize_Rect_LeavesOutsideUntouched()
    {
        int w = 32, h = 32;
        var lum = Enumerable.Repeat(0f, w * h).ToArray();
        var levels = Enumerable.Repeat((byte)3, w * h).ToArray();
        Quantizer.Quantize(lum, levels, w, h, dither: true, 8, 8, 8, 8);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                Assert.Equal(x is >= 8 and < 16 && y is >= 8 and < 16 ? 0 : 3, levels[y * w + x]);
    }

    [Fact]
    public void FitRect_Modes()
    {
        Assert.Equal(new SKRect(260, 0, 532, 272), ImageComposer.FitRect(100, 100, 792, 272, FitMode.Contain));
        Assert.Equal(new SKRect(0, -260, 792, 532), ImageComposer.FitRect(100, 100, 792, 272, FitMode.Cover));
        Assert.Equal(new SKRect(0, 0, 792, 272), ImageComposer.FitRect(100, 100, 792, 272, FitMode.Stretch));
    }

    [Fact]
    public void Normalize_ShrinksLargePictures_AndKeepsSmallOnes()
    {
        var (_, w, h) = ImageComposer.Normalize(TestImages.SolidPng(3200, 800, SKColors.Black));
        Assert.Equal((1600, 400), (w, h));
        var (png, w2, h2) = ImageComposer.Normalize(TestImages.GradientPng(64, 4));
        Assert.Equal((64, 4), (w2, h2));
        using var bmp = SKBitmap.Decode(png);
        Assert.Equal(new SKColor(255, 255, 255), bmp.GetPixel(63, 0));
    }

    [Fact]
    public void Normalize_RejectsGarbage() =>
        Assert.Throws<ImageDecodeException>(() => ImageComposer.Normalize("not an image"u8.ToArray()));
}
