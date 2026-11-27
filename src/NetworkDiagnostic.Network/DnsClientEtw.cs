using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;

namespace NetworkDiagnostic.Network;

/// <summary>One DNS query observed on the Microsoft-Windows-DNS-Client
/// ETW provider: the query identity plus the emitting process id taken
/// from the ETW event header (every ETW event carries its emitter's
/// ProcessId in the header, independent of the payload).</summary>
public sealed record DnsEtwObservation(
    string QueryName,
    ushort? QueryType,
    int? Status,
    string? Results,
    int ProcessId,
    DateTimeOffset Timestamp);

/// <summary>Where a packet's process attribution came from, shown
/// honestly in the Inspector detail pane (v2.9.0, Part B item 8).</summary>
public enum DnsAttributionSource
{
    /// <summary>An ETW DNS-Client event matched this packet's query.</summary>
    Etw,
    /// <summary>The connection table (live snapshot or last-known owner).</summary>
    ConnectionTable,
    /// <summary>No source could name a process.</summary>
    Unknown
}

/// <summary>
/// Pure parser for Microsoft-Windows-DNS-Client ETW event payloads
/// (v2.9.0, Part B item 8). The collector delivers the event's TDH
/// properties as a name→value map; this function extracts the query
/// fields tolerantly — unknown or missing fields yield nulls, and an
/// event without a query name is not a query observation at all.
///
/// UNVERIFIED in the build sandbox (no Windows ETW session available):
/// the provider's exact property names. The parser therefore accepts
/// the documented names plus the common variants, and the collector
/// asks TDH for each candidate name — a provider whose payload uses
/// none of them simply produces no observations and the app keeps its
/// existing attribution (graceful fallback by construction).
/// </summary>
public static class DnsClientEtwParser
{
    /// <summary>The DNS Client ETW provider identity.</summary>
    public const string ProviderName = "Microsoft-Windows-DNS-Client";

    /// <summary>The DNS Client ETW provider GUID.</summary>
    public static readonly Guid ProviderId = new("1C95126E-7EEA-49A9-A3FE-A378B03DDB4D");

    private static readonly string[] QueryNameKeys = ["QueryName", "Query_Name", "Name"];
    private static readonly string[] QueryTypeKeys = ["QueryType", "Query_Type", "Type"];
    private static readonly string[] StatusKeys = ["Status", "QueryStatus", "ResultStatus", "ErrorCode"];
    private static readonly string[] ResultsKeys = ["QueryResults", "Results", "Response", "DnsResponse"];

    /// <summary>Parses one event's property map. <paramref name="processId"/>
    /// comes from the ETW event header, not the payload.</summary>
    public static DnsEtwObservation? Parse(
        IReadOnlyDictionary<string, object?> fields, int processId, DateTimeOffset timestamp)
    {
        var name = GetString(fields, QueryNameKeys)?.Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(name)) return null;
        return new DnsEtwObservation(
            name,
            GetUShort(fields, QueryTypeKeys),
            GetInt(fields, StatusKeys),
            GetString(fields, ResultsKeys),
            processId,
            timestamp);
    }

    private static object? Get(IReadOnlyDictionary<string, object?> fields, string[] keys)
    {
        foreach (var key in keys)
            if (fields.TryGetValue(key, out var value) && value is not null)
                return value;
        return null;
    }

    private static string? GetString(IReadOnlyDictionary<string, object?> fields, string[] keys) =>
        Get(fields, keys) switch
        {
            string s => s,
            _ => null
        };

    private static ushort? GetUShort(IReadOnlyDictionary<string, object?> fields, string[] keys) =>
        Get(fields, keys) switch
        {
            ushort u => u,
            int i when i is >= 0 and <= ushort.MaxValue => (ushort)i,
            uint u when u <= ushort.MaxValue => (ushort)u,
            long l when l is >= 0 and <= ushort.MaxValue => (ushort)l,
            string s when ushort.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) => p,
            _ => null
        };

    private static int? GetInt(IReadOnlyDictionary<string, object?> fields, string[] keys) =>
        Get(fields, keys) switch
        {
            int i => i,
            uint u when u <= int.MaxValue => (int)u,
            long l when l is >= int.MinValue and <= int.MaxValue => (int)l,
            ushort u => u,
            string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) => p,
            _ => null
        };
}

/// <summary>Bounded store of ETW DNS observations with time-window
/// correlation: a DNS packet matches the newest observation for the
/// same query name within ±window of the packet's timestamp. Pure and
/// deterministic — unit-tested without any ETW session.</summary>
public sealed class DnsEtwCorrelator
{
    /// <summary>Maximum retained observations.</summary>
    public const int MaxObservations = 2048;

    private readonly ConcurrentQueue<DnsEtwObservation> _observations = new();
    private int _count;

    /// <summary>Records one observation, evicting the oldest beyond the cap.</summary>
    public void Add(DnsEtwObservation observation)
    {
        _observations.Enqueue(observation);
        if (Interlocked.Increment(ref _count) > MaxObservations)
            while (_observations.TryDequeue(out _) && Interlocked.Decrement(ref _count) >= MaxObservations)
            { }
    }

    /// <summary>The newest observation for <paramref name="queryName"/>
    /// (case-insensitive, trailing dot ignored) within
    /// <paramref name="window"/> of <paramref name="at"/>, or null.</summary>
    public DnsEtwObservation? Match(string queryName, DateTimeOffset at, TimeSpan window)
    {
        var wanted = queryName.Trim().TrimEnd('.');
        DnsEtwObservation? best = null;
        foreach (var observation in _observations)
        {
            if (!string.Equals(observation.QueryName, wanted, StringComparison.OrdinalIgnoreCase))
                continue;
            if ((observation.Timestamp - at).Duration() > window) continue;
            if (best is null || observation.Timestamp > best.Timestamp) best = observation;
        }
        return best;
    }

    /// <summary>Number of retained observations.</summary>
    public int Count => _count;
}

/// <summary>
/// Real-time consumer of the Microsoft-Windows-DNS-Client ETW provider
/// via the native ETW session APIs (advapi32) and TDH property decoding
/// (tdh.dll) — no third-party dependency (v2.9.0, Part B item 8).
///
/// Honest limits, by construction and by platform:
/// - Windows-only and needs an elevated token (ETW session creation);
///   any failure is captured in <see cref="UnavailableReason"/> and the
///   app keeps its connection-table attribution — never an exception
///   into a capture path.
/// - The ETW header's ProcessId is the process that EMITTED the event.
///   For DNS-Client events that is the DNS Client service host for
///   system-resolved queries, so an ETW match is shown as ETW evidence
///   for the query — the UI never overstates it as the requesting app
///   when the connection table disagrees.
/// - Runtime behaviour is UNVERIFIED in the build sandbox (Linux; no
///   ETW). The payload parser and the correlator are unit-tested; the
///   session interop is compile-verified and follows the documented
///   StartTrace / EnableTraceEx2 / OpenTrace / ProcessTrace sequence.
/// </summary>
public sealed class DnsClientEtwCollector : IDisposable
{
    private readonly DnsEtwCorrelator _correlator = new();
    private ulong _sessionHandle;
    private ulong _traceHandle;
    private Thread? _pumpThread;
    private Native.EventRecordCallback? _callback; // rooted for the GC
    private bool _disposed;

    /// <summary>True while a session is running.</summary>
    public bool IsRunning => _traceHandle != 0;

    /// <summary>Why the collector is unavailable, when it is.</summary>
    public string? UnavailableReason { get; private set; }

    /// <summary>The observation store fed by the session.</summary>
    public DnsEtwCorrelator Observations => _correlator;

    /// <summary>Starts the ETW session. Returns false (with
    /// <see cref="UnavailableReason"/> set) on any failure — non-Windows,
    /// no elevation, provider missing — and never throws.</summary>
    public bool Start()
    {
        if (IsRunning) return true;
        if (!OperatingSystem.IsWindows())
        {
            UnavailableReason = "ETW DNS attribution requires Windows.";
            return false;
        }
        try
        {
            return StartSession();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            UnavailableReason = $"ETW unavailable: {ex.Message}";
            return false;
        }
    }

    private bool StartSession()
    {
        var sessionName = $"NDSP-DnsEtw-{Environment.ProcessId}";
        var propertiesSize = Native.EventTracePropertiesMinSize + (sessionName.Length + 1) * 2 + 64;
        var properties = Marshal.AllocHGlobal(propertiesSize);
        try
        {
            Native.ZeroMemory(properties, propertiesSize);
            Marshal.WriteInt32(properties, 0, propertiesSize);            // WNODE.BufferSize
            Marshal.WriteInt32(properties, 40, 1);                          // ClientContext = system time
            Marshal.WriteInt32(properties, 64, Native.EventTraceRealTimeMode | Native.EventTraceNoPerProcessorBuffering);
            Marshal.WriteInt32(properties, 104, Native.EventTracePropertiesMinSize); // LoggerNameOffset (after the struct)
            var status = Native.StartTraceW(out _sessionHandle, sessionName, properties);
            if (status == Native.ErrorAlreadyExists)
            {
                if (Native.ControlTraceW(0, sessionName, properties, Native.EventTraceControlStop) != 0)
                { /* a stale session that refuses to stop makes the retry below fail honestly */ }
                status = Native.StartTraceW(out _sessionHandle, sessionName, properties);
            }
            if (status != 0)
            {
                UnavailableReason = $"StartTrace failed (error {status}); elevation is required for ETW sessions.";
                _sessionHandle = 0;
                return false;
            }

            var provider = DnsClientEtwParser.ProviderId;
            status = Native.EnableTraceEx2(
                _sessionHandle, ref provider, Native.EnableProvider, 5, 0, 0, 0, IntPtr.Zero);
            if (status != 0)
            {
                UnavailableReason = $"EnableTraceEx2 failed (error {status}).";
                Stop();
                return false;
            }

            _callback = OnEventRecord;
            var logFile = new Native.EventTraceLogFile
            {
                LoggerName = sessionName,
                ProcessTraceMode = Native.ProcessTraceModeRealTime | Native.ProcessTraceModeEventRecord,
                EventRecordCallback = Marshal.GetFunctionPointerForDelegate(_callback)
            };
            _traceHandle = Native.OpenTraceW(ref logFile);
            if (_traceHandle == 0 || _traceHandle == ulong.MaxValue)
            {
                UnavailableReason = $"OpenTrace failed (error {Marshal.GetLastWin32Error()}).";
                _traceHandle = 0;
                Stop();
                return false;
            }

            var handles = new[] { _traceHandle };
            _pumpThread = new Thread(() =>
            {
                if (Native.ProcessTrace(handles, 1, IntPtr.Zero, IntPtr.Zero) != 0 && IsRunning)
                    UnavailableReason ??= "The ETW event pump exited unexpectedly.";
            })
            {
                IsBackground = true,
                Name = "DnsEtwPump"
            };
            _pumpThread.Start();
            UnavailableReason = null;
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(properties);
        }
    }

    /// <summary>Stops the session (bounded; the pump thread is background).</summary>
    public void Stop()
    {
        if (_traceHandle != 0)
        {
            if (Native.CloseTrace(_traceHandle) != 0)
            { /* best effort: the session stop below is the authoritative teardown */ }
            _traceHandle = 0;
        }
        if (_sessionHandle != 0)
        {
            var propertiesSize = Native.EventTracePropertiesMinSize + 1024;
            var properties = Marshal.AllocHGlobal(propertiesSize);
            try
            {
                Native.ZeroMemory(properties, propertiesSize);
                Marshal.WriteInt32(properties, 0, propertiesSize);
                if (Native.ControlTraceW(_sessionHandle, null, properties, Native.EventTraceControlStop) != 0)
                { /* best effort: the session dies with the process at the latest */ }
            }
            finally { Marshal.FreeHGlobal(properties); }
            _sessionHandle = 0;
        }
        _pumpThread = null;
        _callback = null;
    }

    private void OnEventRecord(IntPtr recordPtr)
    {
        try
        {
            // EVENT_RECORD: EventHeader (80 bytes) — ProcessId at offset 12,
            // TimeStamp (FILETIME) at offset 16; UserDataLength at 86,
            // UserData pointer at 96 (x64 layout).
            var processId = Marshal.ReadInt32(recordPtr, 12);
            var fileTime = Marshal.ReadInt64(recordPtr, 16);
            var timestamp = fileTime > 0
                ? DateTimeOffset.FromFileTime(fileTime)
                : DateTimeOffset.UtcNow;
            var fields = Native.ReadProperties(recordPtr);
            if (fields is null) return;
            if (DnsClientEtwParser.Parse(fields, processId, timestamp) is { } observation)
                _correlator.Add(observation);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
        {
            // A malformed event must never fault the ETW pump thread.
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        GC.SuppressFinalize(this);
    }

    private static class Native
    {
        internal const int EventTraceRealTimeMode = 0x00000100;
        internal const int EventTraceNoPerProcessorBuffering = 0x00001000;
        internal const int ProcessTraceModeRealTime = 0x00000100;
        internal const int ProcessTraceModeEventRecord = 0x10000000;
        internal const int EventTraceControlStop = 1;
        internal const int EnableProvider = 1;
        internal const int ErrorAlreadyExists = 183;
        // sizeof(EVENT_TRACE_PROPERTIES) up to LoggerNameOffset on x64.
        internal const int EventTracePropertiesMinSize = 120;

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        internal delegate void EventRecordCallback(IntPtr eventRecord);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct EventTraceLogFile
        {
            [MarshalAs(UnmanagedType.LPWStr)] public string? LogFileName;
            [MarshalAs(UnmanagedType.LPWStr)] public string? LoggerName;
            public long CurrentTime;
            public uint BuffersRead;
            public uint ProcessTraceMode;
            // EVENT_TRACE header fields follow in the real struct; the
            // fields below are not read by the session APIs on input.
            public uint NumberOfProcessors;
            public uint BufferSize;
            public uint Version;
            public uint ProviderVersion;
            public uint NumberOfEvents;
            public uint EventsLost;
            public uint TimersStarted;
            public long PerfFreq;
            public Guid LoggerId;
            public uint EventsLost2;
            public uint BuffersLost;
            public IntPtr EventCallback;        // legacy PEVENT_TRACE_CALLBACK slot
            public IntPtr BufferCallback;
            public IntPtr Context;
            public IntPtr EventRecordCallback;  // used with PROCESS_TRACE_MODE_EVENT_RECORD
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern uint StartTraceW(out ulong sessionHandle, string instanceName, IntPtr properties);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern uint ControlTraceW(ulong sessionHandle, string? instanceName, IntPtr properties, uint controlCode);

        [DllImport("advapi32.dll", SetLastError = true)]
        internal static extern uint EnableTraceEx2(ulong traceHandle, ref Guid providerId, uint controlCode,
            byte level, ulong matchAnyKeyword, ulong matchAllKeyword, uint timeout, IntPtr filterData);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern ulong OpenTraceW(ref EventTraceLogFile logFile);

        [DllImport("advapi32.dll", SetLastError = true)]
        internal static extern uint ProcessTrace(ulong[] handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

        [DllImport("advapi32.dll", SetLastError = true)]
        internal static extern uint CloseTrace(ulong traceHandle);

        [DllImport("kernel32.dll")]
        internal static extern void ZeroMemory(IntPtr destination, int length);

        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyDataDescriptor
        {
            public IntPtr PropertyName;
            public uint ArrayIndex;
            public uint Reserved;
        }

        [DllImport("tdh.dll", SetLastError = true)]
        private static extern uint TdhGetPropertySize(IntPtr eventRecord, uint tdhContextCount, IntPtr tdhContext,
            uint propertyDataCount, PropertyDataDescriptor[] propertyData, out uint propertySize);

        [DllImport("tdh.dll", SetLastError = true)]
        private static extern uint TdhGetProperty(IntPtr eventRecord, uint tdhContextCount, IntPtr tdhContext,
            uint propertyDataCount, PropertyDataDescriptor[] propertyData, uint bufferSize, byte[] buffer);

        /// <summary>Extracts the parser's candidate properties via TDH.
        /// Returns null when TDH cannot read the event at all.</summary>
        internal static Dictionary<string, object?>? ReadProperties(IntPtr recordPtr)
        {
            var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            var any = false;
            foreach (var name in CandidateNames)
            {
                if (TryReadProperty(recordPtr, name, out var value))
                {
                    result[name] = value;
                    any = true;
                }
            }
            return any ? result : null;
        }

        private static readonly string[] CandidateNames =
            ["QueryName", "QueryType", "Status", "QueryResults", "Results", "Query_Name", "Query_Type"];

        private static bool TryReadProperty(IntPtr recordPtr, string name, out object? value)
        {
            value = null;
            var namePtr = Marshal.StringToHGlobalUni(name);
            try
            {
                var descriptor = new[] { new PropertyDataDescriptor { PropertyName = namePtr, ArrayIndex = 0xFFFFFFFF } };
                if (TdhGetPropertySize(recordPtr, 0, IntPtr.Zero, 1, descriptor, out var size) != 0 || size == 0 || size > 8192)
                    return false;
                var buffer = new byte[size];
                if (TdhGetProperty(recordPtr, 0, IntPtr.Zero, 1, descriptor, size, buffer) != 0)
                    return false;
                value = Interpret(buffer);
                return value is not null;
            }
            finally { Marshal.FreeHGlobal(namePtr); }
        }

        /// <summary>TDH gives raw bytes without a usable type tag here;
        /// the payloads of interest are UTF-16 strings and small
        /// integers. A buffer that decodes as printable UTF-16 wins;
        /// otherwise 2/4-byte buffers read as integers.</summary>
        private static object? Interpret(byte[] buffer)
        {
            if (buffer.Length >= 2 && buffer.Length % 2 == 0)
            {
                var text = System.Text.Encoding.Unicode.GetString(buffer).TrimEnd('\0');
                if (text.Length > 0 && text.All(c => !char.IsControl(c) || c is '\t'))
                    return text;
            }
            return buffer.Length switch
            {
                2 => BitConverter.ToUInt16(buffer),
                4 => BitConverter.ToInt32(buffer),
                _ => null
            };
        }
    }
}
