namespace NetworkDiagnostic.Core.Search;

/// <summary>Kind of a global-search hit; drives grouping and navigation.</summary>
public enum GlobalSearchResultKind { Target, LanDevice, HistoryEvent }

/// <summary>One searchable item, flattened from its source record by the caller.</summary>
public sealed record GlobalSearchItem(
    GlobalSearchResultKind Kind, string Title, string Detail, int NavIndex);

/// <summary>One global-search hit.</summary>
public sealed record GlobalSearchResult(
    GlobalSearchResultKind Kind, string Title, string Detail, int NavIndex);

/// <summary>
/// Pure global search (v2.6.0, Phase 3 item 7): case-insensitive substring
/// matching over pre-flattened items (monitor targets, LAN devices, history
/// events). No I/O and no storage — the GUI layer supplies items from the
/// existing settings / session store, so this stays unit-testable.
/// Results keep source order within each kind and are grouped by kind in
/// Target → LanDevice → HistoryEvent order.
/// </summary>
public static class GlobalSearch
{
    public const int DefaultLimit = 50;

    public static IReadOnlyList<GlobalSearchResult> Search(
        string? query, IEnumerable<GlobalSearchItem> items, int limit = DefaultLimit)
    {
        ArgumentNullException.ThrowIfNull(items);
        var q = query?.Trim();
        if (string.IsNullOrEmpty(q)) return [];
        var cap = Math.Clamp(limit, 1, 500);
        var hits = new List<GlobalSearchResult>();
        foreach (var kind in Enum.GetValues<GlobalSearchResultKind>())
        {
            foreach (var item in items)
            {
                if (item.Kind != kind) continue;
                if (!Matches(item.Title, q) && !Matches(item.Detail, q)) continue;
                hits.Add(new GlobalSearchResult(item.Kind, item.Title, item.Detail, item.NavIndex));
                if (hits.Count >= cap) return hits;
            }
        }
        return hits;
    }

    private static bool Matches(string? text, string query) =>
        !string.IsNullOrEmpty(text) && text.Contains(query, StringComparison.OrdinalIgnoreCase);
}
