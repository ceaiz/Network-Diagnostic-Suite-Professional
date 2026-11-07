using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace NetworkDiagnostic.Reporting.Writers;

/// <summary>Professional PDF layout via QuestPDF (community license configured at startup).</summary>
public sealed class PdfReportWriter : IReportWriter
{
    public string Extension => "pdf";

    static PdfReportWriter()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public Task WriteAsync(ReportDocument document, string filePath)
    {
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(32);
                page.DefaultTextStyle(t => t.FontSize(9.5f));

                page.Header().Column(column =>
                {
                    column.Item().Text(document.Title).FontSize(19).Bold().FontColor("#12395C");
                    column.Item().Text($"{document.ReportType} · generated {document.GeneratedAt:yyyy-MM-dd HH:mm:ss}")
                        .FontSize(9).FontColor("#5D7285");
                    if (document.Subtitle.Length > 0)
                        column.Item().Text(document.Subtitle).FontSize(9).FontColor("#5D7285");
                    column.Item().PaddingTop(6).LineHorizontal(1).LineColor("#1C5D87");
                });

                page.Content().PaddingVertical(10).Column(column =>
                {
                    column.Spacing(12);

                    if (document.HeaderFields.Count > 0)
                    {
                        column.Item().Grid(grid =>
                        {
                            grid.Columns(2);
                            foreach (var (field, value) in document.HeaderFields)
                            {
                                grid.Item().Text(t =>
                                {
                                    t.Span(field + ": ").SemiBold();
                                    t.Span(value);
                                });
                            }
                        });
                    }

                    var chartIndex = 0;
                    foreach (var section in document.Sections)
                    {
                        column.Item().PaddingTop(4).Text(section.Title).FontSize(13).Bold().FontColor("#1C5D87");
                        if (!string.IsNullOrEmpty(section.Summary))
                            column.Item().Text(section.Summary).FontColor("#5D7285");
                        foreach (var table in section.Tables)
                            RenderTable(column, table);
                        if (chartIndex < document.ChartImages.Count)
                        {
                            column.Item().PaddingTop(6).Image(document.ChartImages[chartIndex++]);
                        }
                    }
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                });
            });
        }).GeneratePdf(filePath);
        return Task.CompletedTask;
    }

    private static void RenderTable(ColumnDescriptor column, ReportTable table)
    {
        column.Item().PaddingTop(6).Text(table.Title).FontSize(10.5f).SemiBold();
        column.Item().Table(t =>
        {
            t.ColumnsDefinition(columns =>
            {
                for (var i = 0; i < table.Columns.Count; i++)
                    columns.RelativeColumn(i == 0 ? 1.4f : 1f);
            });
            t.Header(h =>
            {
                foreach (var col in table.Columns)
                    h.Cell().Background("#E8EFF6").Padding(3).Text(col).SemiBold().FontSize(8.5f);
            });
            foreach (var row in table.Rows)
                foreach (var cell in row)
                    t.Cell().BorderBottom(0.5f).BorderColor("#E6ECF2").Padding(3).Text(cell).FontSize(8.5f);
        });
    }
}
