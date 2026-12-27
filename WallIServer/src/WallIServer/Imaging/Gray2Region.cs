using System.Globalization;
using System.Text.Json.Serialization;

namespace WallIServer.Imaging;

/// <summary>
/// A rectangle on the 8-pixel grid (protocol.md §1.1): x % 8 == 0, w % 8 == 0, w ≥ 8, h ≥ 1,
/// x + w ≤ 792, y + h ≤ 272.
/// </summary>
public readonly record struct Gray2Region(int X, int Y, int W, int H)
{
    /// <summary>Bytes this region adds to a response body: 2 · h · w/8.</summary>
    public int BodyLength => 2 * H * (W / 8);

    [JsonIgnore]
    public bool IsValid =>
        X >= 0 && Y >= 0 && X % 8 == 0 && W % 8 == 0 && W >= 8 && H >= 1 &&
        X + W <= Gray2.Width && Y + H <= Gray2.Height;

    [JsonIgnore]
    public bool IsFullImage => X == 0 && Y == 0 && W == Gray2.Width && H == Gray2.Height;

    /// <summary>One entry of <c>X-Regions</c>: "x,y,w,h".</summary>
    public string ToHeaderValue() => string.Create(CultureInfo.InvariantCulture, $"{X},{Y},{W},{H}");

    public override string ToString() => ToHeaderValue();
}

/// <summary>Diff / extract / apply helpers working on packed gray2 bodies.</summary>
public static class Gray2Regions
{
    /// <summary>Most regions in one response (protocol.md §2.2).</summary>
    public const int MaxRegions = 8;

    private const int CellRows = 8;
    private const int CellColumns = Gray2.BytesPerRow;
    private const int CellLines = Gray2.Height / CellRows;

    /// <summary>
    /// Up to <see cref="MaxRegions"/> rectangles covering every pixel that differs, on the 8-pixel grid.
    /// They never overlap and are ordered by x, then y. Empty when the bodies are identical.
    /// </summary>
    public static IReadOnlyList<Gray2Region> Diff(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        CheckBody(a, nameof(a));
        CheckBody(b, nameof(b));

        // First and last changed row of each 8 × 8 pixel cell; Last < First means unchanged.
        var first = new int[CellColumns * CellLines];
        var last = new int[CellColumns * CellLines];
        Array.Fill(first, int.MaxValue);
        Array.Fill(last, -1);
        for (int i = 0; i < Gray2.PlaneSize; i++)
        {
            if (a[i] == b[i] && a[Gray2.PlaneSize + i] == b[Gray2.PlaneSize + i]) continue;
            int row = i / Gray2.BytesPerRow, cell = row / CellRows * CellColumns + i % Gray2.BytesPerRow;
            first[cell] = Math.Min(first[cell], row);
            last[cell] = row;
        }

        // Group cells that touch or have at most one unchanged cell between them (letters of a word).
        var regions = new List<Gray2Region>();
        var seen = new bool[first.Length];
        var queue = new Queue<int>();
        for (int start = 0; start < first.Length; start++)
        {
            if (last[start] < 0 || seen[start]) continue;
            Gray2Region? box = null;
            seen[start] = true;
            queue.Enqueue(start);
            while (queue.TryDequeue(out int cell))
            {
                int column = cell % CellColumns, line = cell / CellColumns;
                var own = new Gray2Region(column * 8, first[cell], 8, last[cell] - first[cell] + 1);
                box = box is { } current ? Union(current, own) : own;
                for (int l = Math.Max(0, line - 2); l <= Math.Min(CellLines - 1, line + 2); l++)
                {
                    for (int c = Math.Max(0, column - 2); c <= Math.Min(CellColumns - 1, column + 2); c++)
                    {
                        int next = l * CellColumns + c;
                        if (last[next] < 0 || seen[next]) continue;
                        seen[next] = true;
                        queue.Enqueue(next);
                    }
                }
            }
            regions.Add(box!.Value);
        }

        MergeOverlapping(regions);
        while (regions.Count > MaxRegions)
        {
            MergeCheapestPair(regions);
            MergeOverlapping(regions);
        }
        regions.Sort((p, q) => p.X != q.X ? p.X.CompareTo(q.X) : p.Y.CompareTo(q.Y));
        return regions;
    }

    /// <summary>
    /// True when something differs and every differing pixel is black or white in both bodies. Only then can
    /// the panel use its fast refresh, which doesn't know grey.
    /// </summary>
    public static bool IsFastEligible(ReadOnlySpan<byte> before, ReadOnlySpan<byte> after)
    {
        CheckBody(before, nameof(before));
        CheckBody(after, nameof(after));
        bool any = false;
        for (int i = 0; i < Gray2.PlaneSize; i++)
        {
            int b0 = before[i], b1 = before[Gray2.PlaneSize + i], a0 = after[i], a1 = after[Gray2.PlaneSize + i];
            int changed = (b0 ^ a0) | (b1 ^ a1);
            if (changed == 0) continue;
            int grey = (b0 ^ b1) | (a0 ^ a1); // black and white have equal bits in both planes
            if ((changed & grey) != 0) return false;
            any = true;
        }
        return any;
    }

    /// <summary>
    /// Response body (protocol.md §1.1): plane 0, then plane 1; in each, the rows from top to bottom;
    /// in each row, the bytes of every region that covers it, in list order (left to right).
    /// </summary>
    public static byte[] Extract(ReadOnlySpan<byte> body, IReadOnlyList<Gray2Region> regions)
    {
        CheckBody(body, nameof(body));
        var result = new byte[TotalLength(regions)];
        int at = 0;
        foreach (var (offset, length) in Slices(regions))
        {
            body.Slice(offset, length).CopyTo(result.AsSpan(at, length));
            at += length;
        }
        return result;
    }

    /// <summary>Writes a response body into a full body: what the panel does with it.</summary>
    public static void Apply(Span<byte> body, IReadOnlyList<Gray2Region> regions, ReadOnlySpan<byte> regionBody)
    {
        CheckBody(body, nameof(body));
        if (regionBody.Length != TotalLength(regions))
            throw new ArgumentException($"Region body must be {TotalLength(regions)} bytes, got {regionBody.Length}.", nameof(regionBody));
        int at = 0;
        foreach (var (offset, length) in Slices(regions))
        {
            regionBody.Slice(at, length).CopyTo(body.Slice(offset, length));
            at += length;
        }
    }

    public static int TotalLength(IReadOnlyList<Gray2Region> regions) => regions.Sum(r => r.BodyLength);

    /// <summary>Header value for <c>X-Regions</c>: "x,y,w,h;x,y,w,h".</summary>
    public static string ToHeaderValue(IReadOnlyList<Gray2Region> regions) => string.Join(';', regions);

    /// <summary>The pieces of a full body in the order of a response body.</summary>
    private static IEnumerable<(int Offset, int Length)> Slices(IReadOnlyList<Gray2Region> regions)
    {
        foreach (var region in regions)
            if (!region.IsValid) throw new ArgumentException($"Invalid region {region}.", nameof(regions));
        for (int plane = 0; plane < 2; plane++)
            for (int row = 0; row < Gray2.Height; row++)
                foreach (var r in regions)
                    if (row >= r.Y && row < r.Y + r.H)
                        yield return (plane * Gray2.PlaneSize + row * Gray2.BytesPerRow + r.X / 8, r.W / 8);
    }

    private static Gray2Region Union(Gray2Region a, Gray2Region b)
    {
        int x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
        return new Gray2Region(x, y, Math.Max(a.X + a.W, b.X + b.W) - x, Math.Max(a.Y + a.H, b.Y + b.H) - y);
    }

    private static bool Overlap(Gray2Region a, Gray2Region b) =>
        a.X < b.X + b.W && b.X < a.X + a.W && a.Y < b.Y + b.H && b.Y < a.Y + a.H;

    private static void MergeOverlapping(List<Gray2Region> regions)
    {
        for (int i = 0; i < regions.Count; i++)
        {
            for (int j = i + 1; j < regions.Count; j++)
            {
                if (!Overlap(regions[i], regions[j])) continue;
                regions[i] = Union(regions[i], regions[j]);
                regions.RemoveAt(j);
                i = -1; // the larger box may overlap earlier ones: start again
                break;
            }
        }
    }

    private static void MergeCheapestPair(List<Gray2Region> regions)
    {
        int bestI = 0, bestJ = 1, bestCost = int.MaxValue;
        for (int i = 0; i < regions.Count; i++)
        {
            for (int j = i + 1; j < regions.Count; j++)
            {
                int cost = Union(regions[i], regions[j]).BodyLength - regions[i].BodyLength - regions[j].BodyLength;
                if (cost < bestCost) (bestI, bestJ, bestCost) = (i, j, cost);
            }
        }
        regions[bestI] = Union(regions[bestI], regions[bestJ]);
        regions.RemoveAt(bestJ);
    }

    private static void CheckBody(ReadOnlySpan<byte> body, string name)
    {
        if (body.Length != Gray2.BodySize)
            throw new ArgumentException($"Expected {Gray2.BodySize} bytes, got {body.Length}.", name);
    }
}
