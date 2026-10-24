namespace Tidy.Core.SpaceMap;

public readonly record struct TileRect(double X, double Y, double Width, double Height)
{
    public double Area => Width * Height;
}

/// <summary>
/// Squarified treemap layout (Bruls, Huizing and van Wijk): lays tiles out in rows along the
/// shorter side, adding to a row while that keeps its tiles closer to square. Areas are
/// proportional to the sizes, and the largest tile lands in the top left.
/// </summary>
public static class TreemapLayout
{
    /// <summary>Rectangles for <paramref name="sizes"/>, which must be sorted largest first. Zero sizes get empty rectangles.</summary>
    public static TileRect[] Squarify(IReadOnlyList<long> sizes, TileRect bounds)
    {
        var tiles = new TileRect[sizes.Count];
        double total = 0;
        foreach (var size in sizes) total += Math.Max(0, size);
        if (total <= 0 || bounds.Width <= 0 || bounds.Height <= 0) return tiles;

        var scale = bounds.Area / total;
        var free = bounds;
        var start = 0;
        while (start < sizes.Count && sizes[start] > 0)
        {
            var side = Math.Min(free.Width, free.Height);
            var end = start;
            double rowArea = 0;
            var worst = double.MaxValue;
            // Grow the row while its worst aspect ratio improves.
            while (end < sizes.Count && sizes[end] > 0)
            {
                var area = sizes[end] * scale;
                var candidate = Worst(start, end, rowArea + area, side, sizes, scale);
                if (end > start && candidate > worst) break;
                worst = candidate;
                rowArea += area;
                end++;
            }
            free = Place(tiles, start, end, rowArea, free, sizes, scale);
            start = end;
        }
        return tiles;
    }

    /// <summary>The worst aspect ratio of tiles <paramref name="start"/>..<paramref name="last"/> laid in one row of <paramref name="rowArea"/>.</summary>
    private static double Worst(int start, int last, double rowArea, double side, IReadOnlyList<long> sizes, double scale)
    {
        // Sizes are sorted, so the extremes are the first and the last tile.
        var largest = sizes[start] * scale;
        var smallest = sizes[last] * scale;
        var sideSquared = side * side;
        var rowSquared = rowArea * rowArea;
        return Math.Max(sideSquared * largest / rowSquared, rowSquared / (sideSquared * smallest));
    }

    private static TileRect Place(TileRect[] tiles, int start, int end, double rowArea, TileRect free, IReadOnlyList<long> sizes, double scale)
    {
        if (free.Width >= free.Height)
        {
            // A column down the left edge.
            var width = free.Height > 0 ? rowArea / free.Height : 0;
            var y = free.Y;
            for (var i = start; i < end; i++)
            {
                var height = width > 0 ? sizes[i] * scale / width : 0;
                tiles[i] = new TileRect(free.X, y, width, height);
                y += height;
            }
            return new TileRect(free.X + width, free.Y, Math.Max(0, free.Width - width), free.Height);
        }
        else
        {
            // A row across the top.
            var height = free.Width > 0 ? rowArea / free.Width : 0;
            var x = free.X;
            for (var i = start; i < end; i++)
            {
                var width = height > 0 ? sizes[i] * scale / height : 0;
                tiles[i] = new TileRect(x, free.Y, width, height);
                x += width;
            }
            return new TileRect(free.X, free.Y + height, free.Width, Math.Max(0, free.Height - height));
        }
    }
}
