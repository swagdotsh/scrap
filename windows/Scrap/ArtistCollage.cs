namespace Scrap;

/// How a collaboration's artist photo is laid out: each credited artist's photo, in credit order, in
/// ceil(sqrt(count)) columns. Earlier columns get fewer photos, so the lead artists get the biggest tiles.
public static class ArtistCollage
{
    public const int MaxArtists = 9;

    public static List<List<T>> Columns<T>(IReadOnlyList<T> items)
    {
        var count = Math.Min(items.Count, MaxArtists);
        var result = new List<List<T>>();
        if (count == 0) return result;
        var columns = (int)Math.Ceiling(Math.Sqrt(count));
        var start = 0;
        for (var column = 0; column < columns; column++)
        {
            var length = (count - start) / (columns - column);
            result.Add(items.Skip(start).Take(length).ToList());
            start += length;
        }
        return result;
    }

    /// The thin gap between tiles, which scales with the image.
    public static int Gap(int size) => Math.Max(1, size / 128);

    /// Splits `total` pixels into `parts` lengths separated by `gap`, giving the remainder to the last ones.
    public static int[] Lengths(int total, int parts, int gap)
    {
        var available = total - gap * (parts - 1);
        return Enumerable.Range(0, parts).Select(i => available / parts + (i >= parts - available % parts ? 1 : 0)).ToArray();
    }
}
