using SkiaSharp;
using WallIServer.Widgets.Weather;
using static WallIServer.Widgets.Weather.WeatherPart;

namespace WallIServer.Tests;

public class WeatherLayoutTests
{
    private static readonly WeatherPart[] All = [Now, Details, Hours, Forecast];

    private static SKRect Box(float w, float h) => SKRect.Create(20, 10, w, h);

    private static int Columns(IReadOnlyList<PlacedPart> parts) => parts.Select(p => p.Box.Left).Distinct().Count();

    [Fact]
    public void DefaultBox_StacksAllParts()
    {
        var (scale, parts) = WeatherLayout.Arrange(All, Box(296, 248));
        Assert.Equal(All, parts.Select(p => p.Part));
        Assert.Equal(1, Columns(parts));
        Assert.InRange(scale, 1f, 1.02f);
        Assert.All(parts, p => Assert.False(p.Compact));
    }

    [Fact]
    public void WideLowBox_IsSideBySide()
    {
        var (scale, parts) = WeatherLayout.Arrange(All, Box(792, 80));
        Assert.Equal([Now, Details, Hours], parts.Select(p => p.Part));
        Assert.Equal(3, Columns(parts));
        Assert.Equal(0.91f, scale, 0.005f);
    }

    [Fact]
    public void SmallBox_DropsLastParts()
    {
        var (scale, parts) = WeatherLayout.Arrange(All, Box(296, 100));
        Assert.Equal([Now, Details], parts.Select(p => p.Part));
        Assert.True(scale >= 0.9f);
    }

    [Fact]
    public void TinyBox_IsCompactNow()
    {
        var (scale, parts) = WeatherLayout.Arrange(All, Box(144, 64));
        var part = Assert.Single(parts);
        Assert.Equal(new PlacedPart(Now, Box(144, 64), Compact: true), part);
        Assert.Equal(64 / 72f, scale, 0.001f);
    }

    [Fact]
    public void SinglePart_ShrinksToFit()
    {
        var (scale, parts) = WeatherLayout.Arrange([Forecast], Box(145, 80));
        Assert.Equal(new PlacedPart(Forecast, Box(145, 80), Compact: false), Assert.Single(parts));
        Assert.Equal(0.5f, scale, 0.001f);
    }

    [Fact]
    public void NoParts_IsEmpty() => Assert.Empty(WeatherLayout.Arrange([], Box(296, 248)).Parts);

    [Fact]
    public void SpareHeight_IsSharedByPartHeight()
    {
        var (_, parts) = WeatherLayout.Arrange([Now, Details], Box(290, 184)); // twice the height needed
        Assert.Equal([144f, 40f], parts.Select(p => p.Box.Height));
    }

    [Fact]
    public void EquallyLargeSplits_TakeTheLowestColumns()
    {
        var (_, parts) = WeatherLayout.Arrange(All, Box(592, 248)); // the width decides, whatever the split
        Assert.Equal(2, Columns(parts));
        Assert.Equal(parts[0].Box.Left, parts[1].Box.Left);
        Assert.Equal(parts[2].Box.Left, parts[3].Box.Left);
    }

    public static TheoryData<int, float, float> Selections()
    {
        var data = new TheoryData<int, float, float>();
        (float, float)[] sizes = [(296, 248), (592, 248), (792, 80), (144, 64), (8, 8)];
        for (int selection = 1; selection < 16; selection++)
            foreach (var (w, h) in sizes) data.Add(selection, w, h);
        return data;
    }

    [Theory]
    [MemberData(nameof(Selections))]
    public void Parts_StayInsideTheBox_AndDontOverlap(int selection, float w, float h)
    {
        var wanted = All.Where(p => (selection & (1 << (int)p)) != 0).ToList();
        var box = Box(w, h);
        var (scale, parts) = WeatherLayout.Arrange(wanted, box);

        Assert.NotEmpty(parts);
        Assert.Equal(wanted.Take(parts.Count), parts.Select(p => p.Part));
        Assert.True(scale >= 0.9f || parts.Count == 1);
        var allowed = SKRect.Inflate(box, 0.01f, 0.01f); // rounding
        for (int i = 0; i < parts.Count; i++)
        {
            Assert.True(allowed.Contains(parts[i].Box));
            for (int j = 0; j < i; j++)
            {
                var common = SKRect.Intersect(parts[i].Box, parts[j].Box);
                Assert.True(common.Width < 0.01f || common.Height < 0.01f);
            }
        }
    }
}
