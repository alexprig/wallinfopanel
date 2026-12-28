using SkiaSharp;

namespace WallIServer.Widgets.Weather;

/// <summary>The parts of the weather widget, in the order they are shown.</summary>
public enum WeatherPart { Now, Details, Hours, Forecast }

/// <summary>A part and its place. <c>Compact</c>: only the icon and the temperature of "now".</summary>
public sealed record PlacedPart(WeatherPart Part, SKRect Box, bool Compact);

/// <summary>Fills a box with the chosen parts, as large as possible.</summary>
public static class WeatherLayout
{
    /// <summary>Width of every part at scale 1, the size of the sample dashboard.</summary>
    public const float PartWidth = 290;
    public const float CompactWidth = 150;
    /// <summary>With several parts, text never gets smaller than this.</summary>
    private const float SmallestScale = 0.9f;

    /// <summary>Height of a part at scale 1.</summary>
    private static float HeightOf(WeatherPart part) => part switch
    {
        WeatherPart.Now => 72,
        WeatherPart.Details => 20,
        WeatherPart.Hours => 74,
        WeatherPart.Forecast => 80,
        _ => throw new ArgumentOutOfRangeException(nameof(part), part, null),
    };

    /// <summary>
    /// Stacks the parts in one or more columns, whichever gives the largest scale. While they are too small,
    /// the last part is left out.
    /// </summary>
    public static (float Scale, IReadOnlyList<PlacedPart> Parts) Arrange(IReadOnlyList<WeatherPart> parts, SKRect box)
    {
        for (int count = parts.Count; count > 0; count--)
        {
            var (scale, columns) = BestSplit([.. parts.Take(count)], box);
            if (scale >= SmallestScale) return (scale, Place(columns, box));
            if (count > 1) continue;
            return parts[0] == WeatherPart.Now
                ? (Math.Min(box.Width / CompactWidth, box.Height / HeightOf(WeatherPart.Now)), [new(WeatherPart.Now, box, Compact: true)])
                : (scale, Place(columns, box));
        }
        return (0, []);
    }

    /// <summary>The split with the largest scale; then the one with fewer columns, then with the lowest ones.</summary>
    private static (float Scale, List<List<WeatherPart>> Columns) BestSplit(List<WeatherPart> parts, SKRect box) =>
        Enumerable.Range(0, 1 << (parts.Count - 1))
            .Select(breaks => Split(parts, breaks))
            .Select(columns => (Columns: columns, Tallest: columns.Max(c => c.Sum(HeightOf))))
            .Select(s => (Scale: Math.Min(box.Width / (PartWidth * s.Columns.Count), box.Height / s.Tallest), s.Columns, s.Tallest))
            .OrderByDescending(s => s.Scale).ThenBy(s => s.Columns.Count).ThenBy(s => s.Tallest)
            .Select(s => (s.Scale, s.Columns))
            .First();

    /// <summary>Starts a new column after part i when bit i of <paramref name="breaks"/> is set.</summary>
    private static List<List<WeatherPart>> Split(List<WeatherPart> parts, int breaks)
    {
        List<List<WeatherPart>> columns = [[parts[0]]];
        for (int i = 1; i < parts.Count; i++)
        {
            if ((breaks & (1 << (i - 1))) != 0) columns.Add([]);
            columns[^1].Add(parts[i]);
        }
        return columns;
    }

    /// <summary>Columns share the width equally, parts share the height of their column by their own height.</summary>
    private static List<PlacedPart> Place(List<List<WeatherPart>> columns, SKRect box)
    {
        var placed = new List<PlacedPart>();
        float width = box.Width / columns.Count;
        for (int i = 0; i < columns.Count; i++)
        {
            float stretch = box.Height / columns[i].Sum(HeightOf);
            float top = box.Top;
            foreach (var part in columns[i])
            {
                float height = HeightOf(part) * stretch;
                placed.Add(new PlacedPart(part, SKRect.Create(box.Left + i * width, top, width, height), Compact: false));
                top += height;
            }
        }
        return placed;
    }
}
