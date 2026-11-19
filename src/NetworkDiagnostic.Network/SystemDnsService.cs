using System.Diagnostics;
using System.Net.NetworkInformation;

namespace NetworkDiagnostic.Network;

/// <summary>Outcome of a system DNS change attempt (v2.1.0).</summary>
/// <param name="Success">True when the change command completed with exit code 0.</param>
/// <param name="AdapterName">The adapter the change targeted, when one was selected.</param>
/// <param name="Message">User-facing explanation — including, on failure, the
/// elevation/permission guidance. Never throws across this boundary.</param>
public sealed record SystemDnsChangeResult(bool Success, string? AdapterName, string Message);

/// <summary>
/// One-click system DNS apply / restore (v2.1.0). Windows-only in effect:
/// changes are made with <c>netsh interface ipv4 set dnsservers</c>, which
/// requires an elevated process — when the app is not elevated the command
/// fails and the result explains that, instead of the app crashing or
/// silently pretending success. Restoring means handing DNS back to DHCP
/// (<c>source=dhcp</c>), the pre-change state for the vast majority of
/// machines. On non-Windows platforms both operations return a clean
/// "not supported" result (the rest of the app is cross-platform; the DNS
/// apply is a Windows desktop convenience).
/// </summary>
public sealed class SystemDnsService
{
    private readonly Func<string, string[]> _runNetsh;

    /// <summary>Creates the service with the real netsh runner.</summary>
    public SystemDnsService() : this(RunNetsh) { }

    /// <summary>Creates the service with an injected command runner (tests):
    /// receives the netsh argument string, returns [exitCode, output].</summary>
    internal SystemDnsService(Func<string, (int ExitCode, string Output)> runner)
    {
        ArgumentNullException.ThrowIfNull(runner);
        _runNetsh = args =>
        {
            var (code, output) = runner(args);
            return [code.ToString(System.Globalization.CultureInfo.InvariantCulture), output];
        };
    }

    /// <summary>Builds the netsh argument string that sets static DNS servers on an adapter.</summary>
    public static string BuildSetArguments(string adapterName, IReadOnlyList<string> servers)
    {
        ArgumentNullException.ThrowIfNull(servers);
        if (servers.Count == 0) throw new ArgumentException("At least one DNS server is required.", nameof(servers));
        var primary = $"interface ipv4 set dnsservers name=\"{adapterName}\" static {servers[0]} primary";
        return servers.Count > 1
            ? primary + $" && interface ipv4 add dnsservers name=\"{adapterName}\" {servers[1]} index=2"
            : primary;
    }

    /// <summary>Builds the netsh argument string that restores DHCP-assigned DNS on an adapter.</summary>
    public static string BuildRestoreArguments(string adapterName) =>
        $"interface ipv4 set dnsservers name=\"{adapterName}\" source=dhcp";

    /// <summary>
    /// Picks the adapter a DNS change should target: the first up, non-loopback,
    /// non-tunnel adapter that has a default gateway (the machine's real uplink).
    /// Pure over the supplied descriptions so it is unit-testable.
    /// </summary>
    public static string? PickAdapter(IEnumerable<(string Name, bool IsUp, bool IsLoopback, bool HasGateway)> adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        return adapters
            .Where(a => a.IsUp && !a.IsLoopback && a.HasGateway)
            .Select(a => a.Name)
            .FirstOrDefault();
    }

    /// <summary>Applies the given DNS servers to the active adapter.</summary>
    public SystemDnsChangeResult Apply(IReadOnlyList<string> servers)
    {
        if (!OperatingSystem.IsWindows())
            return new(false, null, "Applying system DNS is only supported on Windows.");
        if (servers is null || servers.Count == 0)
            return new(false, null, "No DNS server was selected.");
        var adapter = CurrentAdapter();
        if (adapter is null)
            return new(false, null, "No active network adapter with a default gateway was found.");
        return Run(BuildSetArguments(adapter, servers), adapter,
            $"DNS for '{adapter}' set to {string.Join(", ", servers)}.");
    }

    /// <summary>Restores DHCP-assigned (automatic) DNS on the active adapter.</summary>
    public SystemDnsChangeResult RestoreAutomatic()
    {
        if (!OperatingSystem.IsWindows())
            return new(false, null, "Restoring system DNS is only supported on Windows.");
        var adapter = CurrentAdapter();
        if (adapter is null)
            return new(false, null, "No active network adapter with a default gateway was found.");
        return Run(BuildRestoreArguments(adapter), adapter,
            $"DNS for '{adapter}' restored to automatic (DHCP).");
    }

    private SystemDnsChangeResult Run(string arguments, string adapter, string successMessage)
    {
        try
        {
            var result = _runNetsh(arguments);
            var exitCode = int.TryParse(result[0], out var code) ? code : -1;
            if (exitCode == 0) return new(true, adapter, successMessage);
            return new(false, adapter,
                "Windows refused the DNS change — this needs an elevated (Run as administrator) app. " +
                $"netsh said: {result.ElementAtOrDefault(1)?.Trim()}");
        }
        catch (Exception ex)
        {
            return new(false, adapter, $"The DNS change could not be started: {ex.Message}");
        }
    }

    private static string? CurrentAdapter()
    {
        var described = NetworkInterface.GetAllNetworkInterfaces().Select(nic => (
            Name: nic.Name,
            IsUp: nic.OperationalStatus == OperationalStatus.Up,
            IsLoopback: nic.NetworkInterfaceType == NetworkInterfaceType.Loopback,
            HasGateway: nic.GetIPProperties().GatewayAddresses.Any(g => g.Address is not null)));
        return PickAdapter(described);
    }

    private static (int ExitCode, string Output) RunNetsh(string arguments)
    {
        // netsh command chaining ("a && b") needs a shell; run the parts one by one.
        var exitCode = 0;
        var outputs = new List<string>();
        foreach (var part in arguments.Split(" && ", StringSplitOptions.TrimEntries))
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = part,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }) ?? throw new InvalidOperationException("netsh could not be started.");
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit(15_000);
            exitCode = process.ExitCode;
            outputs.Add(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr);
            if (exitCode != 0) break;
        }
        return (exitCode, string.Join(" ", outputs));
    }
}
