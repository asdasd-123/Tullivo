namespace Tullivo.Prototype;

internal static class ReviewSequence
{
    // A filter changes traversal, so prefetch must use that same traversal order.
    public static IEnumerable<int> Neighbors(int center, int direction, int count, IReadOnlySet<int>? filter = null)
    {
        if (filter is null) return Enumerable.Range(1, count).Select(d => center + d * direction);
        var candidates = filter.Where(i => direction > 0 ? i > center : i < center);
        return (direction > 0 ? candidates.Order() : candidates.OrderDescending()).Take(count);
    }
}
