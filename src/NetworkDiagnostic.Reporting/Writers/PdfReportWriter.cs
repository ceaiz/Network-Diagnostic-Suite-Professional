using System.Reflection;
using System.Text;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace NetworkDiagnostic.Reporting.Writers;

/// <summary>
/// PDF report writer (v2.0.0): renders a <see cref="ReportDocument"/> to a clean
/// multi-page PDF with PDFsharp — title header (title, report type, generated-at,
/// application version), a key/value summary block, section headings, wrapped
/// summary text, and tables with a shaded header row that repeats whenever a
/// table continues on a new page. Page numbers are drawn in the footer of every
/// page once the layout is complete and the page count is known.
/// </summary>
/// <remarks>
/// Fonts: the writer asks PDFsharp for the "Helvetica" family (a standard
/// sans). PDFsharp's Core build ships no fonts, so on non-Windows hosts a
/// minimal <see cref="PdfFontResolver"/> is registered once per process; it
/// serves a metric-compatible system sans (Liberation Sans, DejaVu Sans,
/// Noto Sans or Arial) found in the standard OS font directories and falls
/// back style → regular face → any TrueType font before giving up. On Windows
/// the same resolver finds Arial under the Windows Fonts folder, so no font
/// files are ever deployed with the application.
/// Text handling: every string is sanitized (control characters replaced,
/// unpaired surrogates repaired) and word-wrapped to its column/paragraph
/// width; a single word longer than the available width is hard-split, so
/// long strings wrap instead of overflowing or throwing. A table row taller
/// than one page is drawn in page-sized segments, so no content is lost.
/// </remarks>
public sealed class PdfReportWriter : IReportWriter
{
    public string Extension => "pdf";

    public Task WriteAsync(ReportDocument document, string filePath)
    {
        PdfFontResolver.EnsureRegistered();

        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        using var pdf = new PdfDocument();
        pdf.Info.Title = document.Title;
        pdf.Info.Creator = "Network Diagnostic Suite Professional";
        pdf.Info.Subject = $"{document.ReportType} report";

        var renderer = new Renderer(pdf);
        renderer.Render(document);
        renderer.Finish();
        DrawFooters(pdf, document.Title);
        pdf.Save(filePath);
        return Task.CompletedTask;
    }

    /// <summary>Footers are a second pass: the total page count is only known after layout.</summary>
    private static void DrawFooters(PdfDocument pdf, string title)
    {
        var footerFont = new XFont("Helvetica", 8, XFontStyleEx.Regular);
        var gray = new XSolidBrush(XColor.FromArgb(107, 114, 128));
        var pen = new XPen(XColor.FromArgb(209, 213, 219), 0.5);
        var count = pdf.PageCount;
        for (var i = 0; i < count; i++)
        {
            var page = pdf.Pages[i];
            using var gfx = XGraphics.FromPdfPage(page);
            var width = page.Width.Point;
            var height = page.Height.Point;
            var lineY = height - 42;
            gfx.DrawLine(pen, Renderer.Margin, lineY, width - Renderer.Margin, lineY);
            var label = Renderer.TruncateToWidth(gfx, title, footerFont, width - 2 * Renderer.Margin - 100);
            gfx.DrawString(label, footerFont, gray,
                new XRect(Renderer.Margin, lineY + 4, width - 2 * Renderer.Margin - 100, 12), XStringFormats.TopLeft);
            gfx.DrawString($"Page {i + 1} of {count}", footerFont, gray,
                new XRect(width - Renderer.Margin - 100, lineY + 4, 100, 12), XStringFormats.TopRight);
        }
    }

    /// <summary>Application version shown in the header; the document model carries no version field,
    /// so the Reporting assembly's version (the single source of truth in Directory.Build.props) is used.</summary>
    internal static string AppVersionLabel()
    {
        var assembly = typeof(PdfReportWriter).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = string.IsNullOrWhiteSpace(informational)
            ? assembly.GetName().Version?.ToString(3) ?? "2.0.0"
            : informational.Split('+')[0];
        return $"Network Diagnostic Suite Professional v{version}";
    }

    /// <summary>Single-pass layout engine over PDFsharp pages (A4, 48 pt margins).</summary>
    private sealed class Renderer
    {
        internal const double Margin = 48;
        private const double BottomMargin = 56;
        private const double CellPadX = 4;
        private const double CellPadY = 3;
        private const double CellLineHeight = 11.5;

        private static readonly XBrush GrayBrush = new XSolidBrush(XColor.FromArgb(107, 114, 128));
        private static readonly XBrush HeaderFill = new XSolidBrush(XColor.FromArgb(51, 65, 85));
        private static readonly XBrush AltRowFill = new XSolidBrush(XColor.FromArgb(248, 250, 252));
        private static readonly XPen GridPen = new(XColor.FromArgb(209, 213, 219), 0.5);
        private static readonly XPen RulePen = new(XColor.FromArgb(209, 213, 219), 0.75);

        private readonly PdfDocument _pdf;
        private readonly XFont _titleFont = new("Helvetica", 20, XFontStyleEx.Bold);
        private readonly XFont _subtitleFont = new("Helvetica", 10, XFontStyleEx.Regular);
        private readonly XFont _metaFont = new("Helvetica", 9, XFontStyleEx.Regular);
        private readonly XFont _sectionFont = new("Helvetica", 14, XFontStyleEx.Bold);
        private readonly XFont _tableTitleFont = new("Helvetica", 11, XFontStyleEx.Bold);
        private readonly XFont _bodyFont = new("Helvetica", 10, XFontStyleEx.Regular);
        private readonly XFont _bodyItalicFont = new("Helvetica", 10, XFontStyleEx.Italic);
        private readonly XFont _labelFont = new("Helvetica", 9, XFontStyleEx.Bold);
        private readonly XFont _valueFont = new("Helvetica", 9, XFontStyleEx.Regular);
        private readonly XFont _cellFont = new("Helvetica", 8.5, XFontStyleEx.Regular);
        private readonly XFont _cellItalicFont = new("Helvetica", 8.5, XFontStyleEx.Italic);
        private readonly XFont _cellHeaderFont = new("Helvetica", 8.5, XFontStyleEx.Bold);

        private PdfPage _page;
        private XGraphics _gfx;
        private double _y;
        private double[] _colWidths = [];
        private List<List<string>> _headerLines = [];

        public Renderer(PdfDocument pdf)
        {
            _pdf = pdf;
            _page = _pdf.AddPage();
            _page.Size = PageSize.A4;
            _gfx = XGraphics.FromPdfPage(_page);
            _y = Margin;
        }

        private double PageWidth => _page.Width.Point;
        private double ContentWidth => PageWidth - 2 * Margin;
        private double BottomLimit => _page.Height.Point - BottomMargin;

        public void Finish() => _gfx.Dispose();

        public void Render(ReportDocument document)
        {
            DrawParagraph(document.Title, _titleFont, XBrushes.Black, 25);
            _y += 2;
            DrawParagraph(
                $"Type: {document.ReportType}    Generated: {document.GeneratedAt:yyyy-MM-dd HH:mm:ss}    {AppVersionLabel()}",
                _metaFont, GrayBrush, 13);
            if (!string.IsNullOrWhiteSpace(document.Subtitle))
                DrawParagraph(document.Subtitle, _subtitleFont, GrayBrush, 14);
            _y += 4;
            DrawRule();
            _y += 8;

            DrawHeaderFields(document);

            if (document.Sections.Count == 0)
                DrawParagraph("This report contains no sections.", _bodyItalicFont, GrayBrush, 14);
            foreach (var section in document.Sections)
                DrawSection(section);
        }

        private void DrawHeaderFields(ReportDocument document)
        {
            if (document.HeaderFields.Count == 0) return;
            const double labelWidth = 150;
            foreach (var (field, value) in document.HeaderFields)
            {
                var lines = Wrap(value, _valueFont, ContentWidth - labelWidth);
                var label = TruncateToWidth(_gfx, field, _labelFont, labelWidth - 8);
                for (var i = 0; i < lines.Count; i++)
                {
                    EnsureSpace(13);
                    if (i == 0) DrawLine(label, _labelFont, XBrushes.Black, Margin, _y, labelWidth - 8, 13);
                    DrawLine(lines[i], _valueFont, XBrushes.Black, Margin + labelWidth, _y, ContentWidth - labelWidth, 13);
                    _y += 13;
                }
            }
            _y += 4;
            DrawRule();
            _y += 8;
        }

        private void DrawSection(ReportSectionData section)
        {
            EnsureSpace(24);
            DrawParagraph(section.Title, _sectionFont, XBrushes.Black, 19);
            DrawRule();
            _y += 6;
            var hasSummary = !string.IsNullOrWhiteSpace(section.Summary);
            if (hasSummary)
            {
                DrawParagraph(section.Summary!, _bodyFont, XBrushes.Black, 14);
                _y += 4;
            }
            foreach (var table in section.Tables)
                DrawTable(table);
            if (!hasSummary && section.Tables.Count == 0)
                DrawParagraph("No data.", _bodyItalicFont, GrayBrush, 14);
            _y += 6;
        }

        private void DrawTable(ReportTable table)
        {
            DrawParagraph($"{table.Title} ({table.Rows.Count} rows)", _tableTitleFont, XBrushes.Black, 15);
            _y += 2;
            if (table.Columns.Count == 0)
            {
                DrawParagraph("No data.", _bodyItalicFont, GrayBrush, 14);
                _y += 6;
                return;
            }

            _colWidths = ComputeWidths(table);
            _headerLines = table.Columns
                .Select((column, i) => Wrap(column, _cellHeaderFont, _colWidths[i] - 2 * CellPadX))
                .ToList();
            var headerHeight = _headerLines.Max(lines => lines.Count) * CellLineHeight + 2 * CellPadY;
            // Keep the header with at least one line of content instead of orphaning it at a page foot.
            EnsureSpace(headerHeight + CellLineHeight + 2 * CellPadY);
            DrawTableHeader();

            if (table.Rows.Count == 0)
            {
                var height = CellLineHeight + 2 * CellPadY;
                EnsureSpace(height);
                _gfx.DrawRectangle(GridPen, Margin, _y, ContentWidth, height);
                DrawLine("No rows", _cellItalicFont, GrayBrush, Margin + CellPadX, _y + CellPadY,
                    ContentWidth - 2 * CellPadX, CellLineHeight);
                _y += height;
            }
            else
            {
                var alt = false;
                foreach (var row in table.Rows)
                {
                    var cellLines = new List<List<string>>(table.Columns.Count);
                    for (var c = 0; c < table.Columns.Count; c++)
                    {
                        var text = c < row.Count ? row[c] : string.Empty;
                        cellLines.Add(Wrap(text, _cellFont, _colWidths[c] - 2 * CellPadX));
                    }
                    DrawDataRow(cellLines, alt);
                    alt = !alt;
                }
            }
            _y += 8;
        }

        /// <summary>Shaded header row; redrawn at the top of every page a table spans.</summary>
        private void DrawTableHeader()
        {
            var height = _headerLines.Max(lines => lines.Count) * CellLineHeight + 2 * CellPadY;
            EnsureSpace(height);
            _gfx.DrawRectangle(HeaderFill, Margin, _y, ContentWidth, height);
            var x = Margin;
            for (var c = 0; c < _headerLines.Count; c++)
            {
                var w = _colWidths[c];
                _gfx.DrawRectangle(GridPen, x, _y, w, height);
                for (var j = 0; j < _headerLines[c].Count; j++)
                    DrawLine(_headerLines[c][j], _cellHeaderFont, XBrushes.White,
                        x + CellPadX, _y + CellPadY + j * CellLineHeight, w - 2 * CellPadX, CellLineHeight);
                x += w;
            }
            _y += height;
        }

        /// <summary>Draws one logical row, splitting it into page-sized segments when it is
        /// taller than the space left on the page (very long cell text); the table header
        /// row is repeated after every page break.</summary>
        private void DrawDataRow(List<List<string>> cellLines, bool alt)
        {
            var offsets = new int[cellLines.Count];
            while (true)
            {
                var remaining = 0;
                for (var c = 0; c < cellLines.Count; c++)
                    remaining = Math.Max(remaining, cellLines[c].Count - offsets[c]);
                if (remaining == 0) break;

                var fits = (int)Math.Floor((BottomLimit - _y - 2 * CellPadY) / CellLineHeight);
                if (fits < 1)
                {
                    NewPage();
                    DrawTableHeader();
                    continue;
                }
                var take = Math.Min(fits, remaining);
                var segHeight = take * CellLineHeight + 2 * CellPadY;
                if (alt) _gfx.DrawRectangle(AltRowFill, Margin, _y, ContentWidth, segHeight);
                var x = Margin;
                for (var c = 0; c < cellLines.Count; c++)
                {
                    var w = _colWidths[c];
                    _gfx.DrawRectangle(GridPen, x, _y, w, segHeight);
                    for (var j = 0; j < take && offsets[c] + j < cellLines[c].Count; j++)
                        DrawLine(cellLines[c][offsets[c] + j], _cellFont, XBrushes.Black,
                            x + CellPadX, _y + CellPadY + j * CellLineHeight, w - 2 * CellPadX, CellLineHeight);
                    x += w;
                }
                _y += segHeight;
                for (var c = 0; c < cellLines.Count; c++) offsets[c] += take;
                if (remaining - take > 0)
                {
                    NewPage();
                    DrawTableHeader();
                }
            }
        }

        /// <summary>Column widths proportional to the longest content (capped), with a readable minimum.</summary>
        private double[] ComputeWidths(ReportTable table)
        {
            var cols = table.Columns.Count;
            var weights = new double[cols];
            for (var c = 0; c < cols; c++)
            {
                var longest = table.Columns[c]?.Length ?? 0;
                foreach (var row in table.Rows)
                    if (c < row.Count)
                        longest = Math.Max(longest, Math.Min(row[c]?.Length ?? 0, 60));
                weights[c] = Math.Clamp(longest, 4, 60);
            }
            var total = weights.Sum();
            var widths = weights.Select(w => ContentWidth * w / total).ToArray();
            for (var c = 0; c < cols; c++) widths[c] = Math.Max(widths[c], 34);
            var sum = widths.Sum();
            for (var c = 0; c < cols; c++) widths[c] *= ContentWidth / sum;
            return widths;
        }

        private void DrawParagraph(string text, XFont font, XBrush brush, double lineHeight)
        {
            foreach (var line in Wrap(text, font, ContentWidth))
            {
                EnsureSpace(lineHeight);
                DrawLine(line, font, brush, Margin, _y, ContentWidth, lineHeight);
                _y += lineHeight;
            }
        }

        private void DrawLine(string text, XFont font, XBrush brush, double x, double y, double width, double height)
        {
            if (text.Length == 0) return;
            _gfx.DrawString(text, font, brush, new XRect(x, y, width, height), XStringFormats.TopLeft);
        }

        private void DrawRule() => _gfx.DrawLine(RulePen, Margin, _y, Margin + ContentWidth, _y);

        private void EnsureSpace(double height)
        {
            if (_y + height > BottomLimit) NewPage();
        }

        private void NewPage()
        {
            _gfx.Dispose();
            _page = _pdf.AddPage();
            _page.Size = PageSize.A4;
            _gfx = XGraphics.FromPdfPage(_page);
            _y = Margin;
        }

        /// <summary>Greedy word wrap measured with the real font; over-long words are hard-split
        /// (binary search for the longest fitting prefix) so nothing can overflow its box.</summary>
        private List<string> Wrap(string? text, XFont font, double width)
        {
            var result = new List<string>();
            var clean = Sanitize(text);
            if (width < 10) width = 10;
            foreach (var paragraph in clean.Split('\n'))
            {
                var before = result.Count;
                if (string.IsNullOrWhiteSpace(paragraph))
                {
                    result.Add(string.Empty);
                    continue;
                }
                var current = string.Empty;
                foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var candidate = current.Length == 0 ? word : current + " " + word;
                    if (_gfx.MeasureString(candidate, font).Width <= width)
                    {
                        current = candidate;
                        continue;
                    }
                    if (current.Length > 0)
                    {
                        result.Add(current);
                        current = string.Empty;
                    }
                    if (_gfx.MeasureString(word, font).Width <= width)
                    {
                        current = word;
                        continue;
                    }
                    var rest = word;
                    while (rest.Length > 0)
                    {
                        var take = FitPrefix(rest, font, width);
                        var chunk = rest[..take];
                        rest = rest[take..];
                        if (rest.Length == 0) current = chunk;
                        else result.Add(chunk);
                    }
                }
                if (current.Length > 0) result.Add(current);
                if (result.Count == before) result.Add(string.Empty);
            }
            return result;
        }

        private int FitPrefix(string text, XFont font, double width)
        {
            if (_gfx.MeasureString(text, font).Width <= width) return text.Length;
            var lo = 1;
            var hi = text.Length;
            while (lo < hi)
            {
                var mid = (lo + hi + 1) / 2;
                if (_gfx.MeasureString(text[..mid], font).Width <= width) lo = mid;
                else hi = mid - 1;
            }
            // Never split a surrogate pair across lines.
            if (lo < text.Length && lo > 1 && char.IsHighSurrogate(text[lo - 1])) lo--;
            return Math.Max(lo, 1);
        }

        internal static string TruncateToWidth(XGraphics gfx, string? text, XFont font, double width)
        {
            var clean = Sanitize(text).Replace('\n', ' ');
            if (clean.Length == 0 || gfx.MeasureString(clean, font).Width <= width) return clean;
            const string ellipsis = "...";
            var lo = 0;
            var hi = clean.Length;
            while (lo < hi)
            {
                var mid = (lo + hi + 1) / 2;
                if (gfx.MeasureString(clean[..mid] + ellipsis, font).Width <= width) lo = mid;
                else hi = mid - 1;
            }
            return clean[..lo] + ellipsis;
        }

        /// <summary>Control characters become spaces (newlines are kept as paragraph breaks),
        /// tabs become spaces, and unpaired surrogates are repaired — PDFsharp must never
        /// receive a string it cannot measure or encode.</summary>
        internal static string Sanitize(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '\r')
                {
                    if (i + 1 >= text.Length || text[i + 1] != '\n') sb.Append('\n');
                }
                else if (c == '\n') sb.Append('\n');
                else if (c == '\t') sb.Append(' ');
                else if (char.IsControl(c)) sb.Append(' ');
                else if (char.IsHighSurrogate(c))
                {
                    if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    {
                        sb.Append(c);
                        sb.Append(text[++i]);
                    }
                    else sb.Append('?');
                }
                else if (char.IsLowSurrogate(c)) sb.Append('?');
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }
}

/// <summary>
/// Minimal <see cref="IFontResolver"/> for PDFsharp's Core build, which bundles no
/// fonts: every requested face (the writer only asks for Helvetica regular/bold/
/// italic/bold-italic) is served from the first metric-compatible system sans
/// found in the standard font directories — Liberation Sans, DejaVu Sans,
/// Noto Sans, then Arial (Windows Fonts folder included). A styled face with no
/// matching file falls back to the regular face, and the regular face falls
/// back to any TrueType font present, so PDF export only fails on a host with
/// no TrueType fonts at all. Resolved paths and font bytes are cached for the
/// process; registration is idempotent and leaves a host-installed resolver alone.
/// </summary>
internal sealed class PdfFontResolver : IFontResolver
{
    private const string RegularFace = "NdspSans-Regular";
    private const string BoldFace = "NdspSans-Bold";
    private const string ItalicFace = "NdspSans-Italic";
    private const string BoldItalicFace = "NdspSans-BoldItalic";

    private static readonly object Gate = new();
    private static bool _registered;
    private readonly Dictionary<string, byte[]> _bytesCache = [];
    private readonly Dictionary<string, string?> _pathCache = [];

    public string DefaultFontName => "Helvetica";

    public static void EnsureRegistered()
    {
        lock (Gate)
        {
            if (_registered) return;
            _registered = true;
            try
            {
                if (GlobalFontSettings.FontResolver is null)
                    GlobalFontSettings.FontResolver = new PdfFontResolver();
            }
            catch (InvalidOperationException)
            {
                // A resolver was already installed by the host application; keep using it.
            }
        }
    }

    public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic) =>
        new((isBold, isItalic) switch
        {
            (true, true) => BoldItalicFace,
            (true, false) => BoldFace,
            (false, true) => ItalicFace,
            _ => RegularFace
        });

    public byte[] GetFont(string faceName)
    {
        lock (_bytesCache)
        {
            if (_bytesCache.TryGetValue(faceName, out var cached)) return cached;
            var path = ResolvePath(faceName)
                ?? throw new InvalidOperationException(
                    "PDF export needs a TrueType sans font (Liberation Sans, DejaVu Sans, Noto Sans or Arial) " +
                    "in a standard font directory, but none was found on this machine.");
            var bytes = File.ReadAllBytes(path);
            _bytesCache[faceName] = bytes;
            return bytes;
        }
    }

    private string? ResolvePath(string faceName)
    {
        lock (_pathCache)
        {
            if (_pathCache.TryGetValue(faceName, out var cached)) return cached;
            var found = Find(faceName);
            _pathCache[faceName] = found;
            return found;
        }
    }

    private static string? Find(string faceName)
    {
        foreach (var name in Candidates(faceName))
        foreach (var dir in FontDirectories())
        {
            if (!Directory.Exists(dir)) continue;
            var direct = Path.Combine(dir, name);
            if (File.Exists(direct)) return direct;
            try
            {
                var hit = Directory.EnumerateFiles(dir, name, SearchOption.AllDirectories).FirstOrDefault();
                if (hit is not null) return hit;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // An unreadable font directory must not fail the export; try the next one.
            }
        }
        // A styled face without its own file falls back to the regular face.
        if (faceName != RegularFace) return Find(RegularFace);
        // Last resort: any TrueType font in a standard directory beats no PDF at all.
        foreach (var dir in FontDirectories())
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                var hit = Directory.EnumerateFiles(dir, "*.ttf", SearchOption.AllDirectories).FirstOrDefault();
                if (hit is not null) return hit;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        return null;
    }

    private static IEnumerable<string> Candidates(string faceName) => faceName switch
    {
        BoldFace => new[]
        {
            "LiberationSans-Bold.ttf", "DejaVuSans-Bold.ttf", "NotoSans-Bold.ttf",
            "arialbd.ttf", "Arial-Bold.ttf", "ArialBold.ttf"
        },
        ItalicFace => new[]
        {
            "LiberationSans-Italic.ttf", "DejaVuSans-Oblique.ttf", "NotoSans-Italic.ttf",
            "ariali.ttf", "Arial-Italic.ttf"
        },
        BoldItalicFace => new[]
        {
            "LiberationSans-BoldItalic.ttf", "DejaVuSans-BoldOblique.ttf", "NotoSans-BoldItalic.ttf",
            "arialbi.ttf", "Arial-BoldItalic.ttf"
        },
        _ => new[]
        {
            "LiberationSans-Regular.ttf", "DejaVuSans.ttf", "NotoSans-Regular.ttf",
            "arial.ttf", "Arial.ttf", "LiberationSans.ttf"
        }
    };

    private static IEnumerable<string> FontDirectories()
    {
        var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (fonts.Length > 0) yield return fonts;
        // Well-known Linux package locations first: direct hits here avoid a
        // recursive scan of the whole (very large) system font tree.
        yield return "/usr/share/fonts/truetype/liberation";
        yield return "/usr/share/fonts/truetype/dejavu";
        yield return "/usr/share/fonts/truetype/noto";
        yield return "/usr/share/fonts";
        yield return "/usr/local/share/fonts";
        yield return "/Library/Fonts";
        yield return "/System/Library/Fonts";
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 0)
        {
            yield return Path.Combine(home, ".fonts");
            yield return Path.Combine(home, ".local", "share", "fonts");
            yield return Path.Combine(home, "Library", "Fonts");
        }
    }
}
