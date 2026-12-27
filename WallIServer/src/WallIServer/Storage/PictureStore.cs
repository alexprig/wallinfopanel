using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using WallIServer.Imaging;

namespace WallIServer.Storage;

/// <summary>One picture in the library.</summary>
public sealed record PictureInfo(string Id, string Name, int Width, int Height, DateTimeOffset CreatedAt);

/// <summary>
/// Pictures shared by all devices: <c>pictures/{id}.png</c> and <c>pictures/{id}.json</c>.
/// The id is a hash of the content, so uploading the same picture twice stores it once.
/// </summary>
public sealed partial class PictureStore
{
    [GeneratedRegex("^[0-9a-f]{16}$")]
    private static partial Regex IdRegex();

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly SemaphoreSlim _referenceLock = new(1, 1);
    private readonly string _root;

    public PictureStore(DeviceStore devices)
    {
        _root = Path.Combine(devices.DataRoot, "pictures");
        Directory.CreateDirectory(_root);
    }

    public static bool IsValidId(string? id) => id is not null && IdRegex().IsMatch(id);

    /// <summary>
    /// Held while a board is saved and while a picture is deleted, so a picture can't disappear between
    /// the check and the save. Always take it before a device lock.
    /// </summary>
    public async Task<IDisposable> LockReferencesAsync(CancellationToken ct = default)
    {
        await _referenceLock.WaitAsync(ct);
        return new Releaser(_referenceLock);
    }

    public bool Exists(string id) => IsValidId(id) && File.Exists(ImagePath(id)) && File.Exists(InfoPath(id));

    /// <summary>All pictures, newest first.</summary>
    public async Task<IReadOnlyList<PictureInfo>> ListAsync(CancellationToken ct = default)
    {
        var result = new List<PictureInfo>();
        if (!Directory.Exists(_root)) return result;
        foreach (var path in Directory.EnumerateFiles(_root, "*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(path);
            if (Exists(id) && await ReadInfoAsync(id, ct) is { } info) result.Add(info);
        }
        return [.. result.OrderByDescending(p => p.CreatedAt).ThenBy(p => p.Id, StringComparer.Ordinal)];
    }

    /// <summary>The PNG, or null when the picture doesn't exist or can't be read.</summary>
    public async Task<byte[]?> ReadAsync(string id, CancellationToken ct = default)
    {
        if (!IsValidId(id)) return null;
        try { return await File.ReadAllBytesAsync(ImagePath(id), ct); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Decodes, shrinks and stores an uploaded file.</summary>
    /// <exception cref="ImageDecodeException">The file isn't a supported image.</exception>
    public async Task<PictureInfo> AddAsync(byte[] encoded, string? name, DateTimeOffset now, CancellationToken ct = default)
    {
        var (png, width, height) = ImageComposer.Normalize(encoded);
        var id = Convert.ToHexStringLower(SHA256.HashData(png).AsSpan(0, 8));
        if (Exists(id) && await ReadInfoAsync(id, ct) is { } existing) return existing;

        name = Path.GetFileName(name ?? "").Trim();
        if (name.Length == 0) name = "picture";
        if (name.Length > 100) name = name[..100];
        var info = new PictureInfo(id, name, width, height, now);
        await AtomicFile.WriteAllBytesAsync(ImagePath(id), png, ct);
        await AtomicFile.WriteAllBytesAsync(InfoPath(id), JsonSerializer.SerializeToUtf8Bytes(info, JsonOptions), ct);
        return info;
    }

    /// <summary>Caller holds <see cref="LockReferencesAsync"/> and has checked that no board uses it.</summary>
    public void Delete(string id)
    {
        File.Delete(InfoPath(id));
        File.Delete(ImagePath(id));
    }

    private async Task<PictureInfo?> ReadInfoAsync(string id, CancellationToken ct)
    {
        try { return JsonSerializer.Deserialize<PictureInfo>(await File.ReadAllBytesAsync(InfoPath(id), ct), JsonOptions); }
        catch (FileNotFoundException) { return null; } // deleted meanwhile
    }

    private string ImagePath(string id) => Path.Combine(_root, id + ".png");
    private string InfoPath(string id) => Path.Combine(_root, id + ".json");
}
