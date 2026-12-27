using WallIServer.Imaging;

namespace WallIServer.Boards;

/// <summary>Checks a board's values. Error keys name the field, e.g. <c>components[2].w</c>.</summary>
public static class BoardValidator
{
    public const int MaxComponents = 50;
    public const int MaxTextLength = 200;
    public const int MinSide = 8;
    public const int MaxSide = 2000;
    public const int MinTextSize = 8;
    public const int MaxTextSize = Gray2.Height;

    public static Dictionary<string, string[]> Validate(Board board)
    {
        var errors = new Dictionary<string, string[]>();
        if (board.Components is null)
        {
            errors["components"] = ["components must be a list."];
            return errors;
        }
        if (board.Components.Count > MaxComponents)
        {
            errors["components"] = [$"A board can have at most {MaxComponents} components."];
            return errors;
        }

        for (int i = 0; i < board.Components.Count; i++)
        {
            var key = $"components[{i}]";
            var c = board.Components[i];
            if (c is null)
            {
                errors[key] = ["A component can't be null."];
                continue;
            }
            Range(key, "x", c.X, -MaxSide, MaxSide);
            Range(key, "y", c.Y, -MaxSide, MaxSide);
            Range(key, "w", c.W, MinSide, MaxSide);
            Range(key, "h", c.H, MinSide, MaxSide);
            switch (c)
            {
                case TextComponent t:
                    if (t.Text is null || t.Text.Length > MaxTextLength)
                        errors[$"{key}.text"] = [$"text must be at most {MaxTextLength} characters."];
                    Range(key, "size", t.Size, MinTextSize, MaxTextSize);
                    Range(key, "level", t.Level, Gray2.Black, Gray2.White);
                    if (t.Background is { } background) Range(key, "background", background, Gray2.Black, Gray2.White);
                    break;
                case ImageComponent p:
                    if (string.IsNullOrEmpty(p.PictureId)) errors[$"{key}.pictureId"] = ["pictureId is required."];
                    Range(key, "rotation", p.Rotation, 0, 359);
                    break;
            }
        }
        return errors;

        void Range(string key, string field, int value, int min, int max)
        {
            if (value < min || value > max) errors[$"{key}.{field}"] = [$"{field} must be between {min} and {max}."];
        }
    }
}
