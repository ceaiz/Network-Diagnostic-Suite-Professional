using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Search;
using NetworkDiagnostic.Core.Services;
using Xunit;

namespace UnitTests;

/// <summary>v2.7.0 (Phase 2, Chunk E2): the pure models behind the Ctrl+K
/// command palette (§2.4), the named settings profiles (§2.5) and the
/// history-retention cutoff (§2.8). The WPF shell only resolves titles and
/// executes — everything decided here is decided without WPF.</summary>
public sealed class CommandPaletteTests
{
    private static readonly PalettePage[] Pages =
    [
        new(0, "Str.Nav.Dashboard", "Dashboard"),
        new(7, "Str.Nav.Settings", "Settings"),
        new(11, "Str.Nav.SystemStatus", "System Status")
    ];

    [Fact]
    public void BuildActions_NavigatesEveryPage_ThenTheRealCommands()
    {
        var actions = CommandPalette.BuildActions(Pages);
        Assert.Equal(3 + 4, actions.Count);
        Assert.Equal([0, 7, 11], actions.Take(3).Select(a => a.NavIndex));
        Assert.All(actions.Take(3), a => Assert.Equal(PaletteActionKind.Navigate, a.Kind));
        Assert.Equal(
            [PaletteActionKind.ToggleTheme, PaletteActionKind.SwitchLanguage,
             PaletteActionKind.StartMonitoring, PaletteActionKind.StopMonitoring],
            actions.Skip(3).Select(a => a.Kind));
        // Ids are stable and unique — the shell keys execution off the kind,
        // tests/users key off the id.
        Assert.Equal(actions.Count, actions.Select(a => a.Id).Distinct().Count());
    }

    [Fact]
    public void Filter_EmptyQuery_ReturnsEverythingInOrder()
    {
        var actions = CommandPalette.BuildActions(Pages);
        var titles = actions.ToDictionary(a => a, a => a.FallbackTitle);
        var result = CommandPalette.Filter(actions, a => titles[a], "  ");
        Assert.Equal(actions, result);
    }

    [Fact]
    public void Filter_RanksPrefixThenSubstringThenSubsequence()
    {
        var items = new[] { "Stop monitoring", "Monitoring tools", "Start monitoring", "Dashboard" };
        var result = CommandPalette.Filter(items, s => s, "mon");
        // "Monitoring tools" is a prefix hit; the two "... monitoring"
        // titles are substring hits in original order; "Dashboard" is out.
        Assert.Equal(["Monitoring tools", "Stop monitoring", "Start monitoring"], result);

        var fuzzy = CommandPalette.Filter(items, s => s, "stm");
        // Subsequence-only hits ("S-t-op/S-t-art … monitoring"), original order kept.
        Assert.Equal(["Stop monitoring", "Start monitoring"], fuzzy);
        Assert.Empty(CommandPalette.Filter(items, s => s, "zzz"));
    }

    [Fact]
    public void Filter_IsCaseInsensitive()
    {
        var items = new[] { "System Status", "Settings" };
        Assert.Equal(["System Status"], CommandPalette.Filter(items, s => s, "SYSTEM"));
    }

    [Fact]
    public void RankMatch_Levels()
    {
        Assert.Equal(0, CommandPalette.RankMatch("Settings", "set"));
        Assert.Equal(1, CommandPalette.RankMatch("System Status", "status"));
        Assert.Equal(2, CommandPalette.RankMatch("System Status", "sst"));
        Assert.Equal(-1, CommandPalette.RankMatch("Settings", "xyz"));
    }
}

public sealed class SettingsProfileManagerTests
{
    private static AppSettings Current() => new()
    {
        Theme = "Dark",
        InternetProbeHost = "1.1.1.1",
        MonitorIntervalSeconds = 5
    };

    [Fact]
    public void ValidateName_RejectsEmptyAndDuplicatesCaseInsensitively()
    {
        var settings = SettingsProfileManager.Create(Current(), "Home");
        Assert.Equal(SettingsProfileNameError.Empty, SettingsProfileManager.ValidateName(settings, "  "));
        Assert.Equal(SettingsProfileNameError.Empty, SettingsProfileManager.ValidateName(settings, null));
        Assert.Equal(SettingsProfileNameError.Duplicate, SettingsProfileManager.ValidateName(settings, "home"));
        Assert.Equal(SettingsProfileNameError.Duplicate, SettingsProfileManager.ValidateName(settings, " HOME "));
        Assert.Equal(SettingsProfileNameError.None, SettingsProfileManager.ValidateName(settings, "University"));
        // Renaming a profile to its own name (any case) is allowed.
        Assert.Equal(SettingsProfileNameError.None,
            SettingsProfileManager.ValidateName(settings, "HOME", excludingName: "Home"));
    }

    [Fact]
    public void Create_CapturesSnapshot_WithoutRegistry_AndDoesNotActivate()
    {
        var next = SettingsProfileManager.Create(Current(), "Home");
        var profile = Assert.Single(next.SettingsProfiles);
        Assert.Equal("Home", profile.Name);
        Assert.Equal("1.1.1.1", profile.Settings.InternetProbeHost);
        // Snapshots never carry the registry (no nesting) nor the active marker.
        Assert.Empty(profile.Settings.SettingsProfiles);
        Assert.Equal("", profile.Settings.ActiveSettingsProfileName);
        Assert.Equal("", next.ActiveSettingsProfileName);
    }

    [Fact]
    public void Create_DoesNotMutateTheInput()
    {
        var current = Current();
        _ = SettingsProfileManager.Create(current, "Home");
        Assert.Empty(current.SettingsProfiles);
    }

    [Fact]
    public void Rename_MovesTheActiveMarkerWithIt()
    {
        var settings = SettingsProfileManager.Create(Current(), "Home");
        settings = SettingsProfileManager.BuildSwitch(settings, "Home")!;
        var renamed = SettingsProfileManager.Rename(settings, "home", "House")!;
        Assert.Equal("House", Assert.Single(renamed.SettingsProfiles).Name);
        Assert.Equal("House", renamed.ActiveSettingsProfileName);
        Assert.Null(SettingsProfileManager.Rename(settings, "Missing", "X"));
    }

    [Fact]
    public void Delete_ActiveProfile_FallsBackToDefault_AndKeepsLiveValues()
    {
        var settings = SettingsProfileManager.Create(Current(), "Home");
        settings = SettingsProfileManager.BuildSwitch(settings, "Home")!;
        settings.Theme = "Light"; // live values moved on after the switch
        var after = SettingsProfileManager.Delete(settings, "HOME")!;
        Assert.Empty(after.SettingsProfiles);
        Assert.Equal("", after.ActiveSettingsProfileName); // back to Default
        Assert.Equal("Light", after.Theme); // live values untouched
        Assert.Null(SettingsProfileManager.Delete(settings, "Missing"));
    }

    [Fact]
    public void BuildSwitch_AppliesSnapshot_CarriesRegistry_SetsActive()
    {
        var settings = Current();
        settings = SettingsProfileManager.Create(settings, "Home");
        // Change the live settings after capturing "Home".
        settings.InternetProbeHost = "8.8.8.8";
        settings.MonitorIntervalSeconds = 30;
        settings = SettingsProfileManager.Create(settings, "University");

        var switched = SettingsProfileManager.BuildSwitch(settings, "home")!;
        Assert.Equal("1.1.1.1", switched.InternetProbeHost); // snapshot values
        Assert.Equal(5, switched.MonitorIntervalSeconds);
        Assert.Equal("Home", switched.ActiveSettingsProfileName);
        Assert.Equal(2, switched.SettingsProfiles.Count); // registry carried over
        Assert.Null(SettingsProfileManager.BuildSwitch(settings, "Missing"));
    }

    [Fact]
    public void Switch_RoundTrip_RestoresEachProfileIndependently()
    {
        var settings = Current();
        settings = SettingsProfileManager.Create(settings, "Home");
        settings.InternetProbeHost = "9.9.9.9";
        settings = SettingsProfileManager.Create(settings, "University");
        Assert.Equal("9.9.9.9",
            SettingsProfileManager.BuildSwitch(settings, "University")!.InternetProbeHost);
        Assert.Equal("1.1.1.1",
            SettingsProfileManager.BuildSwitch(settings, "Home")!.InternetProbeHost);
    }
}

public sealed class HistoryRetentionTests
{
    [Fact]
    public void ZeroOrNegativeDays_KeepsEverything()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Null(HistoryRetention.ComputeCutoff(0, now));
        Assert.Null(HistoryRetention.ComputeCutoff(-5, now));
    }

    [Fact]
    public void PositiveDays_CutoffIsNowMinusDays()
    {
        var now = new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(now.AddDays(-30), HistoryRetention.ComputeCutoff(30, now));
    }
}
