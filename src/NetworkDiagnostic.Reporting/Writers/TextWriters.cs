using System.Text;
using System.Text.Json;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Reporting.Writers;

public sealed class CsvReportWriter : IReportWriter
{
    public string Extension => "csv";

    public Task WriteAsync(ReportDocument document, string filePath)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# " + document.Title + " | " + document.ReportType + " | generated " + document.GeneratedAt.ToString("yyyy-MM-dd HH:mm:ss"));
        foreach (var (field, value) in document.HeaderFields)
            sb.AppendLine("# " + Escape(field) + "," + Escape(value));
        foreach (var section in document.Sections)
            foreach (var table in section.Tables)
            {
                sb.AppendLine();
                sb.AppendLine(string.Join(",", new[] { "Section", "Table" }.Concat(table.Columns).Select(Escape)));
                foreach (var row in table.Rows)
                    sb.AppendLine(string.Join(",", new[] { section.Title, table.Title }.Concat(row).Select(Escape)));
            }
        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(true));
        return Task.CompletedTask;
    }

    private static string Escape(string v) => "\"" + v.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\"";
}

public sealed class JsonReportWriter : IReportWriter
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public string Extension => "json";

    public Task WriteAsync(ReportDocument document, string filePath)
    {
        var payload = new
        {
            reportType = document.ReportType,
            title = document.Title,
            subtitle = document.Subtitle,
            generatedAt = document.GeneratedAt,
            header = document.HeaderFields.Select(h => new { field = h.Field, value = h.Value }),
            sections = document.Sections.Select(s => new
            {
                title = s.Title,
                summary = s.Summary,
                tables = s.Tables.Select(t => new
                {
                    title = t.Title,
                    columns = t.Columns,
                    rows = t.Rows
                })
            })
        };
        File.WriteAllText(filePath, JsonSerializer.Serialize(payload, Options));
        return Task.CompletedTask;
    }
}

public sealed class TxtReportWriter : IReportWriter
{
    public string Extension => "txt";

    public Task WriteAsync(ReportDocument document, string filePath)
    {
        var sb = new StringBuilder();
        sb.AppendLine(document.Title.ToUpperInvariant());
        sb.AppendLine(new string('=', Math.Max(document.Title.Length, 40)));
        sb.AppendLine($"Type: {document.ReportType}    Generated: {document.GeneratedAt:yyyy-MM-dd HH:mm:ss}");
        if (document.Subtitle.Length > 0) sb.AppendLine(document.Subtitle);
        foreach (var (field, value) in document.HeaderFields) sb.AppendLine($"{field}: {value}");
        foreach (var section in document.Sections)
        {
            sb.AppendLine();
            sb.AppendLine(new string('=', 72));
            sb.AppendLine(section.Title.ToUpperInvariant());
            sb.AppendLine(new string('-', 72));
            if (!string.IsNullOrEmpty(section.Summary)) sb.AppendLine(section.Summary);
            foreach (var table in section.Tables)
            {
                sb.AppendLine();
                sb.AppendLine($"[{table.Title}]  ({table.Rows.Count} rows)");
                foreach (var row in table.Rows)
                    sb.AppendLine("  - " + string.Join(" | ", row));
            }
        }
        File.WriteAllText(filePath, sb.ToString());
        return Task.CompletedTask;
    }
}

public sealed class HtmlReportWriter : IReportWriter
{
    public string Extension => "html";

    public Task WriteAsync(ReportDocument document, string filePath)
    {
        static string E(string? v) => System.Net.WebUtility.HtmlEncode(v ?? string.Empty);
        var sb = new StringBuilder();
        sb.Append("""
            <!doctype html><html lang="en"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Network report</title><style>
            body{font:14px/1.55 system-ui,sans-serif;max-width:1150px;margin:28px auto;padding:0 16px;color:#182333;background:#f6f8fb}
            h1{color:#12395c}h2{color:#1c5d87;margin-top:34px;border-bottom:2px solid #dbe5ee;padding-bottom:6px}
            .meta{color:#5d7285}.card{display:inline-block;background:#fff;border:1px solid #dbe5ee;border-radius:10px;padding:10px 16px;margin:4px 6px 12px 0}
            table{width:100%;border-collapse:collapse;background:#fff;margin:10px 0 24px;font-size:13px}
            th{background:#e8eff6;text-align:left}th,td{padding:7px 9px;border-bottom:1px solid #e6ecf2;vertical-align:top;overflow-wrap:anywhere}
            tr.Critical td:first-child,tr.Warning td:first-child{font-weight:600}
            img{max-width:100%;border:1px solid #dbe5ee;border-radius:8px;background:#fff}
            </style></head><body>
            """);
        sb.Append($"<h1>{E(document.Title)}</h1>");
        sb.Append($"<p class=\"meta\">{E(document.ReportType)} · Generated {E(document.GeneratedAt.ToString("yyyy-MM-dd HH:mm:ss"))}");
        if (document.Subtitle.Length > 0) sb.Append($" · {E(document.Subtitle)}");
        sb.Append("</p>");
        foreach (var (field, value) in document.HeaderFields) sb.Append($"<span class=\"card\"><b>{E(field)}:</b> {E(value)}</span>");
        foreach (var section in document.Sections)
        {
            sb.Append($"<h2>{E(section.Title)}</h2>");
            if (!string.IsNullOrEmpty(section.Summary)) sb.Append($"<p class=\"meta\">{E(section.Summary)}</p>");
            foreach (var table in section.Tables)
            {
                sb.Append($"<h3>{E(table.Title)}</h3><table><thead><tr>");
                foreach (var col in table.Columns) sb.Append($"<th>{E(col)}</th>");
                sb.Append("</tr></thead><tbody>");
                foreach (var row in table.Rows)
                {
                    sb.Append("<tr>");
                    foreach (var cell in row) sb.Append($"<td>{E(cell)}</td>");
                    sb.Append("</tr>");
                }
                sb.Append("</tbody></table>");
            }
        }
        for (var i = 0; i < document.ChartImages.Count; i++)
            sb.Append($"<p><img src=\"chart_{i + 1}.png\" alt=\"Chart {i + 1}\"></p>");
        sb.Append("</body></html>");
        File.WriteAllText(filePath, sb.ToString());
        for (var i = 0; i < document.ChartImages.Count; i++)
            File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(filePath)!, $"chart_{i + 1}.png"), document.ChartImages[i]);
        return Task.CompletedTask;
    }
}

public sealed class XlsxReportWriter : IReportWriter
{
    public string Extension => "xlsx";

    public Task WriteAsync(ReportDocument document, string filePath)
    {
        using var workbook = new ClosedXML.Excel.XLWorkbook();
        var summary = workbook.Worksheets.Add("Summary");
        summary.Cell(1, 1).Value = document.Title;
        summary.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(15);
        summary.Cell(2, 1).Value = $"{document.ReportType} — generated {document.GeneratedAt:yyyy-MM-dd HH:mm:ss}";
        var r = 4;
        foreach (var (field, value) in document.HeaderFields)
        {
            summary.Cell(r, 1).Value = field;
            summary.Cell(r, 2).Value = value;
            summary.Cell(r, 1).Style.Font.SetBold();
            r++;
        }
        foreach (var section in document.Sections)
        {
            var sheetIndex = 1;
            foreach (var table in section.Tables)
            {
                var ws = workbook.Worksheets.Add(SanitizeSheetName($"{section.Title} {sheetIndex++}"));
                ws.Cell(1, 1).Value = table.Title;
                ws.Cell(1, 1).Style.Font.SetBold();
                for (var c = 0; c < table.Columns.Count; c++)
                {
                    ws.Cell(2, c + 1).Value = table.Columns[c];
                    ws.Cell(2, c + 1).Style.Font.SetBold();
                    ws.Cell(2, c + 1).Style.Fill.SetBackgroundColor(ClosedXML.Excel.XLColor.LightBlue);
                }
                for (var i = 0; i < table.Rows.Count; i++)
                for (var c = 0; c < table.Rows[i].Count; c++)
                    ws.Cell(i + 3, c + 1).Value = table.Rows[i][c];
                ws.SheetView.FreezeRows(2);
                ws.Columns().AdjustToContents(3, 60);
            }
        }
        workbook.SaveAs(filePath);
        return Task.CompletedTask;
    }

    private static string SanitizeSheetName(string name)
    {
        var invalid = new[] { ':', '\\', '/', '?', '*', '[', ']' };
        var clean = string.Join("", name.Split(invalid, StringSplitOptions.RemoveEmptyEntries)).Trim();
        return clean.Length > 31 ? clean[..31] : string.IsNullOrEmpty(clean) ? "Sheet" : clean;
    }
}
