using SkiaSharp;
using WallIServer.Boards;
using WallIServer.Imaging;
using WallIServer.Widgets;

namespace WallIServer.Tests;

public class BlackWhiteTests
{
    private const float Dark = 85, Light = 170;

    private static byte[] Convert(int width, params float[] luminance) => BlackWhite.Convert(luminance, width, luminance.Length / width);

    private static double BlackShare(byte[] levels) => levels.Count(l => l == Gray2.Black) / (double)levels.Length;

    [Theory]
    [InlineData(0, 1.0)]
    [InlineData(Dark, 2 / 3.0)]
    [InlineData(Light, 1 / 3.0)]
    [InlineData(255, 0.0)]
    public void Areas_KeepTheirBrightness(float grey, double black)
    {
        var levels = Convert(12, [.. Enumerable.Repeat(grey, 144)]);
        Assert.All(levels, l => Assert.True(l is Gray2.Black or Gray2.White));
        Assert.Equal(black, BlackShare(levels), 3);
    }

    [Fact]
    public void ThinLines_DarkIsSolid_LightIsDotted()
    {
        float[] white = [.. Enumerable.Repeat(255f, 12)];
        var levels = Convert(12, [.. white, .. Enumerable.Repeat(Dark, 12), .. white, .. Enumerable.Repeat(Light, 12), .. white]);
        Assert.All(levels[12..24], l => Assert.Equal(Gray2.Black, l));
        Assert.Equal(1 / 3.0, BlackShare(levels[36..48]), 3);
        Assert.Equal(16, levels.Count(l => l == Gray2.Black)); // nothing else
    }

    [Fact]
    public void SoftEdges_BecomeHard() =>
        Assert.Equal([Gray2.Black, Gray2.Black, Gray2.Black, Gray2.White, Gray2.White], Convert(5, 0, 60, 140, 200, 255));

    [Fact]
    public void AChange_StaysLocal()
    {
        float[] before = [.. Enumerable.Repeat(Light, 400)], after = [.. before];
        after[10 * 20 + 10] = 0;
        byte[] a = Convert(20, before), b = Convert(20, after);
        for (int i = 0; i < a.Length; i++)
            if (Math.Abs(i % 20 - 10) > 2 || Math.Abs(i / 20 - 10) > 2) Assert.Equal(a[i], b[i]);
    }

    [Theory]
    [InlineData((int)Gray2.DarkGrey)]
    [InlineData((int)Gray2.LightGrey)]
    [InlineData(null)]
    public void DitheredWidget_HasNoGrey_AndStaysInItsBox(int? background)
    {
        WidgetDrawing drawing = (canvas, box) =>
        {
            WidgetCanvas.Rectangle(canvas, box.Left, box.Top, box.MidX, box.MidY, WidgetCanvas.DarkGrey);
            WidgetCanvas.Text(canvas, "Soft 12:35", box.Left, box.Bottom - 4, 20, WidgetCanvas.DarkGrey);
        };
        byte[] Levels(bool dither) => Gray2.Unpack(BoardRenderer.Render(
            new Board { Components = [new WidgetComponent { X = 40, Y = 40, W = 120, H = 80, Background = background, Dither = dither }] },
            new Dictionary<string, Parameter>(), new Dictionary<string, byte[]>(), new Dictionary<int, WidgetDrawing> { [0] = drawing }));

        Assert.Contains(Gray2.DarkGrey, Levels(dither: false));
        var dithered = Levels(dither: true);
        Assert.All(dithered, l => Assert.True(l is Gray2.Black or Gray2.White));
        for (int i = 0; i < dithered.Length; i++)
            if (i % Gray2.Width is < 40 or >= 160 || i / Gray2.Width is < 40 or >= 120) Assert.Equal(Gray2.White, dithered[i]);
    }

    [Fact]
    public void Dither_IsOffInOlderBoards()
    {
        var board = System.Text.Json.JsonSerializer.Deserialize<Board>(
            """{"components":[{"type":"widget","widget":"weather","x":0,"y":0,"w":80,"h":80}]}""", Board.JsonOptions)!;
        Assert.False(Assert.IsType<WidgetComponent>(Assert.Single(board.Components)).Dither);
    }
}
