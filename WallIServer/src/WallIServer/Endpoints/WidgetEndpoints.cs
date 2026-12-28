using System.Text.Json;
using System.Text.Json.Nodes;
using WallIServer.Security;
using WallIServer.Widgets;

namespace WallIServer.Endpoints;

/// <summary>Widgets and their shared settings, guarded by <c>X-Api-Key</c>.</summary>
public static class WidgetEndpoints
{
    public sealed record WidgetResponse(string Type, string Name, int DefaultWidth, int DefaultHeight,
        string? Credit, string? CreditUrl, IReadOnlyList<WidgetSetting> SharedSettings,
        IReadOnlyList<WidgetSetting> OwnSettings, JsonObject Shared);

    public static IEndpointRouteBuilder MapWidgetEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/widgets")
            .AddEndpointFilter<AdminApiKeyFilter>()
            .WithTags("Widgets")
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        g.MapGet("", ListAsync).WithName("ListWidgets")
            .WithSummary("The widgets, their settings and the current shared values.");
        g.MapPut("/{type}/settings", SaveSettingsAsync).WithName("SaveWidgetSettings")
            .WithSummary("Replace a widget's shared settings; returns them with defaults.")
            .Accepts<JsonObject>("application/json").ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);
        return app;
    }

    private static async Task<IResult> ListAsync(WidgetCatalog catalog, WidgetSettingsStore store, CancellationToken ct)
    {
        var result = new List<WidgetResponse>();
        foreach (var w in catalog.All)
            result.Add(new WidgetResponse(w.Type, w.Name, w.DefaultWidth, w.DefaultHeight, w.Credit, w.CreditUrl,
                w.SharedSettings, w.OwnSettings, await store.LoadAsync(w, ct)));
        return Results.Ok(result);
    }

    private static async Task<IResult> SaveSettingsAsync(string type, HttpRequest request, WidgetCatalog catalog, WidgetSettingsStore store, CancellationToken ct)
    {
        if (catalog.Find(type) is not { } widget)
            return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Not found", detail: $"Widget '{type}' does not exist.");

        JsonObject? values;
        try { values = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, WidgetSettingsStore.JsonOptions, ct); }
        catch (JsonException) { values = null; }
        if (values is null)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["settings"] = ["A JSON object with the settings is required."] });

        var errors = WidgetCatalog.Validate(widget.SharedSettings, values, "");
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        await store.SaveAsync(widget, values, ct);
        return Results.Ok(WidgetCatalog.WithDefaults(widget.SharedSettings, values));
    }
}
