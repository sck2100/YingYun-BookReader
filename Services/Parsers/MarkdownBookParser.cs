using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ModernBookReader.Services.Parsers;

public sealed class MarkdownBookParser : IBookParser
{
    private static readonly Regex HeadingRx = new(@"^(#{1,4})\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex DividerRx = new(@"^(\-{3,}|\*{3,}|_{3,})$", RegexOptions.Compiled);
    private static readonly Regex TaskListRx = new(@"^(\s*)[-\*\+]\s+\[([ xX])\]\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex UnorderedListRx = new(@"^(\s*)[-\*\+]\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex OrderedListRx = new(@"^(\s*)(\d+[\.\)])\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex StandaloneImgRx = new(@"^!\[([^\]]*)\]\(([^\)\s]+)(?:\s+""[^""]*"")?\)$", RegexOptions.Compiled);
    private static readonly Regex TableSepRx = new(@"^\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)+\|?$", RegexOptions.Compiled);

    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".md", ".markdown" };

    public BookDocument Parse(string filePath, BookParseOptions options)
    {
        byte[] bytes = File.ReadAllBytes(filePath);
        var (text, encName) = EncodingService.DecodeBytes(bytes, options.ForcedEncoding);
        string defaultTitle = Path.GetFileNameWithoutExtension(filePath);
        string baseDir = Path.GetDirectoryName(filePath) ?? "";

        var doc = new BookDocument
        {
            Title = defaultTitle,
            Format = "md",
            DetectedEncoding = $"{encName} (Markdown)"
        };

        text = text.Replace("\r\n", "\n").Replace("\r", "\n");
        var lines = text.Split('\n');
        int i = 0;

        // 1. Optional YAML frontmatter (--- ... ---)
        if (lines.Length > 2 && lines[0].Trim() == "---")
        {
            int endYaml = -1;
            for (int k = 1; k < Math.Min(lines.Length, 40); k++)
            {
                if (lines[k].Trim() is "---" or "...")
                {
                    endYaml = k;
                    break;
                }
            }
            if (endYaml > 0)
            {
                for (int k = 1; k < endYaml; k++)
                {
                    var fm = Regex.Match(lines[k], @"^(title|author)\s*:\s*(.+)$", RegexOptions.IgnoreCase);
                    if (fm.Success)
                    {
                        string key = fm.Groups[1].Value.ToLowerInvariant();
                        string val = fm.Groups[2].Value.Trim().Trim('"', '\'');
                        if (key == "title" && val.Length > 0) doc.Title = val;
                        else if (key == "author" && val.Length > 0) doc.Author = val;
                    }
                }
                i = endYaml + 1;
            }
        }

        var para = new StringBuilder();
        var quote = new StringBuilder();
        bool inCode = false;
        string codeLang = "";
        int codeLineIdx = 0;

        void FlushPara()
        {
            if (para.Length == 0) return;
            var (plain, rich) = ProcessInline(para.ToString().Trim());
            para.Clear();
            if (plain.Length > 0)
                doc.Blocks.Add(new BookBlock("paragraph", plain, 0, null, null, rich));
        }

        void FlushQuote()
        {
            if (quote.Length == 0) return;
            var (plain, rich) = ProcessInline(quote.ToString().Trim());
            quote.Clear();
            if (plain.Length > 0)
                doc.Blocks.Add(new BookBlock("quote", plain, 0, null, null, rich));
        }

        for (; i < lines.Length; i++)
        {
            string raw = lines[i];
            string line = raw.TrimEnd();
            string trimmed = line.Trim();

            // Fenced code blocks (``` or ~~~)
            if (trimmed.StartsWith("```") || trimmed.StartsWith("~~~"))
            {
                FlushPara();
                FlushQuote();
                if (!inCode)
                {
                    inCode = true;
                    codeLang = trimmed.TrimStart('`', '~').Trim();
                    codeLineIdx = 0;
                }
                else
                {
                    inCode = false;
                    codeLang = "";
                }
                continue;
            }

            if (inCode)
            {
                string codeText = line.Replace("\t", "    ");
                string? meta = codeLineIdx == 0 && !string.IsNullOrEmpty(codeLang) ? codeLang : null;
                doc.Blocks.Add(new BookBlock("code", codeText.Length == 0 ? " " : codeText, codeLineIdx, null, meta));
                codeLineIdx++;
                continue;
            }

            if (trimmed.Length == 0)
            {
                FlushPara();
                FlushQuote();
                continue;
            }

            // Blockquote lines (> ...)
            if (trimmed.StartsWith('>'))
            {
                FlushPara();
                string qContent = trimmed.Length > 1 ? trimmed[1..].Trim() : "";
                if (qContent.Length == 0)
                {
                    FlushQuote();
                    continue;
                }
                if (quote.Length > 0)
                {
                    if (ParserCommon.IsAsciiWord(quote[^1]) && ParserCommon.IsAsciiWord(qContent[0]))
                        quote.Append(' ');
                }
                quote.Append(qContent);
                if (raw.EndsWith("  ") || qContent.EndsWith("<br>") || qContent.EndsWith("<br/>"))
                {
                    FlushQuote();
                }
                continue;
            }
            else
            {
                FlushQuote();
            }

            // Headings (# .. ####)
            var hMatch = HeadingRx.Match(trimmed);
            if (hMatch.Success)
            {
                FlushPara();
                int level = hMatch.Groups[1].Value.Length;
                string rawHeading = hMatch.Groups[2].Value.Trim().TrimEnd('#').Trim();
                var (plainH, richH) = ProcessInline(rawHeading);
                if (level == 1 && doc.Blocks.Count == 0 && doc.Title == defaultTitle && plainH.Length > 0)
                    doc.Title = plainH;
                if (plainH.Length > 0)
                    doc.Blocks.Add(new BookBlock("heading", plainH, level, null, null, richH));
                continue;
            }

            // Horizontal divider (--- / *** / ___)
            if (DividerRx.IsMatch(trimmed))
            {
                FlushPara();
                doc.Blocks.Add(new BookBlock("divider", ""));
                continue;
            }

            // Standalone local image (![alt](path))
            var imgMatch = StandaloneImgRx.Match(trimmed);
            if (imgMatch.Success)
            {
                FlushPara();
                string alt = imgMatch.Groups[1].Value.Trim();
                string src = WebUtility.UrlDecode(imgMatch.Groups[2].Value.Trim());
                string? dataUri = TryLoadLocalImage(baseDir, src);
                if (!string.IsNullOrEmpty(dataUri))
                {
                    doc.Blocks.Add(new BookBlock("image", alt, 0, dataUri));
                    continue;
                }
                else if (alt.Length > 0)
                {
                    doc.Blocks.Add(new BookBlock("quote", $"［圖片：{alt}］"));
                    continue;
                }
            }

            // Markdown Tables (| A | B |)
            if (trimmed.Contains('|') && (trimmed.StartsWith('|') || (i + 1 < lines.Length && TableSepRx.IsMatch(lines[i + 1].Trim()))))
            {
                FlushPara();
                if (TableSepRx.IsMatch(trimmed))
                    continue;

                bool isHeader = (i + 1 < lines.Length && TableSepRx.IsMatch(lines[i + 1].Trim()));
                var cells = SplitTableRow(trimmed);
                if (cells.Count >= 2)
                {
                    var plainCells = new List<string>(cells.Count);
                    var richCells = new List<string>(cells.Count);
                    bool anyRich = false;
                    foreach (var cell in cells)
                    {
                        var (pCell, rCell) = ProcessInline(cell);
                        plainCells.Add(pCell);
                        richCells.Add(rCell ?? pCell);
                        if (rCell != null) anyRich = true;
                    }
                    string plainRow = string.Join("  ｜  ", plainCells);
                    string? richRow = anyRich ? string.Join("  ｜  ", richCells) : null;
                    doc.Blocks.Add(new BookBlock("table", plainRow, 0, null, isHeader ? "header" : "row", richRow));
                    if (isHeader) i++; // skip separator line
                    continue;
                }
            }

            // Task list (- [x] / - [ ])
            var taskMatch = TaskListRx.Match(line);
            if (taskMatch.Success)
            {
                FlushPara();
                int indent = ComputeIndentLevel(taskMatch.Groups[1].Value);
                string marker = taskMatch.Groups[2].Value is "x" or "X" ? "☑" : "☐";
                var (plainL, richL) = ProcessInline(taskMatch.Groups[3].Value.Trim());
                doc.Blocks.Add(new BookBlock("list", plainL, indent, null, marker, richL));
                continue;
            }

            // Unordered list (- / * / +)
            var ulMatch = UnorderedListRx.Match(line);
            if (ulMatch.Success)
            {
                FlushPara();
                int indent = ComputeIndentLevel(ulMatch.Groups[1].Value);
                string bullet = indent switch { 0 => "•", 1 => "◦", _ => "▪" };
                var (plainL, richL) = ProcessInline(ulMatch.Groups[2].Value.Trim());
                doc.Blocks.Add(new BookBlock("list", plainL, indent, null, bullet, richL));
                continue;
            }

            // Ordered list (1. / 2.)
            var olMatch = OrderedListRx.Match(line);
            if (olMatch.Success)
            {
                FlushPara();
                int indent = ComputeIndentLevel(olMatch.Groups[1].Value);
                string numMarker = olMatch.Groups[2].Value;
                var (plainL, richL) = ProcessInline(olMatch.Groups[3].Value.Trim());
                doc.Blocks.Add(new BookBlock("list", plainL, indent, null, numMarker, richL));
                continue;
            }

            // Regular prose line (merge into current paragraph)
            if (para.Length > 0)
            {
                if (ParserCommon.IsAsciiWord(para[^1]) && ParserCommon.IsAsciiWord(trimmed[0]))
                    para.Append(' ');
            }
            para.Append(trimmed);

            // Markdown explicit hard break (two trailing spaces or <br>)
            if (raw.EndsWith("  ") || trimmed.EndsWith("<br>") || trimmed.EndsWith("<br/>"))
            {
                FlushPara();
            }
        }

        FlushPara();
        FlushQuote();
        return doc;
    }

    private static int ComputeIndentLevel(string leadingSpaces)
    {
        int spaces = 0;
        foreach (char c in leadingSpaces)
            spaces += (c == '\t') ? 4 : 1;
        return Math.Clamp(spaces / 2, 0, 3);
    }

    private static List<string> SplitTableRow(string row)
    {
        string s = row.Trim();
        if (s.StartsWith('|')) s = s[1..];
        if (s.EndsWith('|')) s = s[..^1];
        return s.Split('|').Select(c => c.Trim()).ToList();
    }

    /// <summary>
    /// Extracts pure plain text (for exact metrics/search) AND normalized rich text
    /// (preserving **bold**, *italic*, ~~strike~~, `code` when present).
    /// </summary>
    private static (string Plain, string? Rich) ProcessInline(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return (string.Empty, null);

        // Normalize links, images, HTML <br>, and escaped markdown punctuation first
        s = Regex.Replace(s, @"<br\s*/?>", " ", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"!\[([^\]]*)\]\([^\)]+\)", "$1");
        s = Regex.Replace(s, @"\[([^\]]+)\]\([^\)]+\)", "$1");
        s = WebUtility.HtmlDecode(s);

        // Normalize __bold__ -> **bold**
        string rich = Regex.Replace(s, @"__([^_]+)__", "**$1**");

        // Check whether any supported inline styling actually exists
        bool hasStyling =
            rich.Contains("**") ||
            rich.Contains('`') ||
            rich.Contains("~~") ||
            Regex.IsMatch(rich, @"(?<!\*)\*([^\*\n]+)\*(?!\*)");

        string plain = rich;
        plain = Regex.Replace(plain, @"`([^`]+)`", "$1");
        plain = Regex.Replace(plain, @"\*\*([^\*]+)\*\*", "$1");
        plain = Regex.Replace(plain, @"~~([^~]+)~~", "$1");
        plain = Regex.Replace(plain, @"(?<!\*)\*([^\*\n]+)\*(?!\*)", "$1");
        plain = plain.Trim();

        return (plain, hasStyling ? rich.Trim() : null);
    }

    private static string? TryLoadLocalImage(string baseDir, string src)
    {
        if (string.IsNullOrWhiteSpace(src) ||
            src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            src.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            string fullPath = Path.IsPathRooted(src) ? src : Path.GetFullPath(Path.Combine(baseDir, src));
            if (!File.Exists(fullPath)) return null;
            var fi = new FileInfo(fullPath);
            if (fi.Length > 4 * 1024 * 1024) return null;

            string mime = fi.Extension.ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".gif" => "image/gif",
                ".webp" => "image/webp",
                ".bmp" => "image/bmp",
                _ => ""
            };
            if (mime.Length == 0) return null;

            byte[] imgBytes = File.ReadAllBytes(fullPath);
            return $"data:{mime};base64,{Convert.ToBase64String(imgBytes)}";
        }
        catch
        {
            return null;
        }
    }
}
