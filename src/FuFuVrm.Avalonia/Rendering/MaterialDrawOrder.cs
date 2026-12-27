using System.Numerics;

namespace FuFuVrm.Avalonia;

/// <summary>
/// Back-to-front ordering for the alpha-blended material bucket. The GPU renderer previously drew
/// blend primitives in upload order, so overlapping transparent surfaces (hair, skirts, veils) could
/// composite in the wrong order. Sorting by primitive centroid distance fixes the common case; ties
/// keep the original upload order so results are deterministic across frames.
/// </summary>
public static class MaterialDrawOrder
{
    public static int[] SortBackToFront(ReadOnlySpan<Vector3> worldCenters, Vector3 cameraPosition)
    {
        var order = new int[worldCenters.Length];
        SortBackToFront(worldCenters, cameraPosition, order);
        return order;
    }

    /// <summary>
    /// Writes a permutation of <c>0..worldCenters.Length-1</c> into <paramref name="order"/> sorted by
    /// descending squared distance to <paramref name="cameraPosition"/> (farthest first, stable ties).
    /// </summary>
    public static void SortBackToFront(ReadOnlySpan<Vector3> worldCenters, Vector3 cameraPosition, Span<int> order)
    {
        var count = worldCenters.Length;
        if (order.Length < count)
            throw new ArgumentException("Order buffer is smaller than the center list.", nameof(order));

        for (var i = 0; i < count; i++) order[i] = i;

        // Insertion sort: stable, allocation-free, and blend buckets are small (a handful of primitives).
        for (var i = 1; i < count; i++)
        {
            var current = order[i];
            var currentDistance = Vector3.DistanceSquared(worldCenters[current], cameraPosition);
            var j = i - 1;
            while (j >= 0)
            {
                var candidate = order[j];
                var candidateDistance = Vector3.DistanceSquared(worldCenters[candidate], cameraPosition);
                if (candidateDistance >= currentDistance) break;
                order[j + 1] = candidate;
                j--;
            }
            order[j + 1] = current;
        }
    }
}
