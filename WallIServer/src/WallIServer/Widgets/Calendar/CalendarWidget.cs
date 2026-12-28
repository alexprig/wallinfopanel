namespace WallIServer.Widgets.Calendar;

/// <summary>Today's events of a shared calendar.</summary>
/// <param name="maxWait">How long the editor waits for a calendar that has to be fetched first; 5 s by default.</param>
public sealed class CalendarWidget(CalendarCache cache, TimeSpan? maxWait = null) : IWidget
{
    private readonly TimeSpan _maxWait = maxWait ?? TimeSpan.FromSeconds(5);

    public string Type => CalendarSettings.Type;
    public string Name => "Calendar";
    public int DefaultWidth => 264;
    public int DefaultHeight => 248;
    public string? Credit => null;
    public string? CreditUrl => null;
    public IReadOnlyList<WidgetSetting> SharedSettings => [];
    public IReadOnlyList<WidgetSetting> OwnSettings => CalendarSettings.Own;

    public async Task<PreparedWidget> PrepareAsync(WidgetContext context, CancellationToken ct)
    {
        if (CalendarSettings.LinkOf(context.Own) is not { } link) return Message("Choose a calendar");
        var data = context.MayWait
            ? await cache.ReadOrFetchAsync(link, _maxWait, ct)
            : await cache.ReadAsync(link, ct);
        if (data is null || !CalendarCache.CanBeShown(data, context.Now)) return Message("No data");

        var options = CalendarSettings.OptionsOf(context.Own);
        var view = CalendarView.Create(data, options, context.Now, context.TimeZone);
        return new((canvas, box) => CalendarDrawing.Draw(canvas, box, view, options.TwelveHours, options.StrikePassed), view.NextChange);
    }

    private static PreparedWidget Message(string message) =>
        new((canvas, box) => WidgetCanvas.Message(canvas, box, message));
}
