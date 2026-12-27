using System.Numerics;

namespace FuFuVrm.Avalonia;

/// <summary>
/// Alpha-blended primitives draw in ascending render queue, then far to near within a queue.
/// Equal distances keep upload order. This does not reorder triangles inside a primitive.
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
    public static void SortBackToFront(ReadOnlySpan<Vector3> worldCenters, Vector3 cameraPosition, Span<int> order) =>
        SortBackToFront(worldCenters, cameraPosition, order, default);

    public static void SortBackToFront(ReadOnlySpan<Vector3> worldCenters, Vector3 cameraPosition,
        Span<int> order, ReadOnlySpan<int> renderQueues)
    {
        var count = worldCenters.Length;
        if (!renderQueues.IsEmpty && renderQueues.Length != count)
            throw new ArgumentException("Supply one queue per center or an empty span.", nameof(renderQueues));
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
                var queueOrder = renderQueues.IsEmpty ? 0 : renderQueues[candidate].CompareTo(renderQueues[current]);
                if (queueOrder < 0 || (queueOrder == 0 && Vector3.DistanceSquared(worldCenters[candidate], cameraPosition) >= currentDistance))
                    break;
                order[j + 1] = candidate;
                j--;
            }
            order[j + 1] = current;
        }
    }
}
