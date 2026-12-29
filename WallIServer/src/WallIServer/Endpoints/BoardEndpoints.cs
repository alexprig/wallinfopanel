using System.Text.Json;
using WallIServer.Boards;
using WallIServer.Imaging;
using WallIServer.Security;
using WallIServer.Storage;
using WallIServer.Widgets;

namespace WallIServer.Endpoints;

/// <summary>Boards, the picture library and parameters (protocol.md §5), guarded by <c>X-Api-Key</c>.</summary>
public static class BoardEndpoints
{
    public const long MaxUploadBytes = 20 * 1024 * 1024;

    public sealed record ParameterResponse(string Name, ParameterType Type, string Value, string DefaultFormat);

    public static IEndpointRouteBuilder MapBoardEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api")
            .AddEndpointFilter<AdminApiKeyFilter>()
            .WithTags("Boards")
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        g.MapGet("/devices/{id}/board", GetBoardAsync).WithName("GetBoard").WithSummary("The device's board. A new device starts with a default picture.");
        g.MapPut("/devices/{id}/board", SaveBoardAsync).WithName("SaveBoard").WithSummary("Replace the device's board.")
            .Accepts<Board>("application/json").ProducesValidationProblem();
        g.MapPost("/devices/{id}/board/preview", PreviewAsync).WithName("PreviewBoard")
            .WithSummary("Draw the board in the body as PNG without saving it.")
            .Accepts<Board>("application/json").ProducesValidationProblem();
        g.MapGet("/devices/{id}/board.png", BoardPngAsync).WithName("BoardPng").WithSummary("Draw the saved board as PNG.");

        g.MapGet("/pictures", (PictureStore pictures, CancellationToken ct) => pictures.ListAsync(ct))
            .WithName("ListPictures").WithSummary("The picture library, newest first.");
        g.MapPost("/pictures", UploadPictureAsync).WithName("UploadPicture")
            .WithSummary("Add a picture (multipart field 'file').")
            .Accepts<IFormFile>("multipart/form-data").ProducesValidationProblem();
        g.MapGet("/pictures/{id}", GetPictureAsync).WithName("GetPicture").WithSummary("The picture as PNG.");
        g.MapDelete("/pictures/{id}", DeletePictureAsync).WithName("DeletePicture")
            .WithSummary("Delete a picture that no board uses.").ProducesProblem(StatusCodes.Status409Conflict);

        g.MapGet("/parameters", ParametersAsync).WithName("ListParameters")
            .WithSummary("Parameters usable in texts. Query: device = id, for its time zone (default UTC) and its board.* values.");
        return app;
    }

    private static async Task<IResult> GetBoardAsync(string id, DeviceStore store, CancellationToken ct)
    {
        if (!DeviceStore.IsValidId(id)) return AdminEndpoints.DeviceNotFound(id);
        using (await store.AcquireAsync(id, ct))
        {
            return await store.LoadAsync(id, ct) is null
                ? AdminEndpoints.DeviceNotFound(id)
                : BoardJson(await store.LoadBoardAsync(id, ct));
        }
    }

    private static async Task<IResult> SaveBoardAsync(string id, HttpRequest request, DeviceStore store, PictureStore pictures, WidgetCatalog widgets, TimeProvider time, CancellationToken ct)
    {
        if (!DeviceStore.IsValidId(id)) return AdminEndpoints.DeviceNotFound(id);
        var (board, errors) = await ReadBoardAsync(request, ct);
        if (board is null) return Results.ValidationProblem(errors);

        using (await pictures.LockReferencesAsync(ct))
        using (await store.AcquireAsync(id, ct))
        {
            var device = await store.LoadAsync(id, ct);
            if (device is null) return AdminEndpoints.DeviceNotFound(id);
            CheckReferences(board, pictures, widgets, errors);
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            await store.SaveBoardAsync(id, board, ct);
            device.UpdatedAt = time.GetUtcNow();
            await store.SaveAsync(device, ct);
            return BoardJson(board);
        }
    }

    private static async Task<IResult> PreviewAsync(string id, HttpRequest request, DeviceStore store, PictureStore pictures, WidgetCatalog widgets, BoardService boards, CancellationToken ct)
    {
        if (!DeviceStore.IsValidId(id)) return AdminEndpoints.DeviceNotFound(id);
        var (board, errors) = await ReadBoardAsync(request, ct);
        if (board is null) return Results.ValidationProblem(errors);
        CheckReferences(board, pictures, widgets, errors);
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        DeviceRecord? device;
        using (await store.AcquireAsync(id, ct)) device = await store.LoadAsync(id, ct);
        if (device is null) return AdminEndpoints.DeviceNotFound(id);
        return await PngAsync(device, board, boards, ct);
    }

    private static async Task<IResult> BoardPngAsync(string id, DeviceStore store, BoardService boards, CancellationToken ct)
    {
        if (!DeviceStore.IsValidId(id)) return AdminEndpoints.DeviceNotFound(id);
        DeviceRecord? device;
        Board board;
        using (await store.AcquireAsync(id, ct))
        {
            device = await store.LoadAsync(id, ct);
            if (device is null) return AdminEndpoints.DeviceNotFound(id);
            board = await store.LoadBoardAsync(id, ct);
        }
        return await PngAsync(device, board, boards, ct);
    }

    private static async Task<IResult> UploadPictureAsync(HttpRequest request, PictureStore pictures, TimeProvider time, CancellationToken ct)
    {
        IFormFile? file;
        try
        {
            if (!request.HasFormContentType) return FileError("Send the picture as multipart/form-data in the field 'file'.");
            file = (await request.ReadFormAsync(ct)).Files.GetFile("file");
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or BadHttpRequestException)
        {
            return FileError($"The multipart body could not be read: {ex.Message}");
        }
        if (file is null || file.Length == 0) return FileError("The multipart field 'file' is missing or empty.");
        if (file.Length > MaxUploadBytes) return FileError($"The file is larger than {MaxUploadBytes / (1024 * 1024)} MB.");

        using var ms = new MemoryStream((int)file.Length);
        await file.CopyToAsync(ms, ct);
        try
        {
            var info = await pictures.AddAsync(ms.ToArray(), file.FileName, time.GetUtcNow(), ct);
            return Results.Created($"/api/pictures/{info.Id}", info);
        }
        catch (ImageDecodeException ex)
        {
            return FileError(ex.Message);
        }
    }

    private static async Task<IResult> GetPictureAsync(string id, PictureStore pictures, CancellationToken ct) =>
        await pictures.ReadAsync(id, ct) is { } png ? Results.File(png, "image/png") : PictureNotFound(id);

    private static async Task<IResult> DeletePictureAsync(string id, PictureStore pictures, DeviceStore store, CancellationToken ct)
    {
        using (await pictures.LockReferencesAsync(ct))
        {
            if (!pictures.Exists(id)) return PictureNotFound(id);
            var usedBy = new List<string>();
            foreach (var device in await store.ListAsync(ct))
            {
                using (await store.AcquireAsync(device.Id, ct))
                {
                    Board board;
                    try { board = await store.LoadBoardAsync(device.Id, ct); }
                    catch (InvalidDataException) { continue; } // damaged: it can't show the picture anyway
                    if (board.Components.OfType<ImageComponent>().Any(c => c.PictureId == id)) usedBy.Add(device.Id);
                }
            }
            if (usedBy.Count > 0)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Picture in use",
                    detail: $"The picture is on the board of: {string.Join(", ", usedBy)}.");
            pictures.Delete(id);
            return Results.NoContent();
        }
    }

    private static async Task<IResult> ParametersAsync(string? device, DeviceStore store, ParameterCatalog catalog, TimeProvider time, CancellationToken ct)
    {
        DeviceRecord? record = null;
        if (!string.IsNullOrEmpty(device))
        {
            if (!DeviceStore.IsValidId(device)) return AdminEndpoints.DeviceNotFound(device);
            using (await store.AcquireAsync(device, ct))
            {
                record = await store.LoadAsync(device, ct);
                if (record is null) return AdminEndpoints.DeviceNotFound(device);
            }
        }
        return Results.Ok(catalog.Get(time.GetUtcNow(), record?.ResolveTimeZone() ?? TimeZoneInfo.Utc, record).Values
            .Select(p => new ParameterResponse(p.Name, p.Type, p.Format(null), p.DefaultFormat)));
    }

    /// <summary>Reads and validates the body. The board is null only when the JSON itself is unusable.</summary>
    private static async Task<(Board?, Dictionary<string, string[]>)> ReadBoardAsync(HttpRequest request, CancellationToken ct)
    {
        try
        {
            var board = await JsonSerializer.DeserializeAsync<Board>(request.Body, Board.JsonOptions, ct);
            return board is null
                ? (null, new() { ["board"] = ["A JSON board is required."] })
                : (board, BoardValidator.Validate(board));
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) // NotSupported: "type" is missing
        {
            var path = (ex as JsonException)?.Path;
            var key = string.IsNullOrEmpty(path) || path == "$" ? "board" : path.TrimStart('$', '.');
            return (null, new() { [key] = ["This is not a valid board value. Every component needs a type: text, image or widget."] });
        }
    }

    /// <summary>
    /// Checks what only new boards must meet, so that saved ones still load: the characters in texts, and
    /// that the pictures, widgets and their settings exist.
    /// </summary>
    private static void CheckReferences(Board board, PictureStore pictures, WidgetCatalog widgets, Dictionary<string, string[]> errors)
    {
        if (errors.Count > 0) return;
        for (int i = 0; i < board.Components.Count; i++)
            switch (board.Components[i])
            {
                case TextComponent text when InputRules.HasControlCharactersInText(text.Text):
                    errors[$"components[{i}].text"] = ["text must not contain control characters except line breaks and tabs."];
                    break;
                case ImageComponent image when !PictureStore.IsValidId(image.PictureId):
                    errors[$"components[{i}].pictureId"] = ["pictureId must be 16 lower-case hex digits."];
                    break;
                case ImageComponent image when !pictures.Exists(image.PictureId):
                    errors[$"components[{i}].pictureId"] = [$"Picture '{image.PictureId}' does not exist."];
                    break;
                case WidgetComponent c when !InputRules.IsSlug(c.Widget):
                    errors[$"components[{i}].widget"] = ["widget must be 1 to 32 lower-case letters, digits or hyphens."];
                    break;
                case WidgetComponent c when widgets.Find(c.Widget) is { } widget:
                    foreach (var error in WidgetCatalog.Validate(widget.OwnSettings, c.Settings, $"components[{i}].settings"))
                        errors.Add(error.Key, error.Value);
                    break;
                case WidgetComponent c:
                    errors[$"components[{i}].widget"] = [$"Widget '{c.Widget}' does not exist."];
                    break;
            }
    }

    private static async Task<IResult> PngAsync(DeviceRecord device, Board board, BoardService boards, CancellationToken ct) =>
        Results.File(PngPreview.Render((await boards.RenderAsync(device, board, mayWait: true, ct)).Body), "image/png");

    private static IResult BoardJson(Board board) => Results.Json(board, Board.JsonOptions);

    private static IResult FileError(string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = [message] });

    private static IResult PictureNotFound(string id) =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Not found", detail: $"Picture '{id}' does not exist.");
}
