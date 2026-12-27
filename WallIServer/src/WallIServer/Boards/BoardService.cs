using WallIServer.Storage;

namespace WallIServer.Boards;

/// <summary>A drawn board. <c>NextChange</c>: when a shown parameter next needs a wake-up, if any.</summary>
public sealed record RenderedBoard(byte[] Body, DateTimeOffset? NextChange);

/// <summary>Collects what a board needs (pictures, parameters) and draws it.</summary>
public sealed class BoardService(PictureStore pictures, ParameterCatalog parameters, TimeProvider time)
{
    public async Task<RenderedBoard> RenderAsync(DeviceRecord device, Board board, CancellationToken ct = default)
    {
        var values = parameters.Get(time.GetUtcNow(), device.ResolveTimeZone());
        var files = new Dictionary<string, byte[]>();
        foreach (var id in board.Components.OfType<ImageComponent>().Select(c => c.PictureId).Distinct())
            if (await pictures.ReadAsync(id, ct) is { } file) files[id] = file;
        return new RenderedBoard(BoardRenderer.Render(board, values, files), Placeholders.NextChange(board, values));
    }
}
