using SkiaSharp;
using static WallIServer.Widgets.WidgetCanvas;

namespace WallIServer.Widgets.Calendar;

/// <summary>
/// Draws the events like the agenda of <c>samples/make_dashboard.html</c>. Numbers in here are pixels of that
/// sample; they are multiplied by the scale.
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
                Message(canvas, new SKRect(box.Left, top, box.Right, box.Bottom), nothing);
                return;
            }
            Text(canvas, nothing, box.Left + Margin * scale, Baseline(top, scale), TitleSize * scale, DarkGrey, maxWidth: box.Width - 2 * Margin * scale);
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
                HorizontalLine(canvas, box.Left + Margin * scale, box.Right - Margin * scale, y + (RowHeight - 1) * scale, scale, LightGrey);
        }
        if (more > 0)
            Text(canvas, $"+{more} more", box.Left + titleOffset, Baseline(top + rows.Count * RowHeight * scale, scale),
                TimeSize * scale, DarkGrey, maxWidth: box.Width - titleOffset);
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
                HorizontalLine(canvas, left, right, y - scale, scale, i == 0 ? DarkGrey : LightGrey);
            Text(canvas, rows[i].Day, left, baseline, TimeSize * scale, DarkGrey, bold: true);
            Text(canvas, Shortened(rows[i].Title, TitleSize * scale, false, right - x), x, baseline, TitleSize * scale, Black);
        }
    }

    /// <summary>The last row needs no space below it.</summary>
    private static int Capacity(float height, float scale) =>
        (int)MathF.Floor((height + (RowHeight - HighlightHeight) * scale) / (RowHeight * scale));

    private static float Baseline(float top, float scale) => top + 15 * scale;

    private static string Counted(int count, string what) => count == 1 ? $"1 {what}" : $"{count} {what}s";

    private static void DrawHeader(SKCanvas canvas, SKRect box, float scale, string note)
    {
        float y = box.Top + 12 * scale, size = 11 * scale, half = box.Width / 2 - 6 * scale;
        Text(canvas, "TODAY", box.Left + 4 * scale, y, size, Black, bold: true, spacing: 0.13f, maxWidth: half);
        Text(canvas, note, box.Right - 4 * scale, y, size, DarkGrey,
            align: SKTextAlign.Right, maxWidth: half);
    }

    private static void DrawRow(SKCanvas canvas, SKRect box, float top, float scale, CalendarRow row, float titleOffset, bool strike)
    {
        bool passed = row.State == RowState.Passed;
        float x = box.Left + titleOffset, size = TitleSize * scale, y = Baseline(top, scale);
        var title = Shortened(row.Title, size, false, box.Right - Margin * scale - x);
        Text(canvas, row.Time, box.Left + Margin * scale, y, TimeSize * scale, passed ? LightGrey : DarkGrey, bold: true);
        Text(canvas, title, x, y, size, passed ? LightGrey : Black);
        if (passed && strike)
            HorizontalLine(canvas, x, x + Width(title, size, bold: false), top + 10 * scale, scale, LightGrey);
    }

    /// <summary>
    /// White on a black rectangle. The rectangle and the time until the event have hard edges, so that the panel
    /// can use its fast refresh when only that time has changed.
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
                Text(canvas, countdown, MathF.Round(right - width), y, CountdownSize * scale, SKColors.White, bold: true, sharp: true);
                right -= width + Gap * scale;
            }
        }
        Text(canvas, row.Time, box.Left + Margin * scale, y, TimeSize * scale, SKColors.White, bold: true);
        Text(canvas, Shortened(row.Title, TitleSize * scale, true, right - x), x, y, TitleSize * scale, SKColors.White, bold: true);
    }
}
