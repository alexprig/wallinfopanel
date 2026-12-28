using System.Text.Json.Nodes;

namespace WallIServer.Widgets.Calendar;

/// <summary>Today's events of shared calendars, and those of the next days.</summary>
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
        var links = CalendarSettings.LinksOf(context.Own);
        if (links.Count == 0) return Message("Choose a calendar");
        // All at once: several new calendars take one wait, not one each.
        var calendars = await Task.WhenAll(links.Select(link => context.MayWait
            ? cache.ReadOrFetchAsync(link, _maxWait, ct)
            : cache.ReadAsync(link, ct)));
        var usable = calendars.OfType<CalendarData>().Where(c => CalendarCache.CanBeShown(c, context.Now)).ToList();
        if (usable.Count == 0) return Message("No data");

        var options = CalendarSettings.OptionsOf(context.Own);
        // An event that is in several calendars, such as a common appointment, is shown once.
        var view = CalendarView.Create([.. usable.SelectMany(c => c.Events).Distinct()], options, context.Now, context.TimeZone);
        int missing = links.Count - usable.Count;
        return new((canvas, box) => CalendarDrawing.Draw(canvas, box, view, options.TwelveHours, options.StrikePassed, missing), view.NextChange);
    }

    public async Task<IReadOnlyList<WidgetProblem>> FindProblemsAsync(JsonObject own, CancellationToken ct)
    {
        var messages = await Task.WhenAll(CalendarSettings.AsSaved(own).Select(link => ProblemOfAsync(link, ct)));
        return [.. messages.Index().Where(m => m.Item is not null).Select(m => new WidgetProblem("link", m.Index, m.Item!))];
    }

    private async Task<string?> ProblemOfAsync(string link, CancellationToken ct)
    {
        if (link.Length == 0) return null;
        var data = await cache.ReadOrFetchAsync(link, _maxWait, ct);
        return cache.FailureOf(link) switch
        {
            CalendarException failure => failure.Message,
            not null => "The calendar can't be loaded. The server's log says why.",
            null => data is null ? "The calendar is still loading." : null,
        };
    }

    private static PreparedWidget Message(string message) =>
        new((canvas, box) => WidgetCanvas.Message(canvas, box, message, sharp: true));
}
