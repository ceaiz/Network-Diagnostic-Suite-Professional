using System.Net;
using System.Net.Sockets;
using Lextm.SharpSnmpLib;
using Lextm.SharpSnmpLib.Messaging;
using Lextm.SharpSnmpLib.Security;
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
/// ifTable columns (ifDescr, ifOperStatus, ifInOctets, ifOutOctets) and —
/// since v2.4.0 — of the ifXTable subtree for the 64-bit ifHCInOctets /
/// ifHCOutOctets counters. Raw varbinds are flattened to an OID → string
/// dictionary and mapped by the pure <see cref="SnmpMapping"/> helpers, so all
/// mapping logic is unit-tested without a network. Polling never throws for an
/// unreachable device: the result carries <c>Reachable=false</c> plus an error
/// message instead.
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
            if (device.Version == SnmpProtocolVersion.V3)
            {
                // v3 (v2.1.0): validate the USM configuration before any network
                // I/O so a misconfigured device reports a clear config error.
                var privacy = BuildPrivacyProvider(device);
                var user = new OctetString(device.SecurityName.Trim());
                return await Task.Run(() => PollCoreV3(displayName, host, endpoint, user, privacy), ct)
                    .ConfigureAwait(false);
            }
            return await Task.Run(() => PollCore(displayName, host, endpoint, new OctetString(community)), ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (ArgumentException ex)
        {
            return Unreachable(displayName, host, ex.Message);
        }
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

        // 2) Interface tables: GETBULK walks of the ifTable subtree and (v2.4.0)
        //    the ifXTable subtree for the 64-bit counters.
        var walkWarning = WalkInterfaceTables(varbinds,
            root => BulkWalkV2(endpoint, community, root),
            root => BulkWalkV2(endpoint, community, root));

        return new SnmpDeviceStatus(
            displayName,
            host,
            Reachable: true,
            SnmpMapping.GetSysName(varbinds),
            SnmpMapping.GetUptime(varbinds),
            SnmpMapping.MapInterfaces(varbinds),
            walkWarning);
    }

    private List<Variable> BulkWalkV2(IPEndPoint endpoint, OctetString community, string rootOid)
    {
        var walked = new List<Variable>();
        Messenger.BulkWalk(
            VersionCode.V2, endpoint, community, OctetString.Empty,
            new ObjectIdentifier(rootOid), walked,
            _timeoutMs, maxRepetitions: 10, WalkMode.WithinSubtree,
            privacy: null, report: null);
        return walked;
    }

    /// <summary>
    /// Walks the ifTable and ifXTable subtrees into <paramref name="varbinds"/>.
    /// The ifXTable walk is best-effort (v2.4.0): many agents do not serve
    /// ifXTable at all, so its failure alone is silent and the 32-bit ifTable
    /// counters remain authoritative. A warning is produced only when BOTH
    /// walks fail — i.e. the poll returned no interface data at all; the device
    /// still counts as reachable because it answered the system GET.
    /// </summary>
    private static string? WalkInterfaceTables(Dictionary<string, string> varbinds,
        Func<string, List<Variable>> walkIfTable, Func<string, List<Variable>> walkIfXTable)
    {
        Exception? ifTableFailure = null;
        try
        {
            foreach (var variable in walkIfTable(SnmpMapping.IfTableOid)) Merge(varbinds, variable);
        }
        catch (Exception ex)
        {
            ifTableFailure = ex;
        }

        try
        {
            foreach (var variable in walkIfXTable(SnmpMapping.IfXTableOid)) Merge(varbinds, variable);
        }
        catch (Exception ex)
        {
            return ifTableFailure is not null
                ? $"Interface walk failed: {Describe(ifTableFailure)} (ifXTable walk also failed: {Describe(ex)})"
                : null;
        }

        return null;
    }

    /// <summary>
    /// Builds the SharpSnmpLib privacy provider for an SNMP v3 device (v2.1.0)
    /// from its USM settings. Throws <see cref="ArgumentException"/> with a
    /// user-facing message for invalid combinations (no security name, privacy
    /// without authentication, missing passwords) — callers surface it as a
    /// configuration error, never as a network failure.
    /// </summary>
    // MD5/SHA-1/DES are offered only because real-world SNMP agents still
    // require them; they are never a default (None/SHA-256/AES are the sane
    // picks) and the settings UI labels the full protocol set. The obsolete
    // warnings are therefore expected for these three user-selected branches.
#pragma warning disable CS0618
    internal static IPrivacyProvider BuildPrivacyProvider(SnmpDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (string.IsNullOrWhiteSpace(device.SecurityName))
            throw new ArgumentException("SNMP v3 requires a security name (user name).");
        if (device.PrivProtocol != SnmpPrivProtocol.None && device.AuthProtocol == SnmpAuthProtocol.None)
            throw new ArgumentException("SNMP v3 privacy requires an authentication protocol (privacy without authentication is not allowed).");

        IAuthenticationProvider auth = device.AuthProtocol switch
        {
            SnmpAuthProtocol.None => DefaultAuthenticationProvider.Instance,
            SnmpAuthProtocol.Md5 => new MD5AuthenticationProvider(new OctetString(RequirePassword(device.AuthPassword, "authentication"))),
            SnmpAuthProtocol.Sha1 => new SHA1AuthenticationProvider(new OctetString(RequirePassword(device.AuthPassword, "authentication"))),
            SnmpAuthProtocol.Sha256 => new SHA256AuthenticationProvider(new OctetString(RequirePassword(device.AuthPassword, "authentication"))),
            _ => throw new ArgumentException($"Unsupported SNMP v3 authentication protocol: {device.AuthProtocol}.")
        };

        return device.PrivProtocol switch
        {
            SnmpPrivProtocol.None => new DefaultPrivacyProvider(auth),
            SnmpPrivProtocol.Des => new DESPrivacyProvider(new OctetString(RequirePassword(device.PrivPassword, "privacy")), auth),
            SnmpPrivProtocol.Aes128 => new AESPrivacyProvider(new OctetString(RequirePassword(device.PrivPassword, "privacy")), auth),
            _ => throw new ArgumentException($"Unsupported SNMP v3 privacy protocol: {device.PrivProtocol}.")
        };

        static string RequirePassword(string? password, string kind) =>
            string.IsNullOrWhiteSpace(password)
                ? throw new ArgumentException($"SNMP v3 {kind} is configured but its password is empty.")
                : password;
    }
#pragma warning restore CS0618

    /// <summary>SNMP v3 poll (v2.1.0): USM discovery, then an authenticated GET
    /// of the system group and a GETBULK walk of the ifTable — the same data
    /// shape as the v2c path, mapped by the same <see cref="SnmpMapping"/> helpers.</summary>
    private SnmpDeviceStatus PollCoreV3(string displayName, string host, IPEndPoint endpoint,
        OctetString user, IPrivacyProvider privacy)
    {
        // 1) USM discovery: the agent's report carries engine id/boots/time,
        //    without which authenticated v3 messages cannot be built.
        ReportMessage report;
        try
        {
            var discovery = Messenger.GetNextDiscovery(SnmpType.GetRequestPdu);
            report = discovery.GetResponse(_timeoutMs, endpoint);
        }
        catch (Exception ex)
        {
            return Unreachable(displayName, host, Describe(ex));
        }

        var systemVariables = new List<Variable>
        {
            new(new ObjectIdentifier(SnmpMapping.SysUpTimeOid)),
            new(new ObjectIdentifier(SnmpMapping.SysNameOid)),
        };
        IList<Variable> systemResult;
        try
        {
            var request = new GetRequestMessage(
                VersionCode.V3, Messenger.NextMessageId, Messenger.NextRequestId,
                user, OctetString.Empty, systemVariables, privacy,
                Messenger.MaxMessageSize, report);
            var response = request.GetResponse(_timeoutMs, endpoint);
            if (response.Pdu().ErrorStatus.ToInt32() != 0)
                return Unreachable(displayName, host,
                    $"SNMP v3 agent returned an error: {response.Pdu().ErrorStatus}. Check the security name and credentials.");
            systemResult = response.Pdu().Variables;
        }
        catch (Exception ex)
        {
            return Unreachable(displayName, host, Describe(ex));
        }

        var varbinds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var variable in systemResult) Merge(varbinds, variable);

        // Same two-table walk as the v2c path (ifTable + best-effort ifXTable).
        var walkWarning = WalkInterfaceTables(varbinds,
            root => BulkWalkV3(endpoint, user, privacy, report, root),
            root => BulkWalkV3(endpoint, user, privacy, report, root));

        return new SnmpDeviceStatus(
            displayName,
            host,
            Reachable: true,
            SnmpMapping.GetSysName(varbinds),
            SnmpMapping.GetUptime(varbinds),
            SnmpMapping.MapInterfaces(varbinds),
            walkWarning);
    }

    private List<Variable> BulkWalkV3(IPEndPoint endpoint, OctetString user, IPrivacyProvider privacy,
        ReportMessage report, string rootOid)
    {
        var walked = new List<Variable>();
        Messenger.BulkWalk(
            VersionCode.V3, endpoint, user, OctetString.Empty,
            new ObjectIdentifier(rootOid), walked,
            _timeoutMs, maxRepetitions: 10, WalkMode.WithinSubtree,
            privacy, report);
        return walked;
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
            Counter64 counter64 => counter64.ToUInt64().ToString(System.Globalization.CultureInfo.InvariantCulture),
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
