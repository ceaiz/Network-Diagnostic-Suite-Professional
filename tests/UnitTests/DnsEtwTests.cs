using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.9.0 (Part B, item 8): the ETW DNS payload parser and the
/// observation correlator are pure functions and are pinned here. The
/// ETW session itself cannot run in the test sandbox (no Windows ETW);
/// these tests pin everything that does not need the session.
/// </summary>
public sealed class DnsEtwTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Parser_ExtractsTheDocumentedFields()
    {
        var fields = new Dictionary<string, object?>
        {
            ["QueryName"] = "example.com.",
            ["QueryType"] = (ushort)1,
            ["Status"] = 0,
            ["QueryResults"] = "93.184.216.34"
        };
        var observation = DnsClientEtwParser.Parse(fields, processId: 4242, At);
        Assert.NotNull(observation);
        Assert.Equal("example.com", observation.QueryName); // trailing dot trimmed
        Assert.Equal((ushort)1, observation.QueryType);
        Assert.Equal(0, observation.Status);
        Assert.Equal("93.184.216.34", observation.Results);
        Assert.Equal(4242, observation.ProcessId);
        Assert.Equal(At, observation.Timestamp);
    }

    [Fact]
    public void Parser_AcceptsVariantNamesAndNumericTypes()
    {
        var fields = new Dictionary<string, object?>
        {
            ["Query_Name"] = "cdn.example.net",
            ["Query_Type"] = 28,               // int instead of ushort
            ["ErrorCode"] = 9003L              // long instead of int
        };
        var observation = DnsClientEtwParser.Parse(fields, 7, At);
        Assert.NotNull(observation);
        Assert.Equal("cdn.example.net", observation.QueryName);
        Assert.Equal((ushort)28, observation.QueryType);
        Assert.Equal(9003, observation.Status);
        Assert.Null(observation.Results);
    }

    [Fact]
    public void Parser_WithoutAQueryName_IsNotAnObservation()
    {
        Assert.Null(DnsClientEtwParser.Parse(
            new Dictionary<string, object?> { ["Status"] = 0 }, 1, At));
        Assert.Null(DnsClientEtwParser.Parse(
            new Dictionary<string, object?> { ["QueryName"] = "  " }, 1, At));
        Assert.Null(DnsClientEtwParser.Parse(new Dictionary<string, object?>(), 1, At));
    }

    [Fact]
    public void Correlator_MatchesByNameWithinTheWindow()
    {
        var correlator = new DnsEtwCorrelator();
        correlator.Add(new DnsEtwObservation("Example.COM", 1, 0, null, 100, At));
        correlator.Add(new DnsEtwObservation("other.org", 1, 0, null, 200, At));

        // Case-insensitive, trailing dot ignored, within ±5 s.
        var match = correlator.Match("example.com.", At.AddSeconds(3), TimeSpan.FromSeconds(5));
        Assert.NotNull(match);
        Assert.Equal(100, match.ProcessId);

        // Outside the window: no match.
        Assert.Null(correlator.Match("example.com", At.AddSeconds(30), TimeSpan.FromSeconds(5)));
        // Unknown name: no match.
        Assert.Null(correlator.Match("missing.net", At, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Correlator_PrefersTheNewestObservation()
    {
        var correlator = new DnsEtwCorrelator();
        correlator.Add(new DnsEtwObservation("a.test", 1, 0, null, 1, At));
        correlator.Add(new DnsEtwObservation("a.test", 1, 0, null, 2, At.AddSeconds(2)));
        var match = correlator.Match("a.test", At.AddSeconds(2), TimeSpan.FromSeconds(5));
        Assert.Equal(2, match!.ProcessId);
    }

    [Fact]
    public void Correlator_IsBounded()
    {
        var correlator = new DnsEtwCorrelator();
        for (var i = 0; i < DnsEtwCorrelator.MaxObservations + 500; i++)
            correlator.Add(new DnsEtwObservation($"h{i}.test", 1, 0, null, i, At));
        Assert.True(correlator.Count <= DnsEtwCorrelator.MaxObservations,
            $"correlator retained {correlator.Count}");
    }

    [Fact]
    public void Collector_OnThisPlatform_ReportsUnavailableHonestly()
    {
        // The test hosts are Windows CI or this Linux sandbox: on Linux
        // the collector must refuse with a reason; on Windows it may
        // start (admin) or refuse (no elevation) — either way it must
        // never throw and a refusal must carry a reason.
        using var collector = new DnsClientEtwCollector();
        var started = collector.Start();
        if (!started)
            Assert.False(string.IsNullOrWhiteSpace(collector.UnavailableReason));
        else
            collector.Stop();
        Assert.False(collector.IsRunning);
    }
}
