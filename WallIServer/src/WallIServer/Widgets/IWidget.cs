using System.Text.Json.Nodes;
using SkiaSharp;
using WallIServer.Boards;

namespace WallIServer.Widgets;

/// <summary>Draws a prepared widget into its box. The canvas is already clipped to the box.</summary>
public delegate void WidgetDrawing(SKCanvas canvas, SKRect box);

/// <summary>What a widget draws from: its settings (defaults filled in), the time and the parameters.</summary>
/// <param name="TimeZone">The panel's time zone.</param>
/// <param name="MayWait">True for the editor, false for the panel: then nothing slow may be waited for.</param>
/// <param name="Parameters">The current parameters by name, those of the panel included.</param>
public sealed record WidgetContext(JsonObject Shared, JsonObject Own, DateTimeOffset Now, TimeZoneInfo TimeZone, bool MayWait,
    IReadOnlyDictionary<string, Parameter> Parameters);

/// <summary>A widget that is ready to be drawn.</summary>
/// <param name="NextChange">When the panel should wake up to show it anew, or null when it needn't.</param>
public sealed record PreparedWidget(WidgetDrawing Draw, DateTimeOffset? NextChange = null);

/// <summary>What is wrong with a valid setting in practice, for the editor.</summary>
/// <param name="Index">The position in the setting's list.</param>
public sealed record WidgetProblem(string Setting, int Index, string Message);

/// <summary>A kind of widget that can be placed on boards.</summary>
public interface IWidget
{
    /// <summary>The name used in boards, URLs and file names: lower-case letters, digits and hyphens.</summary>
    string Type { get; }
    string Name { get; }
    int DefaultWidth { get; }
    int DefaultHeight { get; }
    /// <summary>Who to thank for the data, shown in the shared settings dialog.</summary>
    string? Credit { get; }
    string? CreditUrl { get; }
    /// <summary>One set for all copies of the widget.</summary>
    IReadOnlyList<WidgetSetting> SharedSettings { get; }
    /// <summary>One set for each copy on a board.</summary>
    IReadOnlyList<WidgetSetting> OwnSettings { get; }

    /// <summary>Collects what is needed and returns the drawing. Called for several copies at once.</summary>
    Task<PreparedWidget> PrepareAsync(WidgetContext context, CancellationToken ct);

    /// <summary>What keeps a copy with these own settings (defaults filled in) from showing everything. May wait for data.</summary>
    Task<IReadOnlyList<WidgetProblem>> FindProblemsAsync(JsonObject own, CancellationToken ct) => Task.FromResult<IReadOnlyList<WidgetProblem>>([]);
}
