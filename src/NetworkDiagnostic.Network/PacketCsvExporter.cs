using System.Globalization;
using System.Text;

namespace NetworkDiagnostic.Network;

/// <summary>One packet-list row as exported: a decoded packet plus its attributed process name.</summary>
/// <param name="Packet">The decoded packet.</param>
/// <param name="ProcessName">Attributed process name, or null when unattributed.</param>
public sealed record PacketExportRow(DecodedPacket Packet, string? ProcessName);

/// <summary>
/// Writes the (filtered) Traffic Inspector packet list as CSV. Pure and
/// allocation-light: the caller supplies the rows in display order and the
/// text writer to receive them. Columns are stable English machine-readable
/// headers (a data format, like the session JSON export); values follow
/// RFC 4180 quoting. Timestamps are UTC ISO-8601 with millisecond precision.
/// v2.8.0 (item 21): a trailing Info column carries the packet's application
/// summary — the same one-line dissection text the Inspector's Application
/// column shows (<see cref="AppProtocolDisplay.Summarize(DecodedPacket)"/>),
/// which for DNS packets includes the query name and type (the owner's
/// 2.6-era export had no Info/DNS names at all). Appended last so every
/// pre-existing column keeps its position.
/// </summary>
public static class PacketCsvExporter
{
    /// <summary>The CSV header row.</summary>
    public const string Header =
        "TimestampUtc,Source,SourcePort,Destination,DestinationPort,Protocol,LengthBytes,Direction,Process,Info";

    /// <summary>Writes the header and one line per row to <paramref name="writer"/>.</summary>
    public static void WriteTo(TextWriter writer, IEnumerable<PacketExportRow> rows)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(rows);
        writer.WriteLine(Header);
        foreach (var row in rows)
        {
            var p = row.Packet;
            var sb = new StringBuilder(96);
            sb.Append(p.Timestamp.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
            sb.Append(',').Append(Escape(p.SourceAddress));
            sb.Append(',').Append(p.SourcePort?.ToString(CultureInfo.InvariantCulture) ?? "");
            sb.Append(',').Append(Escape(p.DestinationAddress));
            sb.Append(',').Append(p.DestinationPort?.ToString(CultureInfo.InvariantCulture) ?? "");
            sb.Append(',').Append(p.Protocol);
            sb.Append(',').Append(p.Length.ToString(CultureInfo.InvariantCulture));
            sb.Append(',').Append(p.IsOutbound ? "Out" : "In");
            sb.Append(',').Append(Escape(row.ProcessName ?? ""));
            sb.Append(',').Append(Escape(AppProtocolDisplay.Summarize(p)));
            writer.WriteLine(sb.ToString());
        }
    }

    /// <summary>Returns the CSV document as a string (convenience for tests and small exports).</summary>
    public static string ToCsv(IEnumerable<PacketExportRow> rows)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        WriteTo(writer, rows);
        return writer.ToString();
    }

    private static string Escape(string value)
    {
        if (value.Length == 0) return value;
        if (!value.Contains(',') && !value.Contains('"') && !value.Contains('\n') && !value.Contains('\r'))
        {
            return value;
        }
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
