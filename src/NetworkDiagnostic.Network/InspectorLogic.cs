using System.Globalization;
using System.Text;

namespace NetworkDiagnostic.Network;

/// <summary>
/// Display text for a packet's parsed application protocol (v2.6.0 GUI
/// wiring): the one-line summary shown in the packet list's Application
/// column, plus the fields the free-text filter matches against. Pure and
/// culture-invariant apart from numbers, so it is unit-testable without WPF.
/// </summary>
public static class AppProtocolDisplay
{
    /// <summary>One-line summary of the packet's application info, or "" when it has none.</summary>
    public static string Summarize(DecodedPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        return Summarize(packet.AppInfo);
    }

    /// <summary>One-line summary of an application parse, or "" when null.</summary>
    public static string Summarize(AppProtocolInfo? app) => app switch
    {
        { Dns: { } dns } => SummarizeDns(dns),
        { Http: { } http } => SummarizeHttp(http),
        { Tls: { } tls } => SummarizeTls(tls),
        _ => "",
    };

    private static string SummarizeDns(DnsInfo dns)
    {
        var sb = new StringBuilder("DNS");
        if (dns.QueryName is not null) sb.Append(' ').Append(dns.QueryName);
        if (dns.QueryTypeName is not null) sb.Append(' ').Append(dns.QueryTypeName);
        if (dns.IsResponse) sb.Append(' ').Append(dns.ResponseCodeName);
        return sb.ToString();
    }

    private static string SummarizeHttp(HttpInfo http)
    {
        if (http.IsResponse)
        {
            return http.StatusCode is { } code
                ? string.Create(CultureInfo.InvariantCulture, $"HTTP {code}")
                : "HTTP";
        }
        var target = http.Host ?? http.RequestUri ?? "";
        return http.Method is not null
            ? string.Create(CultureInfo.InvariantCulture, $"HTTP {http.Method} {target}").TrimEnd()
            : "HTTP";
    }

    private static string SummarizeTls(TlsInfo tls)
    {
        if (tls.ServerName is not null) return string.Create(CultureInfo.InvariantCulture, $"TLS {tls.ServerName}");
        return tls.IsClientHello
            ? "TLS ClientHello"
            : string.Create(CultureInfo.InvariantCulture, $"TLS ServerHello {tls.SelectedVersion ?? tls.LegacyVersion}").TrimEnd();
    }

    /// <summary>
    /// True when <paramref name="needle"/> (already trimmed, non-empty) occurs
    /// in any searchable application field: DNS query name/type, HTTP
    /// method/URI/host/status line, TLS server name or ALPN. Case-insensitive.
    /// </summary>
    public static bool MatchesText(AppProtocolInfo? app, string needle)
    {
        if (app is null || needle.Length == 0) return false;
        return app switch
        {
            { Dns: { } dns } =>
                Contains(dns.QueryName, needle) || Contains(dns.QueryTypeName, needle) ||
                Contains(dns.ResponseCodeName, needle) ||
                dns.Answers.Any(a => Contains(a.Data, needle) || Contains(a.TypeName, needle)),
            { Http: { } http } =>
                Contains(http.Method, needle) || Contains(http.RequestUri, needle) ||
                Contains(http.Host, needle) || Contains(http.StatusLine, needle),
            { Tls: { } tls } =>
                Contains(tls.ServerName, needle) ||
                tls.AlpnProtocols.Any(p => Contains(p, needle)) ||
                tls.SupportedVersions.Any(v => Contains(v, needle)),
            _ => false,
        };
    }

    private static bool Contains(string? haystack, string needle) =>
        haystack is not null && haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The conversation criterion of the packet-list filter (v2.6.0): a packet
/// belongs to a conversation exactly when its canonical
/// <see cref="ConversationKey"/> equals the conversation's key.
/// </summary>
public static class ConversationPacketFilter
{
    /// <summary>True when <paramref name="packet"/> belongs to the conversation <paramref name="key"/>.</summary>
    public static bool Matches(ConversationKey key, DecodedPacket packet)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(packet);
        return ConversationKey.FromPacket(packet, out _).Equals(key);
    }
}

/// <summary>
/// Builds the plain-text rendering of one packet's details used by the
/// Inspector's "copy details" action (v2.6.0): a summary line, the attributed
/// process, the application summary and every decoded detail field, one per
/// line. Pure, so the exact text is unit-testable; the view model only hands
/// the result to the clipboard.
/// </summary>
public static class PacketDetailsText
{
    /// <summary>Builds the clipboard text for <paramref name="packet"/>.</summary>
    public static string Build(DecodedPacket packet, string? processName)
    {
        ArgumentNullException.ThrowIfNull(packet);
        var sb = new StringBuilder();
        sb.Append(packet.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
        sb.Append(' ').Append(packet.SourceAddress);
        if (packet.SourcePort is { } sport) sb.Append(':').Append(sport.ToString(CultureInfo.InvariantCulture));
        sb.Append(" -> ").Append(packet.DestinationAddress);
        if (packet.DestinationPort is { } dport) sb.Append(':').Append(dport.ToString(CultureInfo.InvariantCulture));
        sb.Append(' ').Append(packet.Protocol.ToString());
        sb.Append(' ').Append(packet.Length.ToString(CultureInfo.InvariantCulture)).Append(" bytes");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(processName))
        {
            sb.Append("Process: ").Append(processName).AppendLine();
        }
        else if (!string.IsNullOrWhiteSpace(packet.ProcessName))
        {
            sb.Append("Process: ").Append(packet.ProcessName).AppendLine();
        }
        var app = AppProtocolDisplay.Summarize(packet);
        if (app.Length > 0) sb.Append("Application: ").Append(app).AppendLine();
        foreach (var field in packet.Details)
        {
            sb.Append(field.Name).Append(": ").Append(field.Value).AppendLine();
        }
        return sb.ToString();
    }
}
