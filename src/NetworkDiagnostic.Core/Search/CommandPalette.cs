namespace NetworkDiagnostic.Core.Search;

/// <summary>What a command-palette action does when executed. The GUI shell
/// maps each kind to the real service/command; this model never executes
/// anything itself.</summary>
public enum PaletteActionKind
{
    /// <summary>Navigate to the page with <see cref="PaletteAction.NavIndex"/>.</summary>
    Navigate,
    /// <summary>Flip the UI theme Dark ↔ Light (ThemeService.ToggleTheme).</summary>
    ToggleTheme,
    /// <summary>Flip the GUI language en ↔ fa (LocalizationService.Apply + persist).</summary>
    SwitchLanguage,
    /// <summary>Start monitoring (MonitoringViewModel.StartCommand).</summary>
    StartMonitoring,
    /// <summary>Stop monitoring (MonitoringViewModel.StopCommand).</summary>
    StopMonitoring,
    /// <summary>Open a tool on the Tools page; <see cref="PaletteAction.Payload"/>
    /// carries the tool name.</summary>
    OpenTool
}

/// <summary>Category shown next to a palette row.</summary>
public enum PaletteCategory { Navigation, Commands, Tools }

/// <summary>
/// One command-palette action (v2.7.0, Phase 2 §2.4). Pure data: a stable
/// <see cref="Id"/>, the <see cref="TitleKey"/> localization key and its
/// English fallback (the shell resolves the display title through the active
/// string dictionary, exactly like the nav items), a category, and the
/// execution payload (nav index / tool name). Construction and filtering
/// live in <see cref="CommandPalette"/> so both are unit-testable without WPF.
/// </summary>
public sealed record PaletteAction(
    string Id, PaletteActionKind Kind, PaletteCategory Category,
    string TitleKey, string FallbackTitle, int NavIndex = -1, string? Payload = null);

/// <summary>One navigation page as the palette needs it: nav index plus the
/// localization key / fallback the shell already uses for its sidebar label.</summary>
public sealed record PalettePage(int Index, string TitleKey, string FallbackTitle);

/// <summary>
/// Command-palette model (v2.7.0, Phase 2 §2.4): builds the action list —
/// navigation to every page plus the shell commands that really exist
/// (theme toggle, language switch, monitoring start/stop) — and filters it
/// as the user types. Matching is ranked: exact-prefix hits first, then
/// substring hits, then subsequence ("fuzzy") hits; ties keep list order.
/// An empty query returns the full list in build order. No I/O, no WPF.
/// </summary>
public static class CommandPalette
{
    /// <summary>Builds the full action list: one Navigate action per page
    /// (in the order given), then the fixed command actions.</summary>
    public static IReadOnlyList<PaletteAction> BuildActions(IReadOnlyList<PalettePage> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var actions = new List<PaletteAction>();
        foreach (var page in pages)
            actions.Add(new PaletteAction(
                "nav:" + page.Index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                PaletteActionKind.Navigate, PaletteCategory.Navigation,
                page.TitleKey, page.FallbackTitle, page.Index));
        actions.Add(new PaletteAction("cmd:toggle-theme", PaletteActionKind.ToggleTheme,
            PaletteCategory.Commands, "Str.Palette.ToggleTheme", "Toggle theme (dark / light)"));
        actions.Add(new PaletteAction("cmd:switch-language", PaletteActionKind.SwitchLanguage,
            PaletteCategory.Commands, "Str.Palette.SwitchLanguage", "Switch language (English / Persian)"));
        actions.Add(new PaletteAction("cmd:start-monitoring", PaletteActionKind.StartMonitoring,
            PaletteCategory.Commands, "Str.Palette.StartMonitoring", "Start monitoring"));
        actions.Add(new PaletteAction("cmd:stop-monitoring", PaletteActionKind.StopMonitoring,
            PaletteCategory.Commands, "Str.Palette.StopMonitoring", "Stop monitoring"));
        return actions;
    }

    /// <summary>Builds one OpenTool action for a Tools-page tool.</summary>
    public static PaletteAction ForTool(string toolName, int toolsNavIndex) => new(
        "tool:" + toolName, PaletteActionKind.OpenTool, PaletteCategory.Tools,
        "", toolName, toolsNavIndex, toolName);

    /// <summary>
    /// Filters (action, resolvedTitle) pairs by <paramref name="query"/> and
    /// returns the matches best-first. The shell resolves titles from the
    /// active dictionary before calling, so filtering always runs against
    /// what the user actually sees.
    /// </summary>
    public static IReadOnlyList<T> Filter<T>(IReadOnlyList<T> items, Func<T, string> titleOf, string? query)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(titleOf);
        var q = query?.Trim();
        if (string.IsNullOrEmpty(q)) return items;
        var scored = new List<(T Item, int Rank, int Position)>();
        for (var i = 0; i < items.Count; i++)
        {
            var title = titleOf(items[i]) ?? string.Empty;
            var rank = RankMatch(title, q);
            if (rank >= 0) scored.Add((items[i], rank, i));
        }
        return [.. scored.OrderBy(s => s.Rank).ThenBy(s => s.Position).Select(s => s.Item)];
    }

    /// <summary>0 = title starts with the query, 1 = title contains it,
    /// 2 = query is a subsequence of the title, -1 = no match.
    /// All comparisons are case-insensitive.</summary>
    public static int RankMatch(string title, string query)
    {
        if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(query)) return -1;
        if (title.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 0;
        if (title.Contains(query, StringComparison.OrdinalIgnoreCase)) return 1;
        return IsSubsequence(query, title) ? 2 : -1;
    }

    private static bool IsSubsequence(string query, string title)
    {
        var qi = 0;
        foreach (var c in title)
        {
            if (qi < query.Length && char.ToUpperInvariant(c) == char.ToUpperInvariant(query[qi])) qi++;
        }
        return qi == query.Length;
    }
}
