using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Monitoring;
using Xunit;

namespace UnitTests;

/// <summary>v2.0.0 multi-target monitoring: pure tracker logic — status from
/// probe outcomes, transition-only alerts, group worst-of rollup, group muting
/// and maintenance suppression. All outcomes are fabricated; no network.</summary>
public sealed class TargetStatusTrackerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);

    private static MonitorTarget Target(string name = "web", string group = "core",
        bool alerts = true, MonitorTargetKind kind = MonitorTargetKind.Ping) => new()
        {
            Name = name,
            Host = name + ".example.com",
            Group = group,
            Kind = kind,
            AlertsEnabled = alerts
        };

    private static TargetProbeOutcome Up(double ms = 20, int seconds = 0) =>
        new(true, ms, T0.AddSeconds(seconds));

    private static TargetProbeOutcome Down(int seconds = 0) =>
        new(false, null, T0.AddSeconds(seconds), "timeout");

    private static TargetStatusTracker Tracker(double warningMs = 150,
        IEnumerable<string>? muted = null, Func<DateTimeOffset, bool>? suppressed = null) =>
        new(warningMs, muted, suppressed);

    [Fact]
    public void StatusFromOutcome_maps_reachability_and_latency()
    {
        Assert.Equal(TargetStatus.Down, TargetStatusTracker.StatusFromOutcome(false, null, 150));
        Assert.Equal(TargetStatus.Down, TargetStatusTracker.StatusFromOutcome(false, 10, 150));
        Assert.Equal(TargetStatus.Ok, TargetStatusTracker.StatusFromOutcome(true, 149, 150));
        Assert.Equal(TargetStatus.Ok, TargetStatusTracker.StatusFromOutcome(true, 150, 150)); // strictly above warns
        Assert.Equal(TargetStatus.Warning, TargetStatusTracker.StatusFromOutcome(true, 151, 150));
        Assert.Equal(TargetStatus.Ok, TargetStatusTracker.StatusFromOutcome(true, null, 150));
    }

    [Fact]
    public void First_ok_probe_registers_snapshot_without_alert()
    {
        var tracker = Tracker();
        var transition = tracker.Apply(Target(), Up());

        Assert.True(transition.Changed); // Unknown -> Ok is a change
        Assert.False(transition.ShouldAlert);
        Assert.Null(transition.Alert);
        Assert.Equal(TargetStatus.Unknown, transition.Previous.Status);
        Assert.Equal(TargetStatus.Ok, transition.Current.Status);
        Assert.Equal(20, transition.Current.LastLatencyMs);
        Assert.Equal(T0, transition.Current.LastCheckedUtc);
        Assert.Equal(0, transition.Current.ConsecutiveFailures);
        Assert.Equal(transition.Current, tracker.GetSnapshot("web"));
    }

    [Fact]
    public void Ok_to_down_alerts_once_then_repeated_down_is_silent()
    {
        var tracker = Tracker();
        var target = Target();
        tracker.Apply(target, Up());

        var intoDown = tracker.Apply(target, Down(10));
        Assert.True(intoDown.Changed);
        Assert.True(intoDown.ShouldAlert);
        Assert.NotNull(intoDown.Alert);
        Assert.Equal(EventSeverity.Critical, intoDown.Alert!.Severity);
        Assert.Equal(EventCategory.Connectivity, intoDown.Alert.Category);
        Assert.Equal("web", intoDown.Alert.Target);
        Assert.Equal(1, intoDown.Current.ConsecutiveFailures);

        var stillDown = tracker.Apply(target, Down(20));
        Assert.False(stillDown.Changed);
        Assert.False(stillDown.ShouldAlert);
        Assert.Null(stillDown.Alert);
        Assert.Equal(2, stillDown.Current.ConsecutiveFailures);
    }

    [Fact]
    public void First_probe_down_alerts_from_unknown()
    {
        var tracker = Tracker();
        var transition = tracker.Apply(Target(), Down());
        Assert.Equal(TargetStatus.Unknown, transition.Previous.Status);
        Assert.Equal(TargetStatus.Down, transition.Current.Status);
        Assert.True(transition.ShouldAlert);
    }

    [Fact]
    public void Down_to_ok_is_a_recovery_alert_and_resets_failures()
    {
        var tracker = Tracker();
        var target = Target();
        tracker.Apply(target, Down());
        tracker.Apply(target, Down(5));

        var recovery = tracker.Apply(target, Up(30, 10));
        Assert.True(recovery.Changed);
        Assert.True(recovery.ShouldAlert);
        Assert.NotNull(recovery.Alert);
        Assert.Equal(EventSeverity.Informational, recovery.Alert!.Severity);
        Assert.Contains("recovered", recovery.Alert.Message);
        Assert.Equal(0, recovery.Current.ConsecutiveFailures);

        // Staying Ok does not alert again.
        Assert.False(tracker.Apply(target, Up(25, 15)).ShouldAlert);
    }

    [Fact]
    public void Slow_but_reachable_is_warning_and_never_alerts()
    {
        var tracker = Tracker(warningMs: 100);
        var target = Target();

        var warning = tracker.Apply(target, Up(250));
        Assert.Equal(TargetStatus.Warning, warning.Current.Status);
        Assert.True(warning.Changed);
        Assert.False(warning.ShouldAlert);

        // Warning -> Down alerts; Down -> Warning does not (still degraded).
        Assert.True(tracker.Apply(target, Down(5)).ShouldAlert);
        var backToWarning = tracker.Apply(target, Up(250, 10));
        Assert.Equal(TargetStatus.Warning, backToWarning.Current.Status);
        Assert.False(backToWarning.ShouldAlert);
    }

    [Fact]
    public void Alerts_disabled_target_transitions_silently()
    {
        var tracker = Tracker();
        var target = Target(alerts: false);
        Assert.False(tracker.Apply(target, Down()).ShouldAlert);
        Assert.False(tracker.Apply(target, Up(seconds: 5)).ShouldAlert);
        Assert.Equal(TargetStatus.Ok, tracker.GetSnapshot("web")!.Status);
    }

    [Fact]
    public void Http_targets_alert_in_the_http_category()
    {
        var tracker = Tracker();
        var transition = tracker.Apply(Target(kind: MonitorTargetKind.Http), Down());
        Assert.True(transition.ShouldAlert);
        Assert.Equal(EventCategory.Http, transition.Alert!.Category);
    }

    [Fact]
    public void Group_status_is_worst_of_its_members()
    {
        var tracker = Tracker();
        tracker.Apply(Target("a", "core"), Up());
        tracker.Apply(Target("b", "core"), Up(500)); // Warning
        tracker.Apply(Target("c", "edge"), Up());

        Assert.Equal(TargetStatus.Warning, tracker.GetGroupStatus("core"));
        Assert.Equal(TargetStatus.Warning, tracker.GetGroupStatus(" CORE ")); // trimmed, case-insensitive
        Assert.Equal(TargetStatus.Ok, tracker.GetGroupStatus("edge"));
        Assert.Equal(TargetStatus.Unknown, tracker.GetGroupStatus("missing"));

        tracker.Apply(Target("a", "core"), Down(5));
        Assert.Equal(TargetStatus.Down, tracker.GetGroupStatus("core"));

        var groups = tracker.GetGroupStatuses();
        Assert.Equal(TargetStatus.Down, groups["core"]);
        Assert.Equal(TargetStatus.Ok, groups["edge"]);

        Assert.Equal(TargetStatus.Unknown, TargetStatusTracker.WorstOf([]));
        Assert.Equal(TargetStatus.Down,
            TargetStatusTracker.WorstOf([TargetStatus.Ok, TargetStatus.Down, TargetStatus.Warning]));
    }

    [Fact]
    public void Registered_targets_show_as_unknown_until_probed()
    {
        var tracker = Tracker();
        tracker.RegisterTargets([Target("a", "core"), Target("b", "edge")]);

        var snapshots = tracker.GetSnapshots();
        Assert.Equal(2, snapshots.Count);
        Assert.All(snapshots, s =>
        {
            Assert.Equal(TargetStatus.Unknown, s.Status);
            Assert.Null(s.LastCheckedUtc);
        });
        Assert.Equal(TargetStatus.Unknown, tracker.GetGroupStatus("core"));

        // Registering again must not wipe live state.
        tracker.Apply(Target("a", "core"), Up());
        tracker.RegisterTarget(Target("a", "core"));
        Assert.Equal(TargetStatus.Ok, tracker.GetSnapshot("a")!.Status);
    }

    [Fact]
    public void Muted_group_produces_no_alert_but_state_still_advances()
    {
        var tracker = Tracker(muted: ["core"]);
        var target = Target(group: "Core"); // mute matching is case-insensitive

        var intoDown = tracker.Apply(target, Down());
        Assert.True(intoDown.Changed);
        Assert.False(intoDown.ShouldAlert);
        Assert.Null(intoDown.Alert);
        Assert.Equal(TargetStatus.Down, tracker.GetSnapshot("web")!.Status);

        // Unmuting later does not retro-alert while the target is still down.
        tracker.Configure(150, mutedGroups: []);
        Assert.False(tracker.Apply(target, Down(10)).ShouldAlert);

        Assert.True(TargetStatusTracker.IsGroupMuted(" core ", ["CORE"]));
        Assert.False(TargetStatusTracker.IsGroupMuted("edge", ["core"]));
        Assert.False(TargetStatusTracker.IsGroupMuted("", ["core"]));
        Assert.False(TargetStatusTracker.IsGroupMuted("core", null));
    }

    [Fact]
    public void Maintenance_suppression_blocks_the_alert_decision_only()
    {
        var inWindow = true;
        var tracker = Tracker(suppressed: _ => inWindow);
        var target = Target();

        var intoDown = tracker.Apply(target, Down());
        Assert.False(intoDown.ShouldAlert);
        Assert.Equal(TargetStatus.Down, intoDown.Current.Status); // state advanced anyway

        inWindow = false;
        Assert.False(tracker.Apply(target, Down(30)).ShouldAlert); // no catch-up alert

        var recovery = tracker.Apply(target, Up(seconds: 60));
        Assert.True(recovery.ShouldAlert); // recovery after the window alerts normally
    }

    [Fact]
    public void Maintenance_helper_reuses_the_shared_schedule()
    {
        // Two windows whose union covers the whole local day, so the result
        // holds whatever timezone the test runs in.
        var allDay = new List<MaintenanceWindow>
        {
            new() { Start = "00:00", End = "12:00" },
            new() { Start = "12:00", End = "00:00" }
        };
        Assert.True(TargetStatusTracker.IsMaintenanceSuppressed(T0, allDay));
        Assert.True(TargetStatusTracker.IsMaintenanceSuppressed(DateTimeOffset.UtcNow, allDay));

        Assert.False(TargetStatusTracker.IsMaintenanceSuppressed(T0, []));
        Assert.False(TargetStatusTracker.IsMaintenanceSuppressed(T0, null));
        Assert.False(TargetStatusTracker.IsMaintenanceSuppressed(T0,
            [new MaintenanceWindow { Start = "bogus", End = "06:00" }]));
    }

    [Fact]
    public void Snapshots_are_ordered_by_group_then_name()
    {
        var tracker = Tracker();
        tracker.Apply(Target("zeta", "b-group"), Up());
        tracker.Apply(Target("alpha", "b-group"), Up());
        tracker.Apply(Target("mid", "a-group"), Up());

        var names = tracker.GetSnapshots().Select(s => s.Name).ToArray();
        Assert.Equal(["mid", "alpha", "zeta"], names);
    }

    [Fact]
    public void Tracker_is_safe_under_concurrent_updates()
    {
        var tracker = Tracker();
        Parallel.For(0, 32, i =>
        {
            var target = Target("t" + i, "g" + (i % 4));
            tracker.Apply(target, i % 2 == 0 ? Up() : Down());
            _ = tracker.GetSnapshots();
            _ = tracker.GetGroupStatuses();
        });
        Assert.Equal(32, tracker.GetSnapshots().Count);
    }
}

/// <summary>v2.0.0 multi-target monitor: end-to-end loop behaviour with fake
/// probe services — per-target fault isolation and Down/recovery alerts.</summary>
public sealed class MultiTargetMonitorTests
{
    private sealed class FakePing : IPingService
    {
        /// <summary>Hosts in this set fail; the host "boom" throws instead.</summary>
        public HashSet<string> DownHosts = new(StringComparer.OrdinalIgnoreCase);
        public double AverageMs = 20;

        public Task<PingResult> PingAsync(string target, int count, int timeoutMs, int intervalMs, CancellationToken ct = default) =>
            PingOnceAsync(target, timeoutMs, ct);

        public Task<PingResult> PingOnceAsync(string target, int timeoutMs, CancellationToken ct = default)
        {
            if (target == "boom") throw new InvalidOperationException("probe boom");
            var received = DownHosts.Contains(target) ? 0 : 1;
            var stats = new PingStatistics(target, 1, received, received == 0 ? 100 : 0,
                received == 0 ? null : AverageMs, received == 0 ? null : AverageMs,
                received == 0 ? null : AverageMs, received == 0 ? null : AverageMs,
                null, null, EndpointFamily.Unknown);
            return Task.FromResult(new PingResult(target, [], stats, DateTimeOffset.UtcNow));
        }

        public async IAsyncEnumerable<PingResult> PingContinuousAsync(string target, int timeoutMs, int intervalMs,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            while (!ct.IsCancellationRequested) yield return await PingOnceAsync(target, timeoutMs, ct);
        }

        public Task<bool> IsReachableAsync(string target, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(!DownHosts.Contains(target));
    }

    private sealed class FakeHttp : IHttpProbeService
    {
        public bool Success = true;
        public Task<HttpProbeResultModel> ProbeAsync(string target, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new HttpProbeResultModel(target, Success, 0, 0, 0, 1, 42, Success ? 200 : 503,
                Success ? "OK" : "Unavailable", 10, null, null, null, null,
                new Dictionary<string, string>(), Success ? null : "HTTP 503", DateTimeOffset.UtcNow));

        public Task<TlsCertificateInfo> CheckCertificateAsync(string host, int port, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new TlsCertificateInfo(host, true, null, null, null, null, null, null, [], null));
    }

    private static MonitorTarget PingTarget(string name, string host) =>
        new() { Name = name, Host = host, Group = "g", Kind = MonitorTargetKind.Ping };

    [Fact]
    public async Task Loop_probes_all_targets_alerts_down_once_and_isolates_throwing_target()
    {
        var ping = new FakePing();
        ping.DownHosts.Add("downhost");
        var monitor = new MultiTargetMonitor(ping, new FakeHttp());
        var samples = new List<TargetSample>();
        var alerts = new List<NetworkEvent>();
        monitor.TargetSampleCollected += (_, s) => { lock (samples) samples.Add(s); };
        monitor.TargetAlertRaised += (_, e) => { lock (alerts) alerts.Add(e); };

        var targets = new[]
        {
            PingTarget("up", "uphost"),
            PingTarget("down", "downhost"),
            PingTarget("bad", "boom") // probe throws: must not affect the others
        };
        await monitor.StartAsync(targets, intervalSeconds: 1, latencyWarningMs: 150);
        try
        {
            await Task.Delay(2400);
            Assert.Equal(MonitoringState.Running, monitor.State);
        }
        finally
        {
            await monitor.StopAsync();
        }
        Assert.Equal(MonitoringState.Stopped, monitor.State);

        lock (samples)
        {
            Assert.Contains(samples, s => s.Target.Name == "up" && s.Snapshot.Status == TargetStatus.Ok);
            Assert.Contains(samples, s => s.Target.Name == "down" && s.Snapshot.Status == TargetStatus.Down);
            Assert.Contains(samples, s => s.Target.Name == "bad" && s.Snapshot.Status == TargetStatus.Down);
        }
        lock (alerts)
        {
            // Down alerts fire on the transition only: exactly one per down target
            // even though the loop probed several times.
            Assert.Equal(1, alerts.Count(a => a.Target == "down"));
            Assert.Equal(1, alerts.Count(a => a.Target == "bad"));
            Assert.DoesNotContain(alerts, a => a.Target == "up");
        }
        Assert.Equal(TargetStatus.Ok, monitor.Tracker.GetSnapshot("up")!.Status);
        Assert.Equal(TargetStatus.Down, monitor.Tracker.GetGroupStatus("g"));
    }

    [Fact]
    public async Task StartAsync_from_settings_uses_configured_targets_interval_and_mutes()
    {
        var ping = new FakePing();
        ping.DownHosts.Add("downhost");
        var monitor = new MultiTargetMonitor(ping, new FakeHttp());
        var alerts = new List<NetworkEvent>();
        monitor.TargetAlertRaised += (_, e) => { lock (alerts) alerts.Add(e); };

        var settings = new AppSettings
        {
            MultiTargetEnabled = true,
            MultiTargetIntervalSeconds = 1,
            LatencyWarningMs = 150,
            MutedTargetGroups = ["g"],
            MonitorTargets = [PingTarget("down", "downhost")]
        };
        await monitor.StartAsync(settings);
        try
        {
            await Task.Delay(1600);
            Assert.Equal(TargetStatus.Down, monitor.Tracker.GetSnapshot("down")!.Status);
        }
        finally
        {
            await monitor.StopAsync();
        }
        lock (alerts) Assert.Empty(alerts); // group "g" is muted in settings
    }

    [Fact]
    public async Task Pause_resume_stop_transitions_match_the_engine_contract()
    {
        var monitor = new MultiTargetMonitor(new FakePing(), new FakeHttp());
        var states = new List<MonitoringState>();
        monitor.StateChanged += (_, s) => states.Add(s);

        Assert.Equal(MonitoringState.Stopped, monitor.State);
        await monitor.StartAsync([PingTarget("up", "uphost")], 1, 150);
        Assert.Equal(MonitoringState.Running, monitor.State);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => monitor.StartAsync([PingTarget("up", "uphost")], 1, 150));
        monitor.Pause();
        Assert.Equal(MonitoringState.Paused, monitor.State);
        monitor.Resume();
        Assert.Equal(MonitoringState.Running, monitor.State);
        await monitor.StopAsync();
        Assert.Equal(MonitoringState.Stopped, monitor.State);
        Assert.Contains(MonitoringState.Paused, states);
    }
}
