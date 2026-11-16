using System.Net;
using System.Net.Sockets;
using Lextm.SharpSnmpLib;
using Lextm.SharpSnmpLib.Messaging;
using NetworkDiagnostic.Core.Options;

namespace NetworkDiagnostic.Network;

/// <summary>Snapshot of one SNMP-polled device (v2.0.0).</summary>
/// <param name="Name">Configured device name (falls back to the host when blank).</param>
/// <param name="Host">Configured host/IP that was polled.</param>
/// <param name="Reachable">True when the agent answered the system-group GET.</param>
/// <param name="SysName">sysName.0 reported by the agent; null when unreachable/absent.</param>
/// <param name="Uptime">sysUpTime.0 converted from TimeTicks; null when unreachable/absent.</param>
/// <param name="Interfaces">ifTable rows (empty when unreachable or the walk failed).</param>
/// <param name="Error">Human-readable failure reason; null on a clean poll. A failed
/// interface walk on an otherwise reachable device is reported here as a warning
/// while <paramref name="Reachable"/> stays true.</param>
public sealed record SnmpDeviceStatus(
    string Name,
    string Host,
    bool Reachable,
    string? SysName,
    TimeSpan? Uptime,
    IReadOnlyList<SnmpInterface> Interfaces,
    string? Error);

/// <summary>
/// SNMP v2c monitoring (v2.0.0) built on SharpSnmpLib (Lextm.SharpSnmpLib).
/// Each poll is a GET of sysUpTime/sysName followed by a GETBULK walk of the
/// ifTable columns (ifDescr, ifOperStatus, ifInOctets, ifOutOctets). Raw
/// varbinds are flattened to an OID → string dictionary and mapped by the pure
/// <see cref="SnmpMapping"/> helpers, so all mapping logic is unit-tested
/// without a network. Polling never throws for an unreachable device: the
/// result carries <c>Reachable=false</c> plus an error message instead.
/// </summary>
public sealed class SnmpMonitorService
{
    /// <summary>Default per-request timeout applied when none is supplied.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);

    private readonly int _timeoutMs;

    /// <summary>Creates the service. <paramref name="timeout"/> is the per-request
    /// SNMP timeout (clamped to 250 ms – 60 s); null means <see cref="DefaultTimeout"/> (3 s).</summary>
    public SnmpMonitorService(TimeSpan? timeout = null)
    {
        var effective = timeout ?? DefaultTimeout;
        _timeoutMs = (int)Math.Clamp(effective.TotalMilliseconds, 250, 60_000);
    }

    /// <summary>The effective per-request timeout, after clamping.</summary>
    public TimeSpan Timeout => TimeSpan.FromMilliseconds(_timeoutMs);

    /// <summary>
    /// Polls one device. Never throws for an unreachable/misconfigured device —
    /// check <see cref="SnmpDeviceStatus.Reachable"/> / <see cref="SnmpDeviceStatus.Error"/>.
    /// Cancellation of <paramref name="ct"/> is the one exception: it propagates
    /// as <see cref="OperationCanceledException"/> so callers can stop promptly.
    /// </summary>
    public async Task<SnmpDeviceStatus> PollAsync(SnmpDevice device, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        var displayName = string.IsNullOrWhiteSpace(device.Name) ? device.Host : device.Name;
        var host = device.Host?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(host))
            return Unreachable(displayName, host, "No host is configured for this SNMP device.");

        var port = device.Port is >= 1 and <= 65535 ? device.Port : 161;
        var community = string.IsNullOrWhiteSpace(device.Community) ? "public" : device.Community;

        IPAddress address;
        try
        {
            address = await ResolveAsync(host, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return Unreachable(displayName, host, $"Could not resolve '{host}': {ex.Message}");
        }

        var endpoint = new IPEndPoint(address, port);
        try
        {
            // SharpSnmpLib's synchronous calls take an explicit timeout in ms —
            // run them off the caller's thread so the timeout, not the socket, bounds the wait.
            return await Task.Run(() => PollCore(displayName, host, endpoint, new OctetString(community)), ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return Unreachable(displayName, host, Describe(ex));
        }
    }

    /// <summary>
    /// Polls every device concurrently with per-device fault isolation: one bad
    /// device can never fail the batch, and each result keeps the input order.
    /// </summary>
    public async Task<IReadOnlyList<SnmpDeviceStatus>> PollAllAsync(
        IEnumerable<SnmpDevice> devices, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(devices);
        var list = devices.ToList();
        var tasks = list.Select(async device =>
        {
            try
            {
                return await PollAsync(device, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                // PollAsync already isolates device faults; this is a last-resort guard.
                var name = string.IsNullOrWhiteSpace(device.Name) ? device.Host : device.Name;
                return Unreachable(name, device.Host ?? string.Empty, Describe(ex));
            }
        });
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private SnmpDeviceStatus PollCore(string displayName, string host, IPEndPoint endpoint, OctetString community)
    {
        // 1) System group: sysUpTime + sysName in a single GET.
        var systemVariables = new List<Variable>
        {
            new(new ObjectIdentifier(SnmpMapping.SysUpTimeOid)),
            new(new ObjectIdentifier(SnmpMapping.SysNameOid)),
        };
        IList<Variable> systemResult;
        try
        {
            systemResult = Messenger.Get(VersionCode.V2, endpoint, community, systemVariables, _timeoutMs);
        }
        catch (Exception ex)
        {
            return Unreachable(displayName, host, Describe(ex));
        }

        var varbinds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var variable in systemResult) Merge(varbinds, variable);

        // 2) Interface table: GETBULK walk of the whole ifTable subtree, keeping
        //    only the four columns SnmpMapping understands.
        string? walkWarning = null;
        try
        {
            var walked = new List<Variable>();
            Messenger.BulkWalk(
                VersionCode.V2, endpoint, community, OctetString.Empty,
                new ObjectIdentifier(SnmpMapping.IfTableOid), walked,
                _timeoutMs, maxRepetitions: 10, WalkMode.WithinSubtree,
                privacy: null, report: null);
            foreach (var variable in walked) Merge(varbinds, variable);
        }
        catch (Exception ex)
        {
            // The device answered the system GET, so it is reachable; surface the
            // walk failure as a warning rather than discarding the whole poll.
            walkWarning = $"Interface walk failed: {Describe(ex)}";
        }

        return new SnmpDeviceStatus(
            displayName,
            host,
            Reachable: true,
            SnmpMapping.GetSysName(varbinds),
            SnmpMapping.GetUptime(varbinds),
            SnmpMapping.MapInterfaces(varbinds),
            walkWarning);
    }

    /// <summary>
    /// Flattens one SharpSnmpLib variable into the plain dictionary shape
    /// <see cref="SnmpMapping"/> consumes. Typed values are converted through
    /// their numeric accessors so counters/ticks survive as exact integers
    /// (their <c>ToString()</c> forms are display strings on some types).
    /// </summary>
    internal static void Merge(IDictionary<string, string> target, Variable variable)
    {
        var oid = variable.Id.ToString();
        target[oid] = variable.Data switch
        {
            TimeTicks ticks => ticks.ToUInt32().ToString(System.Globalization.CultureInfo.InvariantCulture),
            Counter32 counter => counter.ToUInt32().ToString(System.Globalization.CultureInfo.InvariantCulture),
            Integer32 integer => integer.ToInt32().ToString(System.Globalization.CultureInfo.InvariantCulture),
            OctetString octet => octet.ToString(),
            { } data => data.ToString() ?? string.Empty,
            null => string.Empty,
        };
    }

    private static async Task<IPAddress> ResolveAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var literal)) return literal;
        var addresses = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
        // Prefer IPv4: most SNMP agents with dual-stack DNS only listen on v4.
        return addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses[0];
    }

    private static SnmpDeviceStatus Unreachable(string name, string host, string error) =>
        new(name, host, Reachable: false, SysName: null, Uptime: null, Interfaces: [], Error: error);

    private static string Describe(Exception ex) => ex switch
    {
        // SharpSnmpLib's own timeout type (distinct from System.TimeoutException).
        Lextm.SharpSnmpLib.Messaging.TimeoutException => "The device did not answer before the timeout.",
        Lextm.SharpSnmpLib.SnmpException snmp => $"SNMP error: {snmp.Message}",
        SocketException socket => $"Network error: {socket.Message}",
        System.TimeoutException => "The device did not answer before the timeout.",
        _ => $"{ex.GetType().Name}: {ex.Message}",
    };
}
