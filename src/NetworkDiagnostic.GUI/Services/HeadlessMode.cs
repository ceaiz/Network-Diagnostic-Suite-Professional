using System.Runtime.InteropServices;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Diagnostics;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Headless entry points (v1.9.0). Two argument forms bypass the GUI:
///   --scheduled-run          run one scheduled diagnostic (the form Windows
///                            Task Scheduler launches while the app is closed)
///   --cli &lt;command&gt; [target]
///                            ping &lt;host&gt; | dns &lt;name&gt; | http &lt;url&gt; |
///                            quick [target] | full [target]
/// Results are printed to the attached console as plain text lines; the
/// process exit code is 0 on success and 1 on failure. Detection is pure so
/// it can be unit-tested.
/// </summary>
public static class HeadlessMode
{
    public static bool IsScheduledRun(string[] args) =>
        args.Any(a => string.Equals(a, "--scheduled-run", StringComparison.OrdinalIgnoreCase));

    /// <summary>The CLI command and its target, or null when --cli is absent
    /// or names an unknown command.</summary>
    public static (string Command, string? Target)? ParseCli(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (!string.Equals(args[i], "--cli", StringComparison.OrdinalIgnoreCase)) continue;
            var command = i + 1 < args.Length ? args[i + 1].Trim().ToLowerInvariant() : "";
            var target = i + 2 < args.Length ? args[i + 2].Trim() : null;
            return command is "ping" or "dns" or "http" or "quick" or "full"
                ? (command, string.IsNullOrEmpty(target) ? null : target)
                : null;
        }
        return null;
    }

    public static bool IsHeadless(string[] args) => IsScheduledRun(args) || ParseCli(args) is not null;
}

/// <summary>Runs one --cli command against the app's services and writes the
/// result to the console. The WPF process has no console by default, so the
/// parent console is attached first (a no-op when launched from a terminal
/// that already gave us one).</summary>
public sealed class CliRunner
{
    private readonly IPingService _ping;
    private readonly IDnsService _dns;
    private readonly IHttpProbeService _http;
    private readonly DiagnosticOrchestrator _orchestrator;
    private readonly ISettingsService _settings;

    public CliRunner(IPingService ping, IDnsService dns, IHttpProbeService http,
        DiagnosticOrchestrator orchestrator, ISettingsService settings)
    {
        _ping = ping; _dns = dns; _http = http; _orchestrator = orchestrator; _settings = settings;
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    public async Task<int> RunAsync(string command, string? target, CancellationToken ct = default)
    {
        try { AttachConsole(-1); } catch (Exception) { /* no console to attach */ }
        try
        {
            switch (command)
            {
                case "ping":
                {
                    var host = target ?? "1.1.1.1";
                    var result = await _ping.PingAsync(host, 4, 2000, 100, ct);
                    var s = result.Statistics;
                    Console.WriteLine($"Ping {host}: sent {s.Sent}, received {s.Received}, loss {s.PacketLossPercent:F1}%");
                    Console.WriteLine(s.AverageMs is { } avg
                        ? $"  min {s.MinMs:F1} ms, avg {avg:F1} ms, max {s.MaxMs:F1} ms"
                        : "  no replies received");
                    return s.Received > 0 ? 0 : 1;
                }
                case "dns":
                {
                    var name = target ?? "cloudflare.com";
                    var answer = await _dns.QueryAsync(name, "A", null, 3000, ct);
                    Console.WriteLine(answer.Success
                        ? $"DNS {name}: {string.Join(", ", answer.Answers)} ({answer.ElapsedMs:F0} ms via {answer.Resolver})"
                        : $"DNS {name}: failed - {answer.Error}");
                    return answer.Success ? 0 : 1;
                }
                case "http":
                {
                    var url = target ?? "https://www.cloudflare.com";
                    if (!url.Contains("://", StringComparison.Ordinal)) url = "https://" + url;
                    var probe = await _http.ProbeAsync(url, 8000, ct);
                    Console.WriteLine(probe.Success
                        ? $"HTTP {url}: {probe.StatusCode} {probe.ReasonPhrase} in {probe.TotalMs:F0} ms (DNS {probe.DnsMs:F0}, TCP {probe.TcpMs:F0}, TLS {probe.TlsMs:F0}, TTFB {probe.TtfbMs:F0})"
                        : $"HTTP {url}: failed - {probe.Error}");
                    return probe.Success ? 0 : 1;
                }
                case "quick":
                case "full":
                {
                    var settings = _settings.Current;
                    var options = command == "full"
                        ? DiagnosticRunOptions.Full(settings, target)
                        : DiagnosticRunOptions.Quick(settings, target);
                    var outcome = await _orchestrator.RunAsync(options, ct);
                    Console.WriteLine($"{(command == "full" ? "Full" : "Quick")} diagnostic finished: session {outcome.SessionId}, quality score {outcome.QualityScore}/100.");
                    return 0;
                }
                default:
                    Console.WriteLine("Unknown command. Use: --cli ping|dns|http|quick|full [target]");
                    return 1;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("Error: " + ex.Message);
            return 1;
        }
    }
}
