namespace NetworkDiagnostic.Core.Utils;

/// <summary>
/// Dashboard widget ordering (v2.1.0). Pure helper: reorders items by a
/// saved key list — items whose key appears in the saved order come first,
/// in that order; everything else keeps its original relative order after
/// them. Unknown saved keys are ignored, so a stale settings list can never
/// drop or duplicate a widget.
/// </summary>
public static class WidgetOrder
{
    public static IReadOnlyList<T> Apply<T>(IReadOnlyList<T> items, Func<T, string> key,
        IReadOnlyList<string>? savedOrder)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(key);
        if (savedOrder is null || savedOrder.Count == 0) return items;
        var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < savedOrder.Count; i++)
            if (!string.IsNullOrWhiteSpace(savedOrder[i]))
                rank.TryAdd(savedOrder[i].Trim(), i);
        if (rank.Count == 0) return items;
        return items
            .Select((item, index) => (item, index, rank: rank.TryGetValue(key(item) ?? string.Empty, out var r) ? r : int.MaxValue))
            .OrderBy(x => x.rank)
            .ThenBy(x => x.index)
            .Select(x => x.item)
            .ToList();
    }
}
