using System.Globalization;
using System.Text;

namespace NetworkDiagnostic.Network;

/// <summary>
/// Writes the Traffic Inspector conversation list as CSV (v2.9.0,
/// Part B item 10 — conversations/flows export). Pure: the caller
/// supplies the conversations in display order and the writer.
/// Columns are stable English machine-readable headers (a data
/// format); values follow RFC 4180 quoting; timestamps are UTC
/// ISO-8601 with millisecond precision.
/// </summary>
public static class ConversationCsvExporter
{
    /// <summary>The CSV header row.</summary>
    public const string Header =
        "Protocol,EndpointA,PortA,EndpointB,PortB,PacketsAtoB,PacketsBtoA,BytesAtoB,BytesBtoA," +
        "FirstSeenUtc,LastSeenUtc,DurationSeconds,TopProcess,DominantProtocol,DominantAppProtocol";

    /// <summary>Writes the header and one line per conversation.</summary>
    public static void WriteTo(TextWriter writer, IEnumerable<Conversation> conversations)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(conversations);
        writer.WriteLine(Header);
        var inv = CultureInfo.InvariantCulture;
        foreach (var c in conversations)
        {
            var sb = new StringBuilder(160);
            sb.Append(Escape(c.Key.Protocol)).Append(',');
            sb.Append(Escape(c.Key.EndpointA)).Append(',');
            sb.Append(c.Key.PortA?.ToString(inv) ?? "").Append(',');
            sb.Append(Escape(c.Key.EndpointB)).Append(',');
            sb.Append(c.Key.PortB?.ToString(inv) ?? "").Append(',');
            sb.Append(c.PacketsAtoB.ToString(inv)).Append(',');
            sb.Append(c.PacketsBtoA.ToString(inv)).Append(',');
            sb.Append(c.BytesAtoB.ToString(inv)).Append(',');
            sb.Append(c.BytesBtoA.ToString(inv)).Append(',');
            sb.Append(c.FirstSeen.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", inv)).Append(',');
            sb.Append(c.LastSeen.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", inv)).Append(',');
            sb.Append(c.Duration.TotalSeconds.ToString("0.###", inv)).Append(',');
            sb.Append(Escape(c.TopProcess ?? "")).Append(',');
            sb.Append(Escape(c.DominantProtocol.ToString())).Append(',');
            sb.Append(Escape(c.DominantAppProtocol?.ToString() ?? ""));
            writer.WriteLine(sb.ToString());
        }
    }

    private static string Escape(string value)
    {
        if (value.Length == 0) return value;
        if (!value.Contains(',') && !value.Contains('"') && !value.Contains('\n') && !value.Contains('\r'))
            return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
