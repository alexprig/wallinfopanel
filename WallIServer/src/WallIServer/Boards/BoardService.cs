using WallIServer.Storage;
using WallIServer.Widgets;

namespace WallIServer.Boards;

/// <summary>A drawn board. <c>NextChange</c>: when a shown parameter or widget next needs a wake-up, if any.</summary>
public sealed record RenderedBoard(byte[] Body, DateTimeOffset? NextChange);

/// <summary>Collects what a board needs (pictures, parameters, widgets) and draws it.</summary>
public sealed class BoardService(PictureStore pictures, ParameterCatalog parameters, WidgetCatalog widgets,
    WidgetSettingsStore widgetSettings, TimeProvider time, ILogger<BoardService> log)
{
    /// <param name="mayWait">Whether widgets may wait for data: true for the editor, false for the panel.</param>
    public async Task<RenderedBoard> RenderAsync(DeviceRecord device, Board board, bool mayWait, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var timeZone = device.ResolveTimeZone();
        var values = parameters.Get(now, timeZone, device);
        var files = new Dictionary<string, byte[]>();
        foreach (var id in board.Components.OfType<ImageComponent>().Select(c => c.PictureId).Distinct())
            if (await pictures.ReadAsync(id, ct) is { } file) files[id] = file;

        // All at once: several widgets waiting for new data take one wait, not one each.
        var prepared = await Task.WhenAll(board.Components.Select(c => c is WidgetComponent w
            ? PrepareAsync(w, now, timeZone, mayWait, values, ct)
            : Task.FromResult<PreparedWidget?>(null)));
        var drawings = new Dictionary<int, WidgetDrawing>();
        for (int i = 0; i < prepared.Length; i++)
            if (prepared[i] is { } widget)
                drawings[i] = widget.Draw;

        var nextChange = prepared.Select(p => p?.NextChange).Append(Placeholders.NextChange(board, values)).Min(); // ignores nulls
        return new RenderedBoard(BoardRenderer.Render(board, values, files, drawings), nextChange);
    }

    /// <summary>One widget ready to draw, or null when it is unknown or fails. Either is logged.</summary>
    private async Task<PreparedWidget?> PrepareAsync(WidgetComponent c, DateTimeOffset now, TimeZoneInfo timeZone, bool mayWait,
        IReadOnlyDictionary<string, Parameter> values, CancellationToken ct)
    {
        if (widgets.Find(c.Widget) is not { } widget)
        {
            log.LogError("Widget {Widget}: unknown, drawing an empty frame", c.Widget);
            return null;
        }
        try
        {
            var context = new WidgetContext(await widgetSettings.LoadAsync(widget, ct),
                WidgetCatalog.WithDefaults(widget.OwnSettings, c.Settings), now, timeZone, mayWait, values);
            var prepared = await widget.PrepareAsync(context, ct);
            return prepared with { Draw = (canvas, box) =>
            {
                try { prepared.Draw(canvas, box); }
                catch (Exception ex)
                {
                    log.LogError(ex, "Widget {Widget}: drawing failed", widget.Type);
                    throw; // the renderer draws the empty frame instead
                }
            } };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogError(ex, "Widget {Widget}: preparing failed", widget.Type);
            return null;
        }
    }
}
