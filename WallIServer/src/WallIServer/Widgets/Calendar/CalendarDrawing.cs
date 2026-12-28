using SkiaSharp;
using static WallIServer.Widgets.WidgetCanvas;

namespace WallIServer.Widgets.Calendar;

/// <summary>
/// Draws the events like the agenda of <c>samples/make_dashboard.html</c>. Numbers in here are pixels of that
/// sample; they are multiplied by the scale. Unlike there, everything is pure black or white with hard edges:
/// the panel can refresh the changed parts without flashing only when no changed pixel is grey.
/// </summary>
public static class CalendarDrawing
{
    private const float SampleWidth = 252, MaxScale = 1.6f;
    private const float HeaderHeight = 21, RowHeight = 23, HighlightHeight = 21;
    private const float TimeSize = 12, TitleSize = 13, CountdownSize = 11;
    private const float Margin = 8, Gap = 10;
    /// <summary>With less space for the next event's title, the time until it is left out.</summary>
    private const float SmallestTitle = 60;

    /// <param name="missing">The number of calendars without data; the header says so.</param>
    public static void Draw(SKCanvas canvas, SKRect box, CalendarView view, bool twelveHours, bool strikePassed, int missing = 0)
    {
        float scale = Math.Clamp(box.Width / SampleWidth, 1, MaxScale);
        // A low box: larger text only as long as there is space for three rows.
        scale = Math.Clamp(box.Height / (HeaderHeight + 3 * RowHeight), 1, scale);

        float top = box.Top;
        int capacity = Capacity(box.Height - HeaderHeight * scale, scale);
        if (capacity >= 1)
        {
            DrawHeader(canvas, box, scale, missing > 0 ? Counted(missing, "calendar") + " missing" : Counted(view.EventCount, "event"));
            top += HeaderHeight * scale;
        }
        else capacity = Math.Max(1, Capacity(box.Height, scale)); // the events matter more than the header

        var (rows, more) = view.Fit(capacity);
        int used = rows.Count + (more > 0 ? 1 : 0);
        if (rows.Count == 0)
        {
            var nothing = view.EventCount == 0 ? "No events today" : "No more events today";
            if (capacity == 1 || view.Upcoming.Count == 0)
            {
                Message(canvas, new SKRect(box.Left, top, box.Right, box.Bottom), nothing, sharp: true);
                return;
            }
            Sharp(canvas, nothing, box.Left + Margin * scale, Baseline(top, scale), TitleSize * scale, Black, maxWidth: box.Width - 2 * Margin * scale);
            used = 1;
        }
        DrawUpcoming(canvas, box, top + used * RowHeight * scale, scale, [.. view.Upcoming.Take(capacity - used)]);

        float titleOffset = (Margin + Gap) * scale + Width(twelveHours ? "12:00 PM" : "00:00", TimeSize * scale, bold: true);
        for (int i = 0; i < rows.Count; i++)
        {
            float y = MathF.Round(top + i * RowHeight * scale);
            if (rows[i].State == RowState.Next) DrawNext(canvas, box, y, scale, rows[i], titleOffset, view.Countdown);
            else DrawRow(canvas, box, y, scale, rows[i], titleOffset, strikePassed);

            bool last = i == rows.Count - 1;
            if (rows[i].State != RowState.Next && (last ? more > 0 : rows[i + 1].State != RowState.Next))
                DottedLine(canvas, box.Left + Margin * scale, box.Right - Margin * scale, y + (RowHeight - 1) * scale, Black, gap: 2);
        }
        if (more > 0)
            Sharp(canvas, $"+{more} more", box.Left + titleOffset, Baseline(top + rows.Count * RowHeight * scale, scale),
                TimeSize * scale, Black, maxWidth: box.Width - titleOffset);
    }

    /// <summary>The next days below today's events, set apart by a darker line.</summary>
    private static void DrawUpcoming(SKCanvas canvas, SKRect box, float top, float scale, IReadOnlyList<UpcomingRow> rows)
    {
        if (rows.Count == 0) return;
        float left = box.Left + Margin * scale, right = box.Right - Margin * scale;
        float x = left + rows.Max(r => Width(r.Day, TimeSize * scale, bold: true)) + Gap * scale;
        for (int i = 0; i < rows.Count; i++)
        {
            float y = MathF.Round(top + i * RowHeight * scale), baseline = Baseline(y, scale);
            if (rows[i].Day.Length > 0) // events of one day belong together
            {
                if (i == 0) HorizontalLine(canvas, left, right, y - scale, scale, Black);
                else DottedLine(canvas, left, right, y - scale, Black, gap: 2);
            }
            Sharp(canvas, rows[i].Day, left, baseline, TimeSize * scale, Black, bold: true);
            Sharp(canvas, Shortened(rows[i].Title, TitleSize * scale, false, right - x), x, baseline, TitleSize * scale, Black);
        }
    }

    /// <summary>The last row needs no space below it.</summary>
    private static int Capacity(float height, float scale) =>
        (int)MathF.Floor((height + (RowHeight - HighlightHeight) * scale) / (RowHeight * scale));

    private static float Baseline(float top, float scale) => top + 15 * scale;

    private static void Sharp(SKCanvas canvas, string text, float x, float y, float size, SKColor color, bool bold = false,
        SKTextAlign align = SKTextAlign.Left, float spacing = 0, float maxWidth = float.PositiveInfinity, bool dithered = false) =>
        Text(canvas, text, x, y, size, color, bold, align, spacing, maxWidth, sharp: true, dithered);

    private static string Counted(int count, string what) => count == 1 ? $"1 {what}" : $"{count} {what}s";

    private static void DrawHeader(SKCanvas canvas, SKRect box, float scale, string note)
    {
        float y = box.Top + 12 * scale, size = 11 * scale, half = box.Width / 2 - 6 * scale;
        Sharp(canvas, "TODAY", box.Left + 4 * scale, y, size, Black, bold: true, spacing: 0.13f, maxWidth: half);
        Sharp(canvas, note, box.Right - 4 * scale, y, size, Black,
            align: SKTextAlign.Right, maxWidth: half);
    }

    /// <summary>
    /// The titles of passed events are dithered instead of grey, and bold: thin letters would fall apart. Their
    /// times are only thin: dithered, a 6 looks like an 8.
    /// </summary>
    private static void DrawRow(SKCanvas canvas, SKRect box, float top, float scale, CalendarRow row, float titleOffset, bool strike)
    {
        bool passed = row.State == RowState.Passed;
        float x = box.Left + titleOffset, size = TitleSize * scale, y = Baseline(top, scale);
        var title = Shortened(row.Title, size, passed, box.Right - Margin * scale - x);
        Sharp(canvas, row.Time, box.Left + Margin * scale, y, TimeSize * scale, Black, bold: !passed);
        Sharp(canvas, title, x, y, size, Black, bold: passed, dithered: passed);
        if (passed && strike)
            HorizontalLine(canvas, x, x + Width(title, size, bold: true), top + 10 * scale, scale, Black);
    }

    /// <summary>
    /// White on a black rectangle.
    /// </summary>
    private static void DrawNext(SKCanvas canvas, SKRect box, float top, float scale, CalendarRow row, float titleOffset, string? countdown)
    {
        using (var black = new SKPaint { Color = Black, IsAntialias = false })
            canvas.DrawRoundRect(new SKRect(box.Left, top, box.Right, MathF.Round(top + HighlightHeight * scale)), 4 * scale, 4 * scale, black);

        float x = box.Left + titleOffset, right = box.Right - Margin * scale, y = Baseline(top, scale);
        if (countdown is not null)
        {
            // Digits are equally wide, so the title keeps its place while the minutes pass.
            float width = Width(countdown, CountdownSize * scale, bold: true);
            if (right - width - Gap * scale - x >= SmallestTitle * scale)
            {
                Sharp(canvas, countdown, MathF.Round(right - width), y, CountdownSize * scale, SKColors.White, bold: true);
                right -= width + Gap * scale;
            }
        }
        Sharp(canvas, row.Time, box.Left + Margin * scale, y, TimeSize * scale, SKColors.White, bold: true);
        Sharp(canvas, Shortened(row.Title, TitleSize * scale, true, right - x), x, y, TitleSize * scale, SKColors.White, bold: true);
    }
}
