using System.IO;
using Microsoft.Extensions.DependencyInjection;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.GUI.ViewModels;
using Xunit;

namespace GuiPerformanceTests;

/// <summary>
/// v2.7.1 (hotfix Phase 1, item 5) — per-tool smoke tests. The Tools
/// view-model is resolved from the REAL composition (AppServices) and
/// every tool's primary command is executed with fast, local inputs.
/// A tool "passes" when its command completes without an exception
/// escaping and the view-model is no longer busy; tools whose inputs
/// are valid on any Windows machine (subnet math, MAC lookup, ARP /
/// route / interface tables, localhost DNS) must additionally finish
/// WITHOUT a section error. Network-dependent tools may legitimately
/// report an error on a machine without internet — what they must
/// never do is throw or hang the section.
///
/// DnsApply is the one exclusion from execution: its primary action
/// WRITES the machine's DNS configuration, which a test must not do.
/// Its construction and the view-model's are covered here and by the
/// composition tests.
/// </summary>
[Collection(AppHostCollectionDefinition.Name)]
public sealed class ToolsSmokeTests
{
    private static readonly TimeSpan PerToolTimeout = TimeSpan.FromSeconds(150);

    private static readonly HashSet<ToolKind> MustSucceed =
    [
        ToolKind.SubnetCalculator, ToolKind.MacLookup, ToolKind.ArpTable,
        ToolKind.RouteTable, ToolKind.NetworkInterfaces,
        ToolKind.DnsLookup, ToolKind.ReverseDns,
    ];

    [Fact]
    public async Task EveryTool_PrimaryCommand_CompletesWithoutThrowing()
    {
        var failures = new List<string>();
        await StaAppHost.RunAsync(async () =>
        {
            var appData = Path.Combine(Path.GetTempPath(), "ndsp-tools-smoke-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(appData);
            using var provider = AppServices.BuildServiceProvider(appData);
            var vm = provider.GetRequiredService<ToolsViewModel>();

            foreach (var tool in vm.Tools)
            {
                if (tool.Kind == ToolKind.DnsApply)
                    continue; // writes system DNS settings — never in a test
                vm.SelectedTool = tool;
                ApplyFastInputs(vm, tool.Kind);
                var run = vm.RunCommand.ExecuteAsync(null);
                var finished = await Task.WhenAny(run, Task.Delay(PerToolTimeout));
                if (finished != run)
                {
                    failures.Add($"{tool.Kind}: did not finish within {PerToolTimeout.TotalSeconds}s");
                    vm.CancelCommand.Execute(null);
                    continue;
                }
                try
                {
                    await run; // an escaping exception = the section died
                }
                catch (Exception ex)
                {
                    failures.Add($"{tool.Kind}: command threw {ex.GetType().Name}: {ex.Message}");
                    continue;
                }
                if (vm.IsBusy)
                    failures.Add($"{tool.Kind}: still busy after completion");
                if (MustSucceed.Contains(tool.Kind) && vm.SectionError is not null)
                    failures.Add($"{tool.Kind}: expected success, got section error '{vm.SectionError}'");
            }
        });
        Assert.True(failures.Count == 0, "Tool smoke failures:\n" + string.Join("\n", failures));
    }

    /// <summary>Loopback / minimal inputs so each tool finishes fast and
    /// exercises its real code path without depending on the internet
    /// where a local equivalent exists.</summary>
    private static void ApplyFastInputs(ToolsViewModel vm, ToolKind kind)
    {
        switch (kind)
        {
            case ToolKind.Ping: vm.Target = "127.0.0.1"; vm.DetailInput = "1"; break;
            case ToolKind.Traceroute: vm.Target = "127.0.0.1"; vm.DetailInput = "1"; break;
            case ToolKind.ContinuousTraceroute: vm.Target = "127.0.0.1"; vm.DetailInput = "1"; break;
            case ToolKind.DnsLookup: vm.Target = "localhost"; vm.DetailInput = "A"; break;
            case ToolKind.ReverseDns: vm.Target = "127.0.0.1"; break;
            case ToolKind.TcpPortChecker: vm.Target = "127.0.0.1"; vm.DetailInput = "9"; break;
            case ToolKind.Whois: vm.Target = "example.com"; break;
            case ToolKind.PublicIpInfo: vm.Target = ""; vm.DetailInput = "1.1.1.1"; break;
            case ToolKind.MacLookup: vm.Target = "00:1A:11:22:33:44"; break;
            case ToolKind.HttpHeaders: vm.Target = "http://127.0.0.1:9/"; break;
            case ToolKind.SslCertificate: vm.Target = "127.0.0.1"; break;
            case ToolKind.WakeOnLan: vm.Target = "00:11:22:33:44:55"; break;
            case ToolKind.NtpCheck: vm.Target = "127.0.0.1"; break;
            case ToolKind.NatCheck: vm.Target = "127.0.0.1"; break;
            case ToolKind.SnmpPoll: vm.Target = "127.0.0.1"; break;
            case ToolKind.PacketCapture: vm.Target = "127.0.0.1"; vm.DetailInput = "1, 1"; break;
            case ToolKind.SubnetCalculator: vm.Target = "192.168.1.10/24"; break;
        }
    }
}
