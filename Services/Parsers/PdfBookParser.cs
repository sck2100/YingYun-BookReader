using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Outline;

namespace ModernBookReader.Services.Parsers;

public sealed class PdfBookParser : IBookParser
{
    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".pdf" };

    public BookDocument Parse(string filePath, BookParseOptions options)
    {
        string fallbackTitle = Path.GetFileNameWithoutExtension(filePath);
        var doc = new BookDocument
        {
            Title = fallbackTitle,
            Format = "pdf",
            DetectedEncoding = "PDF 文字層"
        };

        using var pdf = PdfDocument.Open(filePath);
        if (!string.IsNullOrWhiteSpace(pdf.Information?.Title))
            doc.Title = NormalizePdfText(pdf.Information.Title).Trim();
        if (!string.IsNullOrWhiteSpace(pdf.Information?.Author))
            doc.Author = NormalizePdfText(pdf.Information.Author).Trim();

        var outlineEntries = new List<(string Title, int PageNumber, int Level)>();
        var bookmarkTitleSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (pdf.TryGetBookmarks(out var bookmarks) && bookmarks.Roots.Count > 0)
        {
            void WalkBookmarks(IEnumerable<BookmarkNode> nodes, int level)
            {
                foreach (var node in nodes)
                {
                    string cleanTitle = NormalizePdfText(node.Title ?? "").Trim();
                    int pageNum = node is DocumentBookmarkNode dn ? dn.PageNumber : -1;
                    if (!string.IsNullOrWhiteSpace(cleanTitle) && pageNum >= 1 && pageNum <= pdf.NumberOfPages)
                    {
                        outlineEntries.Add((cleanTitle, pageNum, Math.Min(3, level)));
                        bookmarkTitleSet.Add(Regex.Replace(cleanTitle, @"\s+", ""));
                    }
                    if (node.Children.Count > 0 && level < 3)
                        WalkBookmarks(node.Children, level + 1);
                }
            }
            WalkBookmarks(bookmarks.Roots, 1);
        }

        var pageStartBlock = new Dictionary<int, int>();
        int totalExtractedChars = 0;

        for (int p = 1; p <= pdf.NumberOfPages; p++)
        {
            pageStartBlock[p] = doc.Blocks.Count;
            var page = pdf.GetPage(p);
            string rawPageText = ContentOrderTextExtractor.GetText(page) ?? "";
            string normalized = NormalizePdfText(rawPageText).Replace("\r\n", "\n").Replace("\r", "\n");
            if (string.IsNullOrWhiteSpace(normalized)) continue;

            var pageLines = normalized.Split('\n');
            var filteredLines = new List<string>(pageLines.Length);

            for (int li = 0; li < pageLines.Length; li++)
            {
                string trimmed = pageLines[li].Trim();
                if (trimmed.Length == 0)
                {
                    filteredLines.Add("");
                    continue;
                }
                if ((li == 0 || li == pageLines.Length - 1) && Regex.IsMatch(trimmed, @"^[-–—\s]*\d{1,4}[-–—\s]*$"))
                    continue;

                filteredLines.Add(trimmed);
                totalExtractedChars += trimmed.Length;
            }

            if (filteredLines.Count == 0) continue;

            if (options.Reflow)
            {
                ReflowPdfLines(filteredLines, bookmarkTitleSet, doc.Blocks);
            }
            else
            {
                foreach (var line in filteredLines)
                {
                    if (line.Length == 0) continue;
                    string compact = Regex.Replace(line, @"\s+", "");
                    if (bookmarkTitleSet.Contains(compact) || ParserCommon.IsChapterHeading(line))
                        doc.Blocks.Add(new BookBlock("heading", line, 1));
                    else
                        doc.Blocks.Add(new BookBlock("paragraph", line));
                }
            }
        }

        if (totalExtractedChars < 30 && pdf.NumberOfPages > 0)
        {
            doc.Blocks.Clear();
            doc.Blocks.Add(new BookBlock("heading", doc.Title, 1));
            doc.Blocks.Add(new BookBlock("paragraph",
                $"此 PDF 檔案（共 {pdf.NumberOfPages} 頁）為「純掃描圖片型 PDF」，檔案內部不包含可擷取的文字層，因此無法重排為直排／橫排文字或進行繁簡轉換。"));
            doc.Blocks.Add(new BookBlock("paragraph",
                "建議先透過 OCR 工具辨識加入文字層，或改用瀏覽器／一般 PDF 檢視器以原貌圖片方式閱讀。"));
            return doc;
        }

        foreach (var (title, pageNum, level) in outlineEntries)
        {
            if (!pageStartBlock.TryGetValue(pageNum, out int startBlock)) continue;
            int endBlock = pageStartBlock.TryGetValue(pageNum + 1, out int nextStart) ? nextStart : doc.Blocks.Count;
            string compactTarget = Regex.Replace(title, @"\s+", "");

            int matchedBlock = startBlock;
            for (int bi = startBlock; bi < Math.Min(endBlock, doc.Blocks.Count); bi++)
            {
                string compactBlock = Regex.Replace(doc.Blocks[bi].Text, @"\s+", "");
                if (compactBlock.Equals(compactTarget, StringComparison.OrdinalIgnoreCase))
                {
                    matchedBlock = bi;
                    break;
                }
            }
            doc.Chapters.Add(new BookChapter(title, Math.Min(matchedBlock, Math.Max(0, doc.Blocks.Count - 1)), level));
        }

        return doc;
    }

    private static void ReflowPdfLines(List<string> lines, HashSet<string> bookmarkTitles, List<BookBlock> blocks)
    {
        var current = new StringBuilder();

        void Flush()
        {
            if (current.Length == 0) return;
            string p = current.ToString().Trim();
            current.Clear();
            if (p.Length == 0) return;
            if (ParserCommon.IsChapterHeading(p))
                blocks.Add(new BookBlock("heading", p, 1));
            else
                blocks.Add(new BookBlock("paragraph", p));
        }

        var nonEmptyLens = lines.Where(l => l.Length >= 8).Select(l => l.Length).OrderBy(x => x).ToList();
        int wrapThreshold = nonEmptyLens.Count >= 4
            ? Math.Clamp((int)(nonEmptyLens[(int)(nonEmptyLens.Count * 0.75)] * 0.80), 16, 48)
            : 28;

        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];
            if (line.Length == 0)
            {
                Flush();
                continue;
            }

            string compact = Regex.Replace(line, @"\s+", "");
            bool isHeading = (line.Length <= 42 && bookmarkTitles.Contains(compact)) || ParserCommon.IsChapterHeading(line);
            if (isHeading)
            {
                Flush();
                if (blocks.Count > 0 && blocks[^1].Type == "heading" &&
                    Regex.Replace(blocks[^1].Text, @"\s+", "").Equals(compact, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                blocks.Add(new BookBlock("heading", line, 1));
                continue;
            }

            if (line.Contains(". . .") || line.Contains("……"))
            {
                Flush();
                blocks.Add(new BookBlock("paragraph", line));
                continue;
            }

            if (current.Length > 0)
            {
                char prevLast = current[^1];
                char nextFirst = line[0];
                if (ParserCommon.IsAsciiWord(prevLast) && ParserCommon.IsAsciiWord(nextFirst))
                    current.Append(' ');
            }

            current.Append(line);

            char endChar = line[^1];
            bool strongEnd = endChar is '。' or '！' or '？' or '」' or '』' or '”' or '…' or '!' or '?' or '：' or '.';
            if (strongEnd && line.Length < wrapThreshold)
            {
                Flush();
            }
        }

        Flush();
    }

    private static string NormalizePdfText(string s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\uFEFF' || c == '\0') continue;
            if ((c >= '\u2E80' && c <= '\u2FDF') || (c >= '\uF900' && c <= '\uFAFF'))
                sb.Append(c.ToString().Normalize(NormalizationForm.FormKC));
            else
                sb.Append(c);
        }
        return sb.ToString();
    }
}
