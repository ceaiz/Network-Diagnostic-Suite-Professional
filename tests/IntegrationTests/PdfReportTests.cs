using System.Text;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Reporting;
using NetworkDiagnostic.Reporting.Writers;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Xunit;

namespace IntegrationTests;

/// <summary>PdfReportWriter (v2.0.0): valid multi-page PDF output, shaded/repeated
/// table headers, graceful handling of empty tables and very long strings, and
/// registration of the "pdf" format in ReportService.Render alongside the
/// existing json/txt/html/xlsx writers. The representative document mirrors the
/// Uptime report (ReportService.BuildUptimeAsync) because writers consume the
/// common ReportDocument model, so PDF must work for every report type.</summary>
public sealed class PdfReportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-pdf-" + Guid.NewGuid().ToString("N"));

    public PdfReportTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    /// <summary>Uptime-style document: header key/value summary plus an availability
    /// table (same shape BuildUptimeAsync produces), a wide ping table, and a
    /// section with no tables at all.</summary>
    private static ReportDocument SampleDocument()
    {
        var doc = new ReportDocument
        {
            ReportType = "Uptime",
            Title = "Uptime test report",
            Subtitle = "Availability across all stored monitoring sessions",
            GeneratedAt = new DateTimeOffset(2026, 11, 16, 9, 30, 0, TimeSpan.Zero)
        };
        doc.HeaderFields.Add(("Monitoring sessions", "3"));
        doc.HeaderFields.Add(("Samples", "120"));
        doc.HeaderFields.Add(("Covered period", "2026-11-01 00:00 to 2026-11-16 09:30"));
        doc.HeaderFields.Add(("Internet availability", "99.50%"));
        doc.HeaderFields.Add(("Outages", "1"));
        doc.HeaderFields.Add(("Longest outage", "00:05:00"));
        doc.Sections.Add(new ReportSectionData("Availability", null,
        [
            new ReportTable("Availability by probe",
                ["Probe", "Availability"],
                [
                    new List<string> { "Internet", "99.50%" },
                    new List<string> { "Gateway", "100.00%" },
                    new List<string> { "DNS", "98.25%" },
                    new List<string> { "HTTP", "97.00%" },
                    new List<string> { "Average latency", "42.5 ms" },
                    new List<string> { "Average packet loss", "0.50%" }
                ])
        ]));
        doc.Sections.Add(new ReportSectionData("Ping", "Ping statistics for the monitored targets.",
        [
            new ReportTable("Ping statistics",
                ["Target", "Sent", "Received", "Loss %", "Min", "Avg", "Median", "Max", "Jitter", "StdDev"],
                [
                    new List<string> { "1.1.1.1", "120", "119", "0.8", "9.00 ms", "12.50 ms", "12.00 ms", "40.00 ms", "1.20 ms", "2.10 ms" },
                    new List<string> { "8.8.8.8", "120", "120", "0.0", "15.00 ms", "18.25 ms", "18.00 ms", "35.00 ms", "0.90 ms", "1.80 ms" }
                ])
        ]));
        doc.Sections.Add(new ReportSectionData("Notes", "No further measurements were recorded.", []));
        return doc;
    }

    private static int PageCount(string path)
    {
        using var pdf = PdfReader.Open(path, PdfDocumentOpenMode.Import);
        return pdf.PageCount;
    }

    private static async Task AssertValidPdfAsync(string path, int minBytes = 0)
    {
        Assert.True(File.Exists(path), $"PDF file was not created: {path}");
        var bytes = await File.ReadAllBytesAsync(path);
        Assert.True(bytes.Length > minBytes, $"PDF was only {bytes.Length} bytes.");
        Assert.Equal("%PDF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.True(PageCount(path) >= 1, "PDF must contain at least one page.");
    }

    [Fact]
    public void Extension_IsPdf() => Assert.Equal("pdf", new PdfReportWriter().Extension);

    [Fact]
    public async Task WriteAsync_ProducesValidPdf()
    {
        var path = Path.Combine(_root, "uptime.pdf");
        await new PdfReportWriter().WriteAsync(SampleDocument(), path);

        await AssertValidPdfAsync(path, minBytes: 2048);
    }

    [Fact]
    public async Task WriteAsync_LongTable_SpansMultiplePages()
    {
        var doc = new ReportDocument { ReportType = "Monitoring", Title = "Long monitoring report" };
        var rows = new List<IReadOnlyList<string>>();
        for (var i = 0; i < 150; i++)
            rows.Add(new List<string>
            {
                $"2026-11-16 09:{i % 60:00}:00", "1.1.1.1", $"{10 + i % 7}.00 ms", i % 25 == 0 ? "Down" : "Up"
            });
        doc.Sections.Add(new ReportSectionData("Sample history", null,
            [new ReportTable("Monitoring samples", ["Time", "Target", "Latency", "State"], rows)]));
        var path = Path.Combine(_root, "long.pdf");

        await new PdfReportWriter().WriteAsync(doc, path);

        await AssertValidPdfAsync(path, minBytes: 2048);
        Assert.True(PageCount(path) >= 2, $"150-row table should span pages, got {PageCount(path)}.");
    }

    [Fact]
    public async Task WriteAsync_EmptyTableAndVeryLongStrings_DoesNotThrow()
    {
        var doc = new ReportDocument { ReportType = "Technical", Title = "Edge case report" };
        doc.HeaderFields.Add(("Note", new string('n', 900)));
        doc.Sections.Add(new ReportSectionData("Empty table", null,
            [new ReportTable("Nothing measured", ["A", "B"], [])]));
        doc.Sections.Add(new ReportSectionData("Long strings", string.Join(' ', Enumerable.Repeat("latency", 400)),
        [
            new ReportTable("Stress",
                ["Single token", "Prose", "Empty"],
                [
                    new List<string> { new string('x', 5000), string.Join(' ', Enumerable.Repeat("packet", 600)), "" },
                    new List<string> { "short", "also short", "-" }
                ])
        ]));
        doc.Sections.Add(new ReportSectionData("Bare section", null, []));
        var path = Path.Combine(_root, "edge.pdf");

        var exception = await Record.ExceptionAsync(() => new PdfReportWriter().WriteAsync(doc, path));

        Assert.Null(exception);
        await AssertValidPdfAsync(path);
    }

    [Fact]
    public async Task WriteAsync_EmptyDocument_ProducesValidPdf()
    {
        var doc = new ReportDocument { ReportType = "Technical", Title = "Empty report" };
        var path = Path.Combine(_root, "empty.pdf");

        await new PdfReportWriter().WriteAsync(doc, path);

        await AssertValidPdfAsync(path);
    }

    [Fact]
    public async Task ReportService_Render_IncludesPdfAlongsideExistingFormats()
    {
        var service = new ReportService(new NullSessionStore());
        var outDir = Path.Combine(_root, "rendered");

        var generated = await ReportService.RenderAsync(SampleDocument(), outDir);

        // The pdf format is exposed through the same Render lookup as every other format.
        foreach (var format in new[] { "json", "txt", "html", "xlsx", "pdf" })
        {
            var file = Assert.Single(generated, g => g.Format == format);
            Assert.True(File.Exists(file.FilePath), $"{format} report was not written.");
        }
        var pdf = Assert.Single(generated, g => g.Format == "pdf");
        Assert.EndsWith(".pdf", pdf.FilePath);
        Assert.True(new FileInfo(pdf.FilePath).Length > 2048, "Rendered PDF was unexpectedly small.");
        Assert.True(PageCount(pdf.FilePath) >= 1);
    }

    /// <summary>Render never touches the session store, so a no-op store is enough.</summary>
    private sealed class NullSessionStore : ISessionStore
    {
        public Task<long> CreateSessionAsync(string name, string type, string? notes) => Task.FromResult(0L);
        public Task CompleteSessionAsync(long sessionId, int? qualityScore, string? notes) => Task.CompletedTask;
        public Task<IReadOnlyList<SessionSummary>> ListSessionsAsync(SessionFilter filter) =>
            Task.FromResult<IReadOnlyList<SessionSummary>>([]);
        public Task<SessionDetail?> GetSessionDetailAsync(long sessionId) => Task.FromResult<SessionDetail?>(null);
        public Task DeleteSessionsAsync(IReadOnlyList<long> sessionIds) => Task.CompletedTask;
        public Task<int> PurgeOlderThanAsync(DateTimeOffset cutoff) => Task.FromResult(0);
        public Task<string> ExportSessionAsync(long sessionId, string filePath) => Task.FromResult(filePath);
        public Task<long> ImportSessionAsync(string filePath) => Task.FromResult(0L);
        public Task<string> BackupDatabaseAsync(string destinationPath) => Task.FromResult(destinationPath);
    }
}
