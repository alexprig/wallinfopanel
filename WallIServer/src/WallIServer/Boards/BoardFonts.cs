using SkiaSharp;

namespace WallIServer.Boards;

/// <summary>The embedded fonts for everything drawn on a board, so all servers draw the same.</summary>
public static class BoardFonts
{
    public static SKTypeface Regular { get; } = Load("NotoSans-Regular.ttf");
    public static SKTypeface Bold { get; } = Load("NotoSans-Bold.ttf");

    private static SKTypeface Load(string name)
    {
        using var stream = typeof(BoardFonts).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Font {name} is not embedded.");
        return SKTypeface.FromStream(stream) ?? throw new InvalidOperationException($"Font {name} can't be read.");
    }
}
