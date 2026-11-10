using NetworkDiagnostic.Reporting;
using NetworkDiagnostic.Reporting.Writers;
using Xunit;

namespace IntegrationTests;

/// <summary>HtmlReportWriter: self-contained HTML, escaped values, severity coloring.</summary>
public sealed class HtmlReportWriterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-html-" + Guid.NewGuid().ToString("N"));

    public HtmlReportWriterTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private static ReportDocument SampleDocument()
    {
        var doc = new ReportDocument
        {
            ReportType = "Technical",
            Title = "Test <b>report</b>",
            Subtitle = "Sub & title"
        };
        doc.HeaderFields.Add(("Quality score", "88/100"));
        doc.HeaderFields.Add(("Note", "a & b"));
        doc.Sections.Add(new ReportSectionData("Analysis findings", "Facts <i>summary</i>",
        [
            new ReportTable("Analysis findings",
                ["Severity", "Finding", "Evidence", "Possible cause", "Confidence", "Recommendation"],
                [
                    new List<string> { "Critical", "Packet loss <high>", "Loss 42%", "Congestion?", "80%", "Investigate" },
                    new List<string> { "Warning", "Latency spike", "Avg 120 ms", "Route change?", "60%", "Re-test" },
                    new List<string> { "Healthy", "DNS fast", "Avg 5 ms", "-", "95%", "-" }
                ])
        ]));
        doc.Sections.Add(new ReportSectionData("Empty section", "Nothing measured here.", []));
        return doc;
    }

    [Fact]
    public void Extension_IsHtml() => Assert.Equal("html", new HtmlReportWriter().Extension);

    [Fact]
    public async Task WriteAsync_ProducesSelfContainedHtmlWithTables()
    {
        var path = Path.Combine(_root, "report.html");
        await new HtmlReportWriter().WriteAsync(SampleDocument(), path);

        var html = await File.ReadAllTextAsync(path);
        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.Contains("<meta charset=\"utf-8\">", html);
        Assert.Contains("<style>", html);
        Assert.Contains("Analysis findings", html);
        Assert.Contains("<table>", html);
        Assert.Contains("Packet loss", html);
        Assert.Contains("sev-critical", html);
        Assert.Contains("sev-warning", html);
        Assert.Contains("sev-healthy", html);
        Assert.Contains("Empty section", html);
        Assert.Contains("</html>", html);
    }

    [Fact]
    public async Task WriteAsync_EscapesUserControlledStrings()
    {
        var path = Path.Combine(_root, "escaped.html");
        await new HtmlReportWriter().WriteAsync(SampleDocument(), path);

        var html = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("<b>report</b>", html);
        Assert.DoesNotContain("<i>summary</i>", html);
        Assert.DoesNotContain("Packet loss <high>", html);
        Assert.Contains("&lt;b&gt;report&lt;/b&gt;", html);
        Assert.Contains("&lt;i&gt;summary&lt;/i&gt;", html);
        Assert.Contains("Packet loss &lt;high&gt;", html);
        Assert.Contains("a &amp; b", html);
    }

    [Fact]
    public async Task WriteAsync_EmptyDocument_RendersWithoutTables()
    {
        var doc = new ReportDocument { ReportType = "Technical", Title = "Empty report" };
        var path = Path.Combine(_root, "empty.html");
        await new HtmlReportWriter().WriteAsync(doc, path);

        var html = await File.ReadAllTextAsync(path);
        Assert.Contains("Empty report", html);
        Assert.DoesNotContain("<table>", html);
        Assert.Contains("</html>", html);
    }
}
