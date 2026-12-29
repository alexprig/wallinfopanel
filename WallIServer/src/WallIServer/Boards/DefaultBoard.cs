using WallIServer.Imaging;
using WallIServer.Storage;

namespace WallIServer.Boards;

/// <summary>
/// The board of a new device: one picture on the whole panel, so that it doesn't look broken before
/// someone makes a board. The picture is an ordinary one in the library, stored once for all devices.
/// </summary>
public sealed class DefaultBoard(PictureStore pictures)
{
    private const string Resource = "default-board.png";
    private const string PictureName = "Sample dashboard.png";

    /// <summary>Caller holds <see cref="PictureStore.LockReferencesAsync"/> until the board is saved.</summary>
    public async Task<Board> CreateAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        await using var resource = typeof(DefaultBoard).Assembly.GetManifestResourceStream(Resource)
            ?? throw new InvalidOperationException($"The resource {Resource} is missing.");
        using var png = new MemoryStream();
        await resource.CopyToAsync(png, ct);

        var picture = await pictures.AddAsync(png.ToArray(), PictureName, now, ct);
        return new Board
        {
            Components = [new ImageComponent { W = Gray2.Width, H = Gray2.Height, PictureId = picture.Id, Dither = false }],
        };
    }
}
