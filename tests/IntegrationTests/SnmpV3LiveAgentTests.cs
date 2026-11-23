using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Lextm.SharpSnmpLib;
using Lextm.SharpSnmpLib.Messaging;
using Lextm.SharpSnmpLib.Security;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Network;
using Xunit;

namespace IntegrationTests;

/// <summary>
/// SNMP v3 LIVE verification (v2.4.0): this test hosts a real SNMP agent on
/// 127.0.0.1 (ephemeral port) and polls it with the PRODUCTION
/// <see cref="SnmpMonitorService"/> — real UDP, real USM cryptography
/// (SHA-256 auth + AES-128 privacy), no client mocks. The agent serves
/// sysName/sysUpTime, one ifTable row and one ifXTable row whose 64-bit
/// counters exceed 2^32, proving the ifXTable path end to end; a wrong
/// authentication password must come back unreachable.
///
/// Why a hand-rolled agent: the agent-side pipeline (SnmpEngine / Listener /
/// ObjectStore / ScalarObject) ships in the separate
/// Lextm.SharpSnmpLib.Engine package, which this repo does not reference; the
/// core 12.5.7 package on its own exposes only the messaging/security types.
/// The agent below is therefore a UdpClient loop that parses requests with
/// SharpSnmpLib's own <see cref="MessageFactory"/> (which decrypts the scoped
/// PDU and verifies the USM digest — a failed verification surfaces as
/// <see cref="SecurityParameters.IsInvalid"/> and the datagram is discarded,
/// like a real agent dropping a bad-digest message) and answers discovery
/// with a ReportMessage and GET/GETNEXT/GETBULK with a ResponseMessage built
/// from the request's own header/parameters/privacy, exactly the construction
/// SharpSnmpLib's engine package uses.
///
/// The test runs by default: GitHub's Windows and Ubuntu runners (and dev
/// machines) allow loopback UDP. It is expected to fail only where loopback
/// UDP itself is blocked.
/// </summary>
public sealed class SnmpV3LiveAgentTests
{
    [Fact]
    public async Task V3_self_hosted_agent_poll_reads_64bit_counters_and_rejects_wrong_password()
    {
        using var agent = SimulatedSnmpV3Agent.Start();
        var device = new SnmpDevice
        {
            Name = "sim",
            Host = "127.0.0.1",
            Port = agent.Port,
            Version = SnmpProtocolVersion.V3,
            SecurityName = SimulatedSnmpV3Agent.UserName,
            AuthProtocol = SnmpAuthProtocol.Sha256,
            AuthPassword = SimulatedSnmpV3Agent.AuthPassword,
            PrivProtocol = SnmpPrivProtocol.Aes128,
            PrivPassword = SimulatedSnmpV3Agent.PrivPassword,
        };
        var service = new SnmpMonitorService(TimeSpan.FromSeconds(5));

        // Up to 3 attempts: the agent is already listening before the first
        // poll, so this only absorbs CI scheduling jitter.
        SnmpDeviceStatus? status = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            status = await service.PollAsync(device);
            if (status.Reachable) break;
            await Task.Delay(300);
        }

        Assert.NotNull(status);
        Assert.True(status.Reachable, status.Error);
        Assert.Equal(SimulatedSnmpV3Agent.SysName, status.SysName);
        Assert.NotNull(status.Uptime);

        var iface = Assert.Single(status.Interfaces);
        Assert.Equal("eth0", iface.Name);
        Assert.Equal("up", iface.OperStatus);
        Assert.Equal(SimulatedSnmpV3Agent.HcInOctets, iface.InOctets64);
        Assert.Equal(SimulatedSnmpV3Agent.HcOutOctets, iface.OutOctets64);
        Assert.True(iface.HasHighCapacityCounters);
        Assert.Equal(SimulatedSnmpV3Agent.HcInOctets, iface.EffectiveInOctets);
        // The 32-bit columns carry the same counters truncated to Counter32.
        Assert.Equal((ulong)SimulatedSnmpV3Agent.InOctets32, iface.InOctets);

        var wrong = new SnmpDevice
        {
            Name = device.Name, Host = device.Host, Port = device.Port,
            Version = SnmpProtocolVersion.V3, SecurityName = device.SecurityName,
            AuthProtocol = SnmpAuthProtocol.Sha256, AuthPassword = device.AuthPassword + "-wrong",
            PrivProtocol = SnmpPrivProtocol.Aes128, PrivPassword = device.PrivPassword,
        };
        var bad = await service.PollAsync(wrong);
        Assert.False(bad.Reachable);
    }
}

/// <summary>Minimal self-hosted SNMP v3 agent for
/// <see cref="SnmpV3LiveAgentTests"/>; see that class for the design notes.</summary>
internal sealed class SimulatedSnmpV3Agent : IDisposable
{
    public const string UserName = "ndsp-test-user";
    public const string AuthPassword = "auth-password-123";
    public const string PrivPassword = "priv-password-123";
    public const string SysName = "ndsp-sim-router";
    public const ulong HcInOctets = 5_000_000_000UL;   // > 2^32: proves the Counter64 path
    public const ulong HcOutOctets = 6_500_000_000UL;  // > 2^32
    public const uint InOctets32 = 705_032_704U;       // HcInOctets mod 2^32
    public const uint OutOctets32 = 2_205_032_704U;    // HcOutOctets mod 2^32

    private static readonly OctetString EngineId =
        new(new byte[] { 0x80, 0x00, 0x1F, 0x88, 0x80, 0x4E, 0x44, 0x53, 0x50 }); // "NDSP" enterprise-style id

    private readonly UdpClient _udp;
    private readonly CancellationTokenSource _stop = new();
    private readonly UserRegistry _registry = new();
    private readonly Stopwatch _started = Stopwatch.StartNew();
    private readonly List<(ObjectIdentifier Oid, Func<ISnmpData> Value)> _store;
    private int _droppedDatagrams;

    private SimulatedSnmpV3Agent(UdpClient udp)
    {
        _udp = udp;
        Port = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
        _registry.Add(new OctetString(UserName),
            new AESPrivacyProvider(new OctetString(PrivPassword),
                new SHA256AuthenticationProvider(new OctetString(AuthPassword))));
        _store =
        [
            (new ObjectIdentifier("1.3.6.1.2.1.1.3.0"), () => new TimeTicks((uint)(_started.Elapsed.TotalMilliseconds / 10))),
            (new ObjectIdentifier("1.3.6.1.2.1.1.5.0"), () => new OctetString(SysName)),
            (new ObjectIdentifier("1.3.6.1.2.1.2.2.1.2.1"), () => new OctetString("eth0")),
            (new ObjectIdentifier("1.3.6.1.2.1.2.2.1.8.1"), () => new Integer32(1)),
            (new ObjectIdentifier("1.3.6.1.2.1.2.2.1.10.1"), () => new Counter32(InOctets32)),
            (new ObjectIdentifier("1.3.6.1.2.1.2.2.1.16.1"), () => new Counter32(OutOctets32)),
            (new ObjectIdentifier("1.3.6.1.2.1.31.1.1.1.6.1"), () => new Counter64(HcInOctets)),
            (new ObjectIdentifier("1.3.6.1.2.1.31.1.1.1.10.1"), () => new Counter64(HcOutOctets)),
        ];
        _store.Sort((a, b) => a.Oid.CompareTo(b.Oid));
    }

    /// <summary>The loopback UDP port the agent bound (OS-assigned).</summary>
    public int Port { get; }

    /// <summary>Binds 127.0.0.1 on an ephemeral port and starts serving.</summary>
    public static SimulatedSnmpV3Agent Start()
    {
        var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var agent = new SimulatedSnmpV3Agent(udp);
        _ = Task.Run(agent.ServeAsync);
        return agent;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _udp.Dispose();
        _stop.Dispose();
    }

    private async Task ServeAsync()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            UdpReceiveResult received;
            try
            {
                received = await _udp.ReceiveAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { return; }

            try
            {
                var response = Handle(received.Buffer);
                if (response is not null)
                    await _udp.SendAsync(response, received.RemoteEndPoint, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A malformed or undecryptable datagram must never kill the
                // agent: drop it (and count it) and keep serving.
                Interlocked.Increment(ref _droppedDatagrams);
            }
        }
    }

    /// <summary>Maps one request datagram to response bytes, or null to drop
    /// it silently (unparseable, failed USM verification, unknown user, or an
    /// unsupported PDU type).</summary>
    private byte[]? Handle(byte[] datagram)
    {
        IList<ISnmpMessage> messages;
        try
        {
            messages = MessageFactory.ParseMessages(datagram, _registry);
        }
        catch (Exception)
        {
            // Unparseable or undecryptable datagram: drop it, keep serving.
            Interlocked.Increment(ref _droppedDatagrams);
            return null;
        }
        if (messages.Count == 0) return null;
        var message = messages[0];
        if (message.Version != VersionCode.V3) return null;

        var pdu = message.Pdu();
        var isDiscovery = pdu.TypeCode == SnmpType.GetRequestPdu
            && message.Parameters.UserName.GetRaw().Length == 0;
        if (isDiscovery) return BuildDiscoveryReport(message);

        // Authenticated traffic: ParseMessages has already decrypted the
        // scoped PDU and verified the digest; IsInvalid marks a failed
        // verification (e.g. wrong password). Real agents discard such
        // messages without a response, so the client simply times out.
        if (message.Parameters.IsInvalid) return null;
        if (!string.Equals(message.Parameters.UserName.ToString(), UserName, StringComparison.Ordinal)) return null;

        var variables = pdu.TypeCode switch
        {
            SnmpType.GetRequestPdu => GetExact(pdu.Variables),
            SnmpType.GetNextRequestPdu => GetNext(pdu.Variables, repetitions: 1),
            SnmpType.GetBulkRequestPdu => GetNext(pdu.Variables,
                Math.Clamp(pdu.ErrorIndex.ToInt32(), 1, 50)),
            _ => null,
        };
        if (variables is null) return null;

        var responsePdu = new ResponsePdu(pdu.RequestId.ToInt32(), ErrorCode.NoError, 0, variables);
        var response = new ResponseMessage(
            message.Version, message.Header, message.Parameters,
            new Scope(message.Scope.ContextEngineId ?? EngineId, OctetString.Empty, responsePdu),
            message.Privacy, needAuthentication: true, length: null);
        return response.ToBytes();
    }

    private byte[] BuildDiscoveryReport(ISnmpMessage request)
    {
        var reportPdu = new ReportPdu(request.Pdu().RequestId.ToInt32(), ErrorCode.NoError, 0,
            new List<Variable>
            {
                new(new ObjectIdentifier("1.3.6.1.6.3.15.1.1.4.0"), new Counter32(1)), // usmStatsUnknownEngineIDs
            });
        var parameters = new SecurityParameters(
            EngineId, new Integer32(1), new Integer32((int)_started.Elapsed.TotalSeconds),
            OctetString.Empty, OctetString.Empty, OctetString.Empty);
        var report = new ReportMessage(
            VersionCode.V3,
            new Header(new Integer32(request.Header.MessageId), new Integer32(65507), Levels.Reportable),
            parameters,
            new Scope(EngineId, OctetString.Empty, reportPdu),
            new DefaultPrivacyProvider(DefaultAuthenticationProvider.Instance),
            length: null);
        return report.ToBytes();
    }

    private List<Variable> GetExact(IList<Variable> requested)
    {
        var result = new List<Variable>(requested.Count);
        foreach (var variable in requested)
        {
            var entry = _store.Find(e => e.Oid.Equals(variable.Id));
            result.Add(entry.Value is { } factory
                ? new Variable(variable.Id, factory())
                : new Variable(variable.Id, new NoSuchObject()));
        }
        return result;
    }

    private List<Variable> GetNext(IList<Variable> requested, int repetitions)
    {
        var result = new List<Variable>();
        var current = requested.Select(v => v.Id).ToList();
        var exhausted = new bool[current.Count];
        for (var rep = 0; rep < repetitions; rep++)
        {
            for (var i = 0; i < current.Count; i++)
            {
                if (exhausted[i]) continue;
                var next = NextAfter(current[i]);
                if (next is null)
                {
                    result.Add(new Variable(current[i], new EndOfMibView()));
                    exhausted[i] = true;
                }
                else
                {
                    result.Add(new Variable(next.Value.Oid, next.Value.Value()));
                    current[i] = next.Value.Oid;
                }
            }
        }
        return result;
    }

    private (ObjectIdentifier Oid, Func<ISnmpData> Value)? NextAfter(ObjectIdentifier oid)
    {
        foreach (var entry in _store)
        {
            if (entry.Oid.CompareTo(oid) > 0) return entry;
        }
        return null;
    }
}
