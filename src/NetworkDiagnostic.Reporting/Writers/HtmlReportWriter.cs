using System.Globalization;
using System.Net;
using System.Text;

namespace NetworkDiagnostic.Reporting.Writers;

/// <summary>Self-contained HTML report writer: a single file with inline CSS, no external assets.</summary>
public sealed class HtmlReportWriter : IReportWriter
{
    public string Extension => "html";

    private const string Css = """
        body{font-family:'Segoe UI',Arial,sans-serif;margin:24px;color:#1f2937;background:#fff}
        h1{font-size:22px;margin:0 0 4px}
        h2{font-size:17px;margin:24px 0 6px;border-bottom:2px solid #d1d5db;padding-bottom:4px}
        h3{font-size:14px;margin:16px 0 6px}
        .meta{color:#6b7280;font-size:13px;margin:0 0 4px}
        table{border-collapse:collapse;width:100%;margin:8px 0 16px;font-size:13px}
        th,td{border:1px solid #d1d5db;padding:5px 8px;text-align:left;vertical-align:top}
        th{background:#eef2f7;font-weight:600}
        tr:nth-child(even) td{background:#f9fafb}
        .sev-critical{color:#b91c1c;font-weight:700}
        .sev-warning{color:#92400e;font-weight:700}
        .sev-info{color:#1d4ed8;font-weight:700}
        .sev-healthy{color:#15803d;font-weight:700}
        .empty{color:#6b7280;font-style:italic}
        """;

    public Task WriteAsync(ReportDocument document, string filePath)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"en\">");
        sb.AppendLine("<head>");
        sb.AppendLine("<meta charset=\"utf-8\">");
        sb.AppendLine(FormattableString.Invariant($"<title>{E(document.Title)}</title>"));
        sb.AppendLine("<style>");
        sb.AppendLine(Css);
        sb.AppendLine("</style>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine(FormattableString.Invariant($"<h1>{E(document.Title)}</h1>"));
        sb.AppendLine(FormattableString.Invariant($"<p class=\"meta\">Type: {E(document.ReportType)} &nbsp; Generated: {E(document.GeneratedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))}</p>"));
        if (document.Subtitle.Length > 0) sb.AppendLine(FormattableString.Invariant($"<p class=\"meta\">{E(document.Subtitle)}</p>"));
        if (document.HeaderFields.Count > 0)
        {
            sb.AppendLine("<table>");
            foreach (var (field, value) in document.HeaderFields)
                sb.AppendLine(FormattableString.Invariant($"<tr><th>{E(field)}</th><td>{E(value)}</td></tr>"));
            sb.AppendLine("</table>");
        }
        foreach (var section in document.Sections)
        {
            sb.AppendLine("<section>");
            sb.AppendLine(FormattableString.Invariant($"<h2>{E(section.Title)}</h2>"));
            if (!string.IsNullOrEmpty(section.Summary)) sb.AppendLine(FormattableString.Invariant($"<p>{E(section.Summary)}</p>"));
            foreach (var table in section.Tables)
            {
                sb.AppendLine(FormattableString.Invariant($"<h3>{E(table.Title)} ({table.Rows.Count} rows)</h3>"));
                sb.AppendLine("<table>");
                sb.AppendLine("<thead><tr>");
                foreach (var column in table.Columns) sb.AppendLine(FormattableString.Invariant($"<th>{E(column)}</th>"));
                sb.AppendLine("</tr></thead>");
                sb.AppendLine("<tbody>");
                if (table.Rows.Count == 0)
                    sb.AppendLine(FormattableString.Invariant($"<tr><td class=\"empty\" colspan=\"{Math.Max(table.Columns.Count, 1)}\">No rows</td></tr>"));
                foreach (var row in table.Rows)
                {
                    sb.AppendLine("<tr>");
                    for (var c = 0; c < row.Count; c++)
                    {
                        var cls = c < table.Columns.Count ? SeverityClass(table.Columns[c], row[c]) : string.Empty;
                        sb.AppendLine(cls.Length > 0 ? $"<td class=\"{cls}\">{E(row[c])}</td>" : $"<td>{E(row[c])}</td>");
                    }
                    sb.AppendLine("</tr>");
                }
                sb.AppendLine("</tbody>");
                sb.AppendLine("</table>");
            }
            sb.AppendLine("</section>");
        }
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");
        File.WriteAllText(filePath, sb.ToString());
        return Task.CompletedTask;
    }

    /// <summary>Severity cells (Findings/Events tables) get a color class; every other cell is plain.</summary>
    private static string SeverityClass(string column, string value) =>
        column == "Severity" ? value switch
        {
            "Critical" => "sev-critical",
            "Warning" => "sev-warning",
            "Informational" => "sev-info",
            "Healthy" => "sev-healthy",
            _ => string.Empty
        } : string.Empty;

    /// <summary>Every user-controlled string goes through here before it reaches the output.</summary>
    private static string E(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);
}
