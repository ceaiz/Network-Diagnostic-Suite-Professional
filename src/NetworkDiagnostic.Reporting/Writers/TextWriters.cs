using System.Globalization;
using System.Text;
using System.Text.Json;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Reporting.Writers;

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
        sb.AppendLine(FormattableString.Invariant($"Type: {document.ReportType}    Generated: {document.GeneratedAt:yyyy-MM-dd HH:mm:ss}"));
        if (document.Subtitle.Length > 0) sb.AppendLine(document.Subtitle);
        foreach (var (field, value) in document.HeaderFields) sb.AppendLine(FormattableString.Invariant($"{field}: {value}"));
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
                sb.AppendLine(FormattableString.Invariant($"[{table.Title}]  ({table.Rows.Count} rows)"));
                foreach (var row in table.Rows)
                    sb.AppendLine("  - " + string.Join(" | ", row));
            }
        }
        File.WriteAllText(filePath, sb.ToString());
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
