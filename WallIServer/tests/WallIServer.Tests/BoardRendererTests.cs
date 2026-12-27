using SkiaSharp;
using WallIServer.Boards;
using WallIServer.Imaging;

namespace WallIServer.Tests;

public class BoardRendererTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 22, 35, 0, TimeSpan.Zero);
    private static readonly Dictionary<string, byte[]> NoPictures = [];

    private static IReadOnlyDictionary<string, Parameter> Parameters(DateTimeOffset? now = null, string timeZone = "UTC") =>
        new ParameterCatalog([new ClockParameters()]).Get(now ?? Now, TimeZoneInfo.FindSystemTimeZoneById(timeZone));

    private static byte[] Levels(params BoardComponent[] components) => Levels(NoPictures, components);

    private static byte[] Levels(Dictionary<string, byte[]> pictures, params BoardComponent[] components) =>
        Gray2.Unpack(BoardRenderer.Render(new Board { Components = components }, Parameters(), pictures));

    private static byte At(byte[] levels, int x, int y) => levels[y * Gray2.Width + x];

    private static TextComponent Box(int x, int y, int w, int h, byte level) => new() { X = x, Y = y, W = w, H = h, Background = level };

    [Fact]
    public void EmptyBoard_IsWhite() =>
        Assert.Equal(Gray2.CreateWhiteBody(), BoardRenderer.Render(new Board(), Parameters(), NoPictures));

    [Fact]
    public void SharpText_IsPureBlackAndWhite_InsideItsBox()
    {
        var levels = Levels(new TextComponent { X = 100, Y = 50, W = 300, H = 60, Text = "Zażółć 12:35", Size = 40, Smooth = false });
        int black = 0;
        for (int i = 0; i < levels.Length; i++)
        {
            Assert.True(levels[i] is Gray2.Black or Gray2.White);
            if (levels[i] != Gray2.Black) continue;
            black++;
            Assert.InRange(i % Gray2.Width, 100, 399);
            Assert.InRange(i / Gray2.Width, 50, 109);
        }
        Assert.InRange(black, 500, 9000);
    }

    [Fact]
    public void SmoothText_HasGreyEdges_AroundTheSameShape()
    {
        var text = new TextComponent { X = 100, Y = 50, W = 300, H = 60, Text = "Sala 28", Size = 40 };
        Assert.True(text.Smooth);
        byte[] smooth = Levels(text), sharp = Levels(text with { Smooth = false });
        Assert.Contains(Gray2.DarkGrey, smooth);
        Assert.Contains(Gray2.LightGrey, smooth);
        double ink = smooth.Sum(l => 3 - l) / 3.0, sharpInk = sharp.Sum(l => 3 - l) / 3.0;
        Assert.InRange(ink / sharpInk, 0.85, 1.15);
        for (int i = 0; i < smooth.Length; i++)
            if (i % Gray2.Width is < 100 or >= 400 || i / Gray2.Width is < 50 or >= 110) Assert.Equal(Gray2.White, smooth[i]);
    }

    [Theory]
    [InlineData(Gray2.White, Gray2.Black)]
    [InlineData(Gray2.Black, Gray2.LightGrey)]
    public void SmoothText_BlendsWithWhatIsBelow(byte level, byte background)
    {
        var levels = Levels(Box(0, 0, 200, 60, background),
            new TextComponent { W = 200, H = 60, Text = "Sala", Size = 40, Level = level, Background = null });
        var used = Enumerable.Range(0, levels.Length).Where(i => i % Gray2.Width < 200 && i / Gray2.Width < 60).Select(i => levels[i]).ToHashSet();
        Assert.Contains(level, used);
        Assert.Contains(background, used);
        // Edges lie between the two levels, never outside them.
        Assert.All(used, l => Assert.InRange(l, Math.Min(level, background), Math.Max(level, background)));
        Assert.True(used.Count > 2);
    }

    [Fact]
    public void Text_AlignAndBold_ChangeTheResult()
    {
        var left = new TextComponent { X = 0, Y = 0, W = 400, H = 40, Text = "Hi" };
        int FirstBlack(TextComponent t)
        {
            var l = Levels(t);
            return Enumerable.Range(0, l.Length).Where(i => l[i] == 0).Min(i => i % Gray2.Width);
        }
        Assert.InRange(FirstBlack(left), 0, 10);
        Assert.InRange(FirstBlack(left with { Align = TextAlign.Center }), 180, 200);
        Assert.InRange(FirstBlack(left with { Align = TextAlign.Right }), 370, 399);
        Assert.True(Levels(left with { Bold = true }).Count(v => v == 0) > Levels(left).Count(v => v == 0));
    }

    [Fact]
    public void Text_OverABox_WithoutBackground_KeepsTheBox()
    {
        var levels = Levels(Box(0, 0, 200, 60, Gray2.LightGrey),
            new TextComponent { X = 0, Y = 0, W = 200, H = 60, Text = "Hi", Background = null, Level = Gray2.White });
        Assert.Equal(Gray2.LightGrey, At(levels, 199, 0));
        Assert.Contains(Gray2.White, levels[..(60 * Gray2.Width)].Where((_, i) => i % Gray2.Width < 200));
    }

    [Fact]
    public void LaterComponents_AreOnTop_AndEverythingIsClipped()
    {
        var levels = Levels(Box(-20, -20, 60, 60, Gray2.Black), Box(20, 20, 2000, 2000, Gray2.LightGrey));
        Assert.Equal(Gray2.Black, At(levels, 0, 0));
        Assert.Equal(Gray2.LightGrey, At(levels, 30, 30));
        Assert.Equal(Gray2.LightGrey, At(levels, 791, 271));
        Assert.Equal(Gray2.White, At(levels, 100, 0));
    }

    [Fact]
    public void ChangingText_LeavesAPictureUntouched()
    {
        var pictures = new Dictionary<string, byte[]> { ["p"] = TestImages.GradientPng(300, 200) };
        var picture = new ImageComponent { X = 300, Y = 20, W = 300, H = 200, PictureId = "p" };
        TextComponent Clock(string text) => new() { X = 0, Y = 0, W = 320, H = 80, Text = text, Size = 60 };
        var a = Levels(pictures, Clock("12:35"), picture);
        var b = Levels(pictures, Clock("12:36"), picture);
        Assert.NotEqual(a, b);
        for (int i = 0; i < a.Length; i++)
            if (i % Gray2.Width >= 300) Assert.Equal(a[i], b[i]);
        Assert.Contains(Gray2.DarkGrey, a);
    }

    [Fact]
    public void Picture_Contain_LeavesTheRestOfTheBoxUntouched()
    {
        var pictures = new Dictionary<string, byte[]> { ["p"] = TestImages.SolidPng(10, 10, SKColors.Black) };
        var levels = Levels(pictures, Box(0, 0, 300, 100, Gray2.LightGrey), new ImageComponent { X = 0, Y = 0, W = 300, H = 100, PictureId = "p" });
        Assert.Equal(Gray2.LightGrey, At(levels, 50, 50));
        Assert.Equal(Gray2.Black, At(levels, 150, 50));
    }

    [Fact]
    public void Picture_RotatesClockwiseAroundTheBoxCentre()
    {
        // Left half black, right half white → after 90° the top is black.
        using var bmp = new SKBitmap(new SKImageInfo(100, 100, SKColorType.Rgba8888, SKAlphaType.Premul));
        bmp.Erase(SKColors.White);
        for (int y = 0; y < 100; y++) for (int x = 0; x < 50; x++) bmp.SetPixel(x, y, SKColors.Black);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        var levels = Levels(new Dictionary<string, byte[]> { ["p"] = data.ToArray() }, new ImageComponent { X = 100, Y = 100, W = 100, H = 100, PictureId = "p", Rotation = 90 });
        Assert.Equal(Gray2.Black, At(levels, 180, 110));
        Assert.Equal(Gray2.White, At(levels, 120, 190));

        // A wide box turned by 90° becomes tall.
        var tall = Levels(new Dictionary<string, byte[]> { ["p"] = TestImages.SolidPng(10, 10, SKColors.Black) },
            new ImageComponent { X = 100, Y = 100, W = 160, H = 20, PictureId = "p", Rotation = 90, Fit = FitMode.Stretch });
        Assert.Equal(Gray2.Black, At(tall, 180, 40));
        Assert.Equal(Gray2.White, At(tall, 110, 110));
    }

    [Fact]
    public void HalfTransparentPixels_KeepTheirOwnColour()
    {
        var pictures = new Dictionary<string, byte[]> { ["p"] = TestImages.SolidPng(10, 10, new SKColor(0, 0, 0, 140)) };
        var levels = Levels(pictures, Box(0, 0, 80, 80, Gray2.Black), new ImageComponent { W = 80, H = 80, PictureId = "p", Dither = false });
        Assert.Equal(Gray2.Black, At(levels, 40, 40)); // no light halo on dark boxes
    }

    [Fact]
    public void OnePictureUsedTwice_WithAnotherBetween_KeepsTheOrder()
    {
        var pictures = new Dictionary<string, byte[]>
        {
            ["black"] = TestImages.SolidPng(10, 10, SKColors.Black),
            ["white"] = TestImages.SolidPng(10, 10, SKColors.White),
        };
        ImageComponent At3(string id, int x) => new() { X = x, W = 40, H = 40, PictureId = id };
        var levels = Levels(pictures, At3("black", 0), At3("white", 20), At3("black", 40));
        Assert.Equal([Gray2.Black, Gray2.White, Gray2.Black], new[] { At(levels, 10, 10), At(levels, 30, 10), At(levels, 50, 10) });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrBrokenPicture_IsAnEmptyFrame(bool broken)
    {
        var pictures = new Dictionary<string, byte[]>();
        if (broken) pictures["p"] = "nonsense"u8.ToArray();
        var levels = Levels(pictures, new ImageComponent { X = 10, Y = 10, W = 50, H = 40, PictureId = "p" });
        Assert.Equal(Gray2.Black, At(levels, 10, 10));
        Assert.Equal(Gray2.Black, At(levels, 59, 49));
        Assert.Equal(Gray2.White, At(levels, 60, 50));
        Assert.Equal(Gray2.White, At(levels, 35, 14));
    }

    [Theory]
    [InlineData("{time}", "23:35")]
    [InlineData("at {TIME:HH-mm}!", "at 23-35!")]
    [InlineData("{date:yyyy-MM-dd} {date}", "2026-12-27 27.12.2026")]
    [InlineData("{date:dddd}", "Sunday")]
    [InlineData("{outside}", "—")]
    [InlineData("{time:dd}", "—")]
    [InlineData("{ not one } {", "{ not one } {")]
    public void Placeholders_AreFilled_InTheDeviceTimeZone(string text, string expected) =>
        Assert.Equal(expected, Placeholders.Fill(text, Parameters(timeZone: "Europe/Warsaw")));

    [Fact]
    public void NextChange_IsLocalMidnight_OnlyWhenTheDateIsShown()
    {
        Board Text(string t) => new() { Components = [new TextComponent { Text = t }] };
        var parameters = Parameters(timeZone: "Europe/Warsaw");
        Assert.Null(Placeholders.NextChange(Text("{time}"), parameters));
        Assert.Null(Placeholders.NextChange(new Board(), parameters));
        Assert.Equal(new DateTimeOffset(2026, 12, 27, 23, 0, 0, TimeSpan.Zero), Placeholders.NextChange(Text("{time} {date}"), parameters));
    }

    [Fact]
    public void Validator_NamesTheField()
    {
        Assert.Empty(BoardValidator.Validate(new Board { Components = [new TextComponent { W = 8, H = 8 }] }));
        var errors = BoardValidator.Validate(new Board
        {
            Components =
            [
                new TextComponent { W = 7, H = 8, Size = 7, Level = 4, Background = -1, Text = new string('x', 201) },
                new ImageComponent { X = 2001, W = 8, H = 2001, Rotation = 360 },
                null!,
            ],
        });
        Assert.Equal(
            ["components[0].background", "components[0].level", "components[0].size", "components[0].text", "components[0].w",
             "components[1].h", "components[1].pictureId", "components[1].rotation", "components[1].x", "components[2]"],
            errors.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("components", BoardValidator.Validate(new Board { Components = [.. Enumerable.Repeat(Box(0, 0, 8, 8, 0), 51)] }).Keys);
    }
}
