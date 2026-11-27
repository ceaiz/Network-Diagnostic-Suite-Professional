using System.Diagnostics;
using System.Text;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Infrastructure.Settings;
using NetworkDiagnostic.Monitoring;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.6.0 (Phase 0, item 6): regression tests for the owner-reported
/// multi-target bug — "changes/settings cannot be applied at all; applying
/// does nothing". Two links are proven end-to-end here:
/// (1) multi-target edits survive a save → reload round-trip through the
/// real <see cref="JsonSettingsService"/> (all fields, incl. Kind/Port/
/// HttpUrl/Group/AlertsEnabled, the enable flag, the interval and muted
/// groups), and the save raises SettingsChanged with the new values;
/// (2) applying new settings to a RUNNING <see cref="MultiTargetMonitor"/>
/// (the new ApplySettingsAsync path the Monitoring page now uses on
/// SettingsChanged) actually switches the probed target set/interval —
/// before the fix the monitor had no reconfigure API at all: StartAsync
/// threw while a loop was running and the GUI handler did nothing to a
/// running session, so the old targets were probed forever.
/// </summary>
public sealed class MultiTargetApplyTests
{
    private sealed class RecordingPing : IPingService
    {
        private readonly object _sync = new();
        private readonly List<string> _probed = [];

        public int CountFor(string host)
        {
            lock (_sync)
                return _probed.Count(h => string.Equals(h, host, StringComparison.OrdinalIgnoreCase));
        }

        public Task<PingResult> PingAsync(string target, int count, int timeoutMs, int intervalMs, CancellationToken ct = default) =>
            PingOnceAsync(target, timeoutMs, ct);

        public Task<PingResult> PingOnceAsync(string target, int timeoutMs, CancellationToken ct = default)
        {
            lock (_sync) _probed.Add(target);
            var stats = new PingStatistics(target, 1, 1, 0, 20, 20, 20, 20,
                null, null, EndpointFamily.Unknown);
            return Task.FromResult(new PingResult(target, [], stats, DateTimeOffset.UtcNow));
        }


        public Task<bool> IsReachableAsync(string target, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(true);
    }

    private sealed class FakeHttp : IHttpProbeService
    {
        public Task<HttpProbeResultModel> ProbeAsync(string target, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new HttpProbeResultModel(target, true, 0, 0, 0, 1, 42, 200,
                "OK", 10, null, null, null, null,
                new Dictionary<string, string>(), null, DateTimeOffset.UtcNow));

        public Task<TlsCertificateInfo> CheckCertificateAsync(string host, int port, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new TlsCertificateInfo(host, true, null, null, null, null, null, null, [], null));
    }

    private static MonitorTarget PingTarget(string name, string host, string group = "g") =>
        new() { Name = name, Host = host, Group = group, Kind = MonitorTargetKind.Ping };

    private static AppSettings SettingsWith(params MonitorTarget[] targets) => new()
    {
        MultiTargetEnabled = true,
        MultiTargetIntervalSeconds = 1,
        LatencyWarningMs = 150,
        MonitorTargets = [.. targets]
    };

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 8000)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            await Task.Delay(100);
        }
        return condition();
    }

    // ------------------------------------------------------------ persistence

    [Fact]
    public void Multi_target_edits_persist_through_save_and_reload()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ndsp-mt-apply-" + Guid.NewGuid().ToString("N"));
        try
        {
            var service = new JsonSettingsService(dir);
            AppSettings? changedPayload = null;
            service.SettingsChanged += (_, s) => changedPayload = s;

            var toSave = new AppSettings
            {
                MultiTargetEnabled = true,
                MultiTargetIntervalSeconds = 7,
                MutedTargetGroups = ["muted-g"],
                MonitorTargets =
                [
                    new MonitorTarget { Name = "web", Host = "example.com", Group = "core", Kind = MonitorTargetKind.Http, HttpUrl = "https://example.com/health", AlertsEnabled = false },
                    new MonitorTarget { Name = "ssh", Host = "10.0.0.5", Group = "servers", Kind = MonitorTargetKind.TcpPort, Port = 22, AlertsEnabled = true },
                    new MonitorTarget { Name = "gw", Host = "192.168.1.1", Group = "", Kind = MonitorTargetKind.Ping, AlertsEnabled = true },
                ]
            };
            var (valid, error) = service.Save(toSave);
            Assert.True(valid, error);

            // The save event (what the Monitoring page reacts to) carries the new values.
            Assert.NotNull(changedPayload);
            Assert.True(changedPayload!.MultiTargetEnabled);
            Assert.Equal(7, changedPayload.MultiTargetIntervalSeconds);
            Assert.Equal(3, changedPayload.MonitorTargets.Count);

            // A fresh service over the same directory sees exactly what was saved.
            var reloaded = new JsonSettingsService(dir).Current;
            Assert.True(reloaded.MultiTargetEnabled);
            Assert.Equal(7, reloaded.MultiTargetIntervalSeconds);
            Assert.Equal(["muted-g"], reloaded.MutedTargetGroups);
            Assert.Equal(3, reloaded.MonitorTargets.Count);

            var web = reloaded.MonitorTargets[0];
            Assert.Equal("web", web.Name);
            Assert.Equal("example.com", web.Host);
            Assert.Equal("core", web.Group);
            Assert.Equal(MonitorTargetKind.Http, web.Kind);
            Assert.Equal("https://example.com/health", web.HttpUrl);
            Assert.False(web.AlertsEnabled);

            var ssh = reloaded.MonitorTargets[1];
            Assert.Equal("ssh", ssh.Name);
            Assert.Equal("10.0.0.5", ssh.Host);
            Assert.Equal("servers", ssh.Group);
            Assert.Equal(MonitorTargetKind.TcpPort, ssh.Kind);
            Assert.Equal(22, ssh.Port);
            Assert.True(ssh.AlertsEnabled);

            var gw = reloaded.MonitorTargets[2];
            Assert.Equal("gw", gw.Name);
            Assert.Equal("192.168.1.1", gw.Host);
            Assert.Equal(MonitorTargetKind.Ping, gw.Kind);

            // And the values are really on disk, not only in memory.
            var json = File.ReadAllText(service.SettingsFilePath, Encoding.UTF8);
            Assert.Contains("example.com", json, StringComparison.Ordinal);
            Assert.Contains("10.0.0.5", json, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    // ------------------------------------------------------- live apply path

    [Fact]
    public async Task Applying_new_settings_to_a_running_monitor_switches_the_probed_targets()
    {
        var ping = new RecordingPing();
        var monitor = new MultiTargetMonitor(ping, new FakeHttp());
        await monitor.StartAsync(SettingsWith(PingTarget("old", "oldhost")));
        try
        {
            Assert.True(await WaitUntilAsync(() => ping.CountFor("oldhost") > 0),
                "the original target was never probed");

            var applied = await monitor.ApplySettingsAsync(SettingsWith(
                PingTarget("new", "newhost"),
                new MonitorTarget { Name = "web", Host = "webhost", Group = "g", Kind = MonitorTargetKind.Http, HttpUrl = "https://webhost/health" }));
            Assert.True(applied);
            Assert.Equal(MonitoringState.Running, monitor.State);

            // The NEW target set is probed (both the ping and the http target).
            Assert.True(await WaitUntilAsync(() => ping.CountFor("newhost") > 0),
                "the new ping target was never probed after apply");
            Assert.True(await WaitUntilAsync(() => monitor.Tracker.GetSnapshot("web") is not null),
                "the new http target was never registered after apply");

            // The removed target is pruned from the tracker and never probed again.
            Assert.Null(monitor.Tracker.GetSnapshot("old"));
            Assert.NotNull(monitor.Tracker.GetSnapshot("new"));
            var oldCount = ping.CountFor("oldhost");
            await Task.Delay(1800);
            Assert.Equal(oldCount, ping.CountFor("oldhost"));
        }
        finally
        {
            await monitor.StopAsync();
        }
    }

    [Fact]
    public async Task Applying_disabled_settings_to_a_running_monitor_stops_it()
    {
        var ping = new RecordingPing();
        var monitor = new MultiTargetMonitor(ping, new FakeHttp());
        await monitor.StartAsync(SettingsWith(PingTarget("old", "oldhost")));
        try
        {
            Assert.True(await WaitUntilAsync(() => ping.CountFor("oldhost") > 0),
                "the original target was never probed");

            var disabled = SettingsWith(PingTarget("old", "oldhost"));
            disabled.MultiTargetEnabled = false;
            var applied = await monitor.ApplySettingsAsync(disabled);

            Assert.True(applied);
            Assert.Equal(MonitoringState.Stopped, monitor.State);
            var count = ping.CountFor("oldhost");
            await Task.Delay(1500);
            Assert.Equal(count, ping.CountFor("oldhost"));
        }
        finally
        {
            await monitor.StopAsync();
        }
    }

    [Fact]
    public async Task Applying_settings_to_a_stopped_monitor_is_a_no_op()
    {
        var ping = new RecordingPing();
        var monitor = new MultiTargetMonitor(ping, new FakeHttp());

        var applied = await monitor.ApplySettingsAsync(SettingsWith(PingTarget("new", "newhost")));

        Assert.False(applied);
        Assert.Equal(MonitoringState.Stopped, monitor.State);
        await Task.Delay(700);
        Assert.Equal(0, ping.CountFor("newhost"));
    }

    [Fact]
    public async Task Applying_settings_to_a_paused_monitor_keeps_it_paused_with_new_targets()
    {
        var ping = new RecordingPing();
        var monitor = new MultiTargetMonitor(ping, new FakeHttp());
        await monitor.StartAsync(SettingsWith(PingTarget("old", "oldhost")));
        try
        {
            Assert.True(await WaitUntilAsync(() => ping.CountFor("oldhost") > 0),
                "the original target was never probed");
            monitor.Pause();
            Assert.Equal(MonitoringState.Paused, monitor.State);

            var applied = await monitor.ApplySettingsAsync(SettingsWith(PingTarget("new", "newhost")));
            Assert.True(applied);
            Assert.Equal(MonitoringState.Paused, monitor.State);

            monitor.Resume();
            Assert.True(await WaitUntilAsync(() => ping.CountFor("newhost") > 0),
                "the new target was never probed after resume");
        }
        finally
        {
            await monitor.StopAsync();
        }
    }

    [Fact]
    public void Tracker_retain_targets_drops_removed_targets_and_keeps_live_state()
    {
        var tracker = new TargetStatusTracker();
        var a = PingTarget("a", "ahost");
        var b = PingTarget("b", "bhost");
        tracker.RegisterTargets([a, b]);
        tracker.Apply(a, new TargetProbeOutcome(true, 20, DateTimeOffset.UtcNow));

        tracker.RetainTargets([a]);

        var snapshots = tracker.GetSnapshots();
        Assert.Single(snapshots);
        Assert.Equal("a", snapshots[0].Name);
        Assert.Equal(TargetStatus.Ok, snapshots[0].Status); // live state kept, not reset
        Assert.Null(tracker.GetSnapshot("b"));
    }

    [Fact]
    public void Tracker_same_display_name_different_hosts_are_tracked_separately()
    {
        // v2.9.0 (Part C, finding 13): two targets sharing a display name
        // used to overwrite one shared tracker entry every round.
        var tracker = new TargetStatusTracker();
        var a = PingTarget("web", "a.example");
        var b = PingTarget("web", "b.example");
        tracker.RegisterTargets([a, b]);
        tracker.Apply(a, new TargetProbeOutcome(true, 20, DateTimeOffset.UtcNow));
        tracker.Apply(b, new TargetProbeOutcome(false, null, DateTimeOffset.UtcNow));

        Assert.Equal(2, tracker.GetSnapshots().Count);
        Assert.Equal(TargetStatus.Ok, tracker.GetSnapshot("web", "a.example")!.Status);
        Assert.Equal(TargetStatus.Down, tracker.GetSnapshot("web", "b.example")!.Status);
    }
}
