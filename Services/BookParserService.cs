using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Outline;

namespace ModernBookReader.Services;

public record BookBlock(string Type, string Text, int Level = 0, string? ImageData = null);
public record BookChapter(string Title, int BlockIndex, int Level = 1);

public class BookDocument
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string SourcePath { get; set; } = string.Empty;
    public bool IsUrl { get; set; }
    public string Format { get; set; } = "txt";
    public string DetectedEncoding { get; set; } = "UTF-8";
    public bool IsLikelySimplified { get; set; }
    public List<BookBlock> Blocks { get; set; } = new();
    public List<BookChapter> Chapters { get; set; } = new();
    public int TotalChars { get; set; }
}

public class BookParserService
{
    private static readonly HttpClient SharedHttp = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(25)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        return client;
    }

    private static readonly Regex ChapterRegex = new(
        @"^(?:第[零一二三四五六七八九十百千萬兩○〇0-9]{1,8}[章節回部篇卷集話幕]|(?:序章|序言|楔子|前言|引子|目錄|尾聲|後記|跋|番外|附錄|終章|大結局)(?:[\s：:　].*)?|卷[零一二三四五六七八九十百0-9]{1,5}(?:[\s：:　].*)?|Chapter\s+[0-9IVXivx]+).*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex MetaCharsetRegex = new(
        @"<meta[^>]+charset\s*=\s*[""']?\s*([a-zA-Z0-9_\-]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static BookDocument ParseFile(string filePath, string? forcedEncoding = null, bool reflow = false)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException("找不到指定檔案", filePath);

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        string defaultTitle = Path.GetFileNameWithoutExtension(filePath);

        BookDocument doc = ext switch
        {
            ".epub" => ParseEpub(filePath, defaultTitle),
            ".pdf" => ParsePdf(filePath, defaultTitle, reflow),
            ".mobi" or ".azw" or ".prc" => ParseMobi(filePath, defaultTitle, forcedEncoding, reflow),
            ".docx" => ParseDocx(filePath, defaultTitle),
            ".updb" or ".pdb" => ParsePalmDb(filePath, defaultTitle, forcedEncoding, reflow),
            ".html" or ".htm" => ParseHtmlFile(filePath, defaultTitle, forcedEncoding),
            ".md" or ".markdown" => ParseMarkdownFile(filePath, defaultTitle, forcedEncoding),
            _ => ParseTextFile(filePath, defaultTitle, forcedEncoding, reflow)
        };

        doc.Id = filePath.ToLowerInvariant();
        doc.SourcePath = filePath;
        doc.IsUrl = false;
        FinalizeDocument(doc);
        return doc;
    }

    public static async Task<BookDocument> ParseUrlAsync(string url, string? forcedEncoding = null)
    {
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = "https://" + url;
        }

        using var resp = await SharedHttp.GetAsync(url);
        resp.EnsureSuccessStatusCode();
        byte[] bytes = await resp.Content.ReadAsByteArrayAsync();
        string? headerCharset = resp.Content.Headers.ContentType?.CharSet;
        string? mediaType = resp.Content.Headers.ContentType?.MediaType;

        string fallbackTitle = Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? (string.IsNullOrWhiteSpace(uri.AbsolutePath.Trim('/')) ? uri.Host : WebUtility.UrlDecode(Path.GetFileName(uri.AbsolutePath.TrimEnd('/'))))
            : url;

        BookDocument doc;
        if (mediaType != null && mediaType.Contains("text/plain", StringComparison.OrdinalIgnoreCase))
        {
            var (text, enc) = EncodingService.DecodeBytes(bytes, forcedEncoding ?? headerCharset);
            doc = ParseRawText(text, fallbackTitle, enc, false);
            doc.Format = "txt";
        }
        else
        {
            doc = ParseHtmlBytes(bytes, fallbackTitle, forcedEncoding ?? headerCharset, preferArticle: true);
            doc.Format = "html";
        }

        doc.Id = url.ToLowerInvariant();
        doc.SourcePath = url;
        doc.IsUrl = true;
        FinalizeDocument(doc);
        return doc;
    }

    public static void ApplyConversion(BookDocument doc, ChineseConverterService converter, string mode, bool useTwPhrases)
    {
        if (string.IsNullOrEmpty(mode) || mode == "none") return;

        doc.Title = converter.Convert(doc.Title, mode, useTwPhrases);
        doc.Author = converter.Convert(doc.Author, mode, useTwPhrases);

        for (int i = 0; i < doc.Blocks.Count; i++)
        {
            var b = doc.Blocks[i];
            if (!string.IsNullOrEmpty(b.Text))
            {
                doc.Blocks[i] = b with { Text = converter.Convert(b.Text, mode, useTwPhrases) };
            }
        }
        for (int i = 0; i < doc.Chapters.Count; i++)
        {
            var c = doc.Chapters[i];
            doc.Chapters[i] = c with { Title = converter.Convert(c.Title, mode, useTwPhrases) };
        }
    }

    private static BookDocument ParseTextFile(string filePath, string title, string? forcedEncoding, bool reflow)
    {
        byte[] bytes = File.ReadAllBytes(filePath);
        var (text, encName) = EncodingService.DecodeBytes(bytes, forcedEncoding);
        return ParseRawText(text, title, encName, reflow);
    }

    private static BookDocument ParseRawText(string text, string title, string encName, bool reflow)
    {
        var doc = new BookDocument
        {
            Title = title,
            Format = "txt",
            DetectedEncoding = encName
        };

        text = text.Replace("\r\n", "\n").Replace("\r", "\n");
        var rawLines = text.Split('\n');

        if (reflow)
        {
            ReflowLinesToBlocks(rawLines, doc.Blocks);
        }
        else
        {
            foreach (var raw in rawLines)
            {
                string trimmed = raw.Trim();
                if (trimmed.Length == 0) continue;
                if (IsChapterHeading(trimmed))
                    doc.Blocks.Add(new BookBlock("heading", trimmed, 1));
                else
                    doc.Blocks.Add(new BookBlock("paragraph", trimmed));
            }
        }

        return doc;
    }

    private static void ReflowLinesToBlocks(string[] rawLines, List<BookBlock> blocks)
    {
        // Analyze file wrapping characteristics from a sample of non-empty lines
        var lineLens = new List<int>(512);
        int midSentenceBreaks = 0;
        int sampledNonEmpty = 0;
        foreach (var raw in rawLines)
        {
            string t = raw.Trim();
            if (t.Length == 0) continue;
            sampledNonEmpty++;
            if (t.Length >= 10) lineLens.Add(t.Length);
            if (!EndsWithSentencePunct(t[^1])) midSentenceBreaks++;
            if (sampledNonEmpty >= 600) break;
        }

        // Detect whether this file uses fixed-width hard wrapping (e.g. 32~40 CJK chars or ~70 ASCII chars)
        bool hasHardWrap = sampledNonEmpty >= 8 && (midSentenceBreaks * 100 / Math.Max(1, sampledNonEmpty)) >= 25;
        int wrapThreshold = 26;
        if (lineLens.Count >= 10)
        {
            lineLens.Sort();
            int p75 = lineLens[(int)(lineLens.Count * 0.75)];
            wrapThreshold = Math.Clamp((int)(p75 * 0.80), 18, 42);
        }

        var current = new StringBuilder();
        int quoteDepth = 0;

        void UpdateQuoteDepth(string s)
        {
            foreach (char ch in s)
            {
                if (ch is '「' or '『' or '“') quoteDepth++;
                else if (ch is '」' or '』' or '”') quoteDepth = Math.Max(0, quoteDepth - 1);
            }
        }

        void Flush()
        {
            quoteDepth = 0;
            if (current.Length == 0) return;
            string p = current.ToString().Trim();
            current.Clear();
            if (p.Length == 0) return;
            if (IsChapterHeading(p))
                blocks.Add(new BookBlock("heading", p, 1));
            else
                blocks.Add(new BookBlock("paragraph", p));
        }

        for (int i = 0; i < rawLines.Length; i++)
        {
            string raw = rawLines[i];
            string trimmed = raw.Trim();

            // Blank line always ends current paragraph
            if (trimmed.Length == 0)
            {
                Flush();
                continue;
            }

            // Chapter heading always stands on its own
            if (IsChapterHeading(trimmed))
            {
                Flush();
                blocks.Add(new BookBlock("heading", trimmed, 1));
                continue;
            }

            bool hasIndent = raw.StartsWith('\u3000') || raw.StartsWith("  ") || raw.StartsWith('\t');
            bool prevEndedCleanly = current.Length == 0 || EndsWithSentencePunct(current[^1]);

            // Start a new paragraph on explicit indent ONLY if the previous line ended cleanly (never mid-word!)
            if (current.Length > 0 && hasIndent && prevEndedCleanly)
            {
                Flush();
            }

            // Indented short classical poetry / couplet line (e.g. "　　　　混沌未分天地亂，茫茫渺渺無人見。")
            if (current.Length == 0 && hasIndent && trimmed.Length <= 24 && EndsWithSentencePunct(trimmed[^1]))
            {
                blocks.Add(new BookBlock("paragraph", trimmed));
                continue;
            }

            if (current.Length > 0)
            {
                char prevLast = current[^1];
                char nextFirst = trimmed[0];
                if (IsAsciiWord(prevLast) && IsAsciiWord(nextFirst))
                    current.Append(' ');
            }

            current.Append(trimmed);
            UpdateQuoteDepth(trimmed);

            char endChar = trimmed[^1];
            bool strongEnd = endChar is '。' or '！' or '？' or '」' or '』' or '”' or '…' or '!' or '?' or '：';

            if (!hasHardWrap)
            {
                // Modern non-wrapped txt: keep each normal line as its own paragraph
                if (strongEnd || trimmed.Length > 45)
                {
                    Flush();
                }
            }
            else
            {
                // Hard-wrapped txt (e.g. 35-char classic novels):
                // Only flush without a blank line if the line is clearly shorter than wrap width,
                // ends with strong punctuation, and quotes are balanced.
                if (strongEnd && quoteDepth == 0 && trimmed.Length < wrapThreshold)
                {
                    Flush();
                }
            }
        }

        Flush();
    }

    private static bool EndsWithSentencePunct(char c) =>
        c is '。' or '！' or '？' or '」' or '』' or '”' or '…' or '：' or '）' or '》' or '.' or '!' or '?' or ':';

    private static bool IsAsciiWord(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');

    private static BookDocument ParseMarkdownFile(string filePath, string title, string? forcedEncoding)
    {
        byte[] bytes = File.ReadAllBytes(filePath);
        var (text, encName) = EncodingService.DecodeBytes(bytes, forcedEncoding);
        var doc = new BookDocument
        {
            Title = title,
            Format = "md",
            DetectedEncoding = encName
        };

        text = text.Replace("\r\n", "\n").Replace("\r", "\n");
        var para = new StringBuilder();
        bool inCodeBlock = false;

        void FlushPara()
        {
            if (para.Length == 0) return;
            string cleaned = CleanMarkdownInline(para.ToString().Trim());
            para.Clear();
            if (cleaned.Length > 0)
                doc.Blocks.Add(new BookBlock("paragraph", cleaned));
        }

        foreach (var raw in text.Split('\n'))
        {
            string line = raw.TrimEnd();
            string trimmed = line.Trim();

            if (trimmed.StartsWith("```"))
            {
                FlushPara();
                inCodeBlock = !inCodeBlock;
                continue;
            }
            if (inCodeBlock)
            {
                if (trimmed.Length > 0)
                    doc.Blocks.Add(new BookBlock("paragraph", line));
                continue;
            }
            if (trimmed.Length == 0)
            {
                FlushPara();
                continue;
            }

            var hMatch = Regex.Match(trimmed, @"^(#{1,4})\s+(.+)$");
            if (hMatch.Success)
            {
                FlushPara();
                int level = hMatch.Groups[1].Value.Length;
                string hText = CleanMarkdownInline(hMatch.Groups[2].Value.Trim().TrimEnd('#').Trim());
                if (level == 1 && doc.Blocks.Count == 0 && doc.Title == title)
                    doc.Title = hText;
                doc.Blocks.Add(new BookBlock("heading", hText, level));
                continue;
            }

            if (Regex.IsMatch(trimmed, @"^(\-{3,}|\*{3,}|_{3,})$"))
            {
                FlushPara();
                doc.Blocks.Add(new BookBlock("paragraph", "──────────"));
                continue;
            }

            if (trimmed.StartsWith("> "))
                trimmed = trimmed[2..].Trim();
            else if (Regex.IsMatch(trimmed, @"^[\-\*\+]\s+"))
                trimmed = "• " + trimmed[2..].Trim();

            if (para.Length > 0)
            {
                if (IsAsciiWord(para[^1]) && IsAsciiWord(trimmed[0])) para.Append(' ');
            }
            para.Append(trimmed);
        }
        FlushPara();
        return doc;
    }

    private static string CleanMarkdownInline(string s)
    {
        s = Regex.Replace(s, @"!\[([^\]]*)\]\([^\)]+\)", "$1");
        s = Regex.Replace(s, @"\[([^\]]+)\]\([^\)]+\)", "$1");
        s = Regex.Replace(s, @"`([^`]+)`", "$1");
        s = Regex.Replace(s, @"\*\*([^\*]+)\*\*", "$1");
        s = Regex.Replace(s, @"__([^_]+)__", "$1");
        s = Regex.Replace(s, @"\*([^\*]+)\*", "$1");
        s = Regex.Replace(s, @"~~([^~]+)~~", "$1");
        return s.Trim();
    }

    private static BookDocument ParseHtmlFile(string filePath, string title, string? forcedEncoding)
    {
        byte[] bytes = File.ReadAllBytes(filePath);
        return ParseHtmlBytes(bytes, title, forcedEncoding, preferArticle: false);
    }

    private static BookDocument ParseHtmlBytes(byte[] bytes, string fallbackTitle, string? forcedEncoding, bool preferArticle)
    {
        string? effectiveForced = forcedEncoding;
        if (string.IsNullOrWhiteSpace(effectiveForced) || effectiveForced.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            // Peek ASCII header for <meta charset=...>
            int peekLen = Math.Min(bytes.Length, 4096);
            string asciiHead = Encoding.ASCII.GetString(bytes, 0, peekLen);
            var m = MetaCharsetRegex.Match(asciiHead);
            if (m.Success)
            {
                string cs = m.Groups[1].Value.Trim().ToLowerInvariant();
                if (cs is "big5" or "gbk" or "gb2312" or "gb18030" or "utf-8" or "utf8" or "utf-16")
                    effectiveForced = cs;
            }
        }

        var (html, encName) = EncodingService.DecodeBytes(bytes, effectiveForced);
        var doc = new BookDocument
        {
            Title = fallbackTitle,
            Format = "html",
            DetectedEncoding = encName
        };

        var titleMatch = Regex.Match(html, @"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (titleMatch.Success)
        {
            string parsedTitle = NormalizeWhitespace(WebUtility.HtmlDecode(Regex.Replace(titleMatch.Groups[1].Value, "<[^>]+>", "")));
            if (!string.IsNullOrWhiteSpace(parsedTitle))
                doc.Title = parsedTitle;
        }

        string body = html;
        if (preferArticle)
        {
            var articleMatch = Regex.Match(html, @"<article[^>]*>(.*?)</article>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (articleMatch.Success && articleMatch.Groups[1].Value.Length > 300)
                body = articleMatch.Groups[1].Value;
            else
            {
                var mainMatch = Regex.Match(html, @"<main[^>]*>(.*?)</main>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                if (mainMatch.Success && mainMatch.Groups[1].Value.Length > 300)
                    body = mainMatch.Groups[1].Value;
                else
                {
                    var bodyMatch = Regex.Match(html, @"<body[^>]*>(.*?)</body>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                    if (bodyMatch.Success) body = bodyMatch.Groups[1].Value;
                }
            }
        }
        else
        {
            var bodyMatch = Regex.Match(html, @"<body[^>]*>(.*?)</body>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (bodyMatch.Success) body = bodyMatch.Groups[1].Value;
        }

        ExtractHtmlBlocks(body, doc.Blocks, null);
        return doc;
    }

    private static void ExtractHtmlBlocks(string html, List<BookBlock> blocks, Func<string, string?>? imageResolver)
    {
        // Remove noise blocks
        html = Regex.Replace(html, @"<!--.*?-->", "", RegexOptions.Singleline);
        html = Regex.Replace(html, @"<(script|style|noscript|svg|iframe|nav|footer|aside)\b[^>]*>.*?</\1>", "", RegexOptions.IgnoreCase | RegexOptions.Singleline);

        // Tokenize headings, images, and block boundaries
        var tokenRegex = new Regex(
            @"(<h([1-4])\b[^>]*>.*?</h\2>)|(<img\b[^>]*>)|(<(?:p|div|li|blockquote|tr|section|article|dt|dd)\b[^>]*>)|(</(?:p|div|li|blockquote|tr|section|article|dt|dd)>)|(<br\s*/?>)",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        int lastPos = 0;
        var currentChunk = new StringBuilder();

        void FlushChunk()
        {
            if (currentChunk.Length == 0) return;
            string text = StripTagsAndDecode(currentChunk.ToString());
            currentChunk.Clear();
            if (text.Length == 0) return;
            if (IsChapterHeading(text))
                blocks.Add(new BookBlock("heading", text, 1));
            else
                blocks.Add(new BookBlock("paragraph", text));
        }

        foreach (Match m in tokenRegex.Matches(html))
        {
            if (m.Index > lastPos)
                currentChunk.Append(html, lastPos, m.Index - lastPos);

            if (m.Groups[1].Success) // Heading <h1>-<h4>
            {
                FlushChunk();
                int level = int.Parse(m.Groups[2].Value);
                string hText = StripTagsAndDecode(m.Groups[1].Value);
                if (hText.Length > 0)
                    blocks.Add(new BookBlock("heading", hText, level));
            }
            else if (m.Groups[3].Success) // <img>
            {
                if (imageResolver != null)
                {
                    var srcMatch = Regex.Match(m.Groups[3].Value, @"src\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
                    if (srcMatch.Success)
                    {
                        string? dataUri = imageResolver(WebUtility.HtmlDecode(srcMatch.Groups[1].Value));
                        if (!string.IsNullOrEmpty(dataUri))
                        {
                            FlushChunk();
                            blocks.Add(new BookBlock("image", "", 0, dataUri));
                        }
                    }
                }
            }
            else // Block boundary or <br>
            {
                FlushChunk();
            }

            lastPos = m.Index + m.Length;
        }

        if (lastPos < html.Length)
            currentChunk.Append(html, lastPos, html.Length - lastPos);
        FlushChunk();
    }

    private static string StripTagsAndDecode(string raw)
    {
        string noTags = Regex.Replace(raw, @"<[^>]+>", "");
        string decoded = WebUtility.HtmlDecode(noTags).Replace('\u00A0', ' ');
        return NormalizeWhitespace(decoded);
    }

    private static string NormalizeWhitespace(string s)
    {
        return Regex.Replace(s, @"[ \t\r\n]+", " ").Trim();
    }

    private static BookDocument ParseDocx(string filePath, string fallbackTitle)
    {
        var doc = new BookDocument
        {
            Title = fallbackTitle,
            Format = "docx",
            DetectedEncoding = "UTF-8 (DOCX)"
        };

        using var zip = ZipFile.OpenRead(filePath);

        // Try reading title/author from docProps/core.xml
        var coreEntry = zip.GetEntry("docProps/core.xml");
        if (coreEntry != null)
        {
            try
            {
                using var s = coreEntry.Open();
                var xcore = XDocument.Load(s);
                XNamespace dc = "http://purl.org/dc/elements/1.1/";
                var t = xcore.Descendants(dc + "title").FirstOrDefault()?.Value?.Trim();
                var c = xcore.Descendants(dc + "creator").FirstOrDefault()?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(t)) doc.Title = t;
                if (!string.IsNullOrWhiteSpace(c)) doc.Author = c;
            }
            catch { }
        }

        var docEntry = zip.GetEntry("word/document.xml")
            ?? throw new InvalidDataException("無效的 DOCX 檔案（缺少 word/document.xml）");

        using var stream = docEntry.Open();
        var xdoc = XDocument.Load(stream);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

        foreach (var p in xdoc.Descendants(w + "p"))
        {
            var sb = new StringBuilder();
            foreach (var node in p.Descendants())
            {
                if (node.Name == w + "t") sb.Append(node.Value);
                else if (node.Name == w + "tab") sb.Append("　");
                else if (node.Name == w + "br") sb.Append('\n');
            }

            string rawText = sb.ToString();
            string? styleVal = p.Element(w + "pPr")?.Element(w + "pStyle")?.Attribute(w + "val")?.Value;
            int headingLevel = 0;
            if (!string.IsNullOrEmpty(styleVal))
            {
                var hm = Regex.Match(styleVal, @"(?:Heading|標題|Title)\s*([1-4])?", RegexOptions.IgnoreCase);
                if (hm.Success)
                    headingLevel = hm.Groups[1].Success ? int.Parse(hm.Groups[1].Value) : 1;
            }

            foreach (var line in rawText.Split('\n'))
            {
                string trimmed = line.Trim();
                if (trimmed.Length == 0) continue;
                if (headingLevel > 0)
                    doc.Blocks.Add(new BookBlock("heading", trimmed, headingLevel));
                else if (IsChapterHeading(trimmed))
                    doc.Blocks.Add(new BookBlock("heading", trimmed, 1));
                else
                    doc.Blocks.Add(new BookBlock("paragraph", trimmed));
            }
        }

        return doc;
    }

    private static BookDocument ParseEpub(string filePath, string fallbackTitle)
    {
        var doc = new BookDocument
        {
            Title = fallbackTitle,
            Format = "epub",
            DetectedEncoding = "UTF-8 (EPUB)"
        };

        using var zip = ZipFile.OpenRead(filePath);
        var entryLookup = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in zip.Entries)
        {
            string norm = e.FullName.Replace('\\', '/').TrimStart('/');
            entryLookup[norm] = e;
        }

        // 1. Locate OPF via META-INF/container.xml
        string? opfPath = null;
        if (entryLookup.TryGetValue("META-INF/container.xml", out var containerEntry))
        {
            using var cs = containerEntry.Open();
            var cdoc = XDocument.Load(cs);
            opfPath = cdoc.Descendants()
                .FirstOrDefault(x => x.Name.LocalName == "rootfile")
                ?.Attribute("full-path")?.Value;
        }
        opfPath ??= entryLookup.Keys.FirstOrDefault(k => k.EndsWith(".opf", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("無效的 EPUB 檔案（找不到 OPF 目錄）");

        opfPath = opfPath.Replace('\\', '/').TrimStart('/');
        string opfDir = opfPath.Contains('/') ? opfPath[..(opfPath.LastIndexOf('/') + 1)] : "";

        if (!entryLookup.TryGetValue(opfPath, out var opfEntry))
            throw new InvalidDataException($"EPUB 缺少 {opfPath}");

        XDocument opfDoc;
        using (var os = opfEntry.Open())
            opfDoc = XDocument.Load(os);

        // Metadata
        var metaTitle = opfDoc.Descendants().FirstOrDefault(x => x.Name.LocalName == "title")?.Value?.Trim();
        var metaAuthor = opfDoc.Descendants().FirstOrDefault(x => x.Name.LocalName == "creator")?.Value?.Trim();
        if (!string.IsNullOrWhiteSpace(metaTitle)) doc.Title = metaTitle;
        if (!string.IsNullOrWhiteSpace(metaAuthor)) doc.Author = metaAuthor;

        // Manifest
        var manifest = new Dictionary<string, (string Href, string MediaType)>(StringComparer.OrdinalIgnoreCase);
        string? ncxHref = null;
        foreach (var item in opfDoc.Descendants().Where(x => x.Name.LocalName == "item"))
        {
            string? id = item.Attribute("id")?.Value;
            string? href = item.Attribute("href")?.Value;
            string mediaType = item.Attribute("media-type")?.Value ?? "";
            if (id != null && href != null)
            {
                string fullHref = ResolveZipPath(opfDir, WebUtility.UrlDecode(href));
                manifest[id] = (fullHref, mediaType);
                if (mediaType.Contains("dtbncx", StringComparison.OrdinalIgnoreCase) || href.EndsWith(".ncx", StringComparison.OrdinalIgnoreCase))
                    ncxHref = fullHref;
            }
        }

        // Parse NCX TOC labels mapped by target file path
        var tocByFile = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (ncxHref != null && entryLookup.TryGetValue(ncxHref, out var ncxEntry))
        {
            try
            {
                string ncxDir = ncxHref.Contains('/') ? ncxHref[..(ncxHref.LastIndexOf('/') + 1)] : "";
                using var ns = ncxEntry.Open();
                var ncxDoc = XDocument.Load(ns);
                foreach (var navPoint in ncxDoc.Descendants().Where(x => x.Name.LocalName == "navPoint"))
                {
                    string? label = navPoint.Descendants().FirstOrDefault(x => x.Name.LocalName == "text")?.Value?.Trim();
                    string? src = navPoint.Elements().FirstOrDefault(x => x.Name.LocalName == "content")?.Attribute("src")?.Value;
                    if (!string.IsNullOrWhiteSpace(label) && !string.IsNullOrWhiteSpace(src))
                    {
                        string fileOnly = src.Split('#')[0];
                        string resolved = ResolveZipPath(ncxDir, WebUtility.UrlDecode(fileOnly));
                        if (!tocByFile.ContainsKey(resolved))
                            tocByFile[resolved] = label;
                    }
                }
            }
            catch { }
        }

        // Spine
        var spineIds = opfDoc.Descendants()
            .Where(x => x.Name.LocalName == "itemref")
            .Select(x => x.Attribute("idref")?.Value)
            .Where(id => !string.IsNullOrEmpty(id))
            .ToList();

        foreach (var idref in spineIds)
        {
            if (idref == null || !manifest.TryGetValue(idref, out var item)) continue;
            if (!entryLookup.TryGetValue(item.Href, out var htmlEntry)) continue;

            int startBlockIdx = doc.Blocks.Count;
            string itemDir = item.Href.Contains('/') ? item.Href[..(item.Href.LastIndexOf('/') + 1)] : "";

            string html;
            using (var ms = new MemoryStream())
            {
                using (var hs = htmlEntry.Open()) hs.CopyTo(ms);
                (html, _) = EncodingService.DecodeBytes(ms.ToArray());
            }

            var bodyMatch = Regex.Match(html, @"<body[^>]*>(.*?)</body>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            string body = bodyMatch.Success ? bodyMatch.Groups[1].Value : html;

            ExtractHtmlBlocks(body, doc.Blocks, imgSrc =>
            {
                if (imgSrc.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return imgSrc;
                string resolved = ResolveZipPath(itemDir, imgSrc);
                if (!entryLookup.TryGetValue(resolved, out var imgEntry)) return null;
                if (imgEntry.Length > 4 * 1024 * 1024) return null; // skip huge >4MB raw images
                using var ims = new MemoryStream();
                using (var istream = imgEntry.Open()) istream.CopyTo(ims);
                string mime = Path.GetExtension(resolved).ToLowerInvariant() switch
                {
                    ".png" => "image/png",
                    ".gif" => "image/gif",
                    ".webp" => "image/webp",
                    ".svg" => "image/svg+xml",
                    _ => "image/jpeg"
                };
                return $"data:{mime};base64,{Convert.ToBase64String(ims.ToArray())}";
            });

            // Record TOC entry if this spine item had a matching NCX label and added content
            if (doc.Blocks.Count > startBlockIdx && tocByFile.TryGetValue(item.Href, out var tocTitle))
            {
                doc.Chapters.Add(new BookChapter(tocTitle, startBlockIdx, 1));
            }
        }

        return doc;
    }

    private static string ResolveZipPath(string baseDir, string relative)
    {
        relative = relative.Replace('\\', '/');
        if (relative.StartsWith('/')) return relative.TrimStart('/');
        var parts = (baseDir + relative).Split('/', StringSplitOptions.RemoveEmptyEntries);
        var stack = new Stack<string>();
        foreach (var p in parts)
        {
            if (p == ".") continue;
            if (p == "..") { if (stack.Count > 0) stack.Pop(); }
            else stack.Push(p);
        }
        return string.Join('/', stack.Reverse());
    }

    private static bool IsChapterHeading(string line)
    {
        if (line.Length < 2 || line.Length > 48) return false;
        if (line.EndsWith('，') || line.EndsWith('。') || line.EndsWith('、') || line.EndsWith('；')) return false;
        return ChapterRegex.IsMatch(line);
    }

    private static BookDocument ParsePdf(string filePath, string fallbackTitle, bool reflow)
    {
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

        // Collect PDF outline bookmarks first so we can recognize headings & map pages -> TOC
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
                // Drop standalone page number at very top or bottom of a PDF page
                if ((li == 0 || li == pageLines.Length - 1) && Regex.IsMatch(trimmed, @"^[-–—\s]*\d{1,4}[-–—\s]*$"))
                    continue;

                filteredLines.Add(trimmed);
                totalExtractedChars += trimmed.Length;
            }

            if (filteredLines.Count == 0) continue;

            // Convert page lines into blocks, preserving bookmark headings cleanly
            if (reflow)
            {
                ReflowPdfLines(filteredLines, bookmarkTitleSet, doc.Blocks);
            }
            else
            {
                foreach (var line in filteredLines)
                {
                    if (line.Length == 0) continue;
                    string compact = Regex.Replace(line, @"\s+", "");
                    if (bookmarkTitleSet.Contains(compact) || IsChapterHeading(line))
                        doc.Blocks.Add(new BookBlock("heading", line, 1));
                    else
                        doc.Blocks.Add(new BookBlock("paragraph", line));
                }
            }
        }

        // If the PDF is a pure scanned image PDF with virtually no extractable text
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

        // Map PDF bookmarks to exact block indices (prefer matching heading on target page)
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
            if (IsChapterHeading(p))
                blocks.Add(new BookBlock("heading", p, 1));
            else
                blocks.Add(new BookBlock("paragraph", p));
        }

        // Compute typical line length on this page to identify short paragraph-ending lines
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
            bool isHeading = (line.Length <= 42 && bookmarkTitles.Contains(compact)) || IsChapterHeading(line);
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

            // Table of contents dotted leader lines (e.g. "GitHub 与收获 . . . . . 5") stay on their own line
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
                if (IsAsciiWord(prevLast) && IsAsciiWord(nextFirst))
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

    /// <summary>
    /// Normalizes Kangxi Radicals (U+2E80..U+2FDF) and CJK Compatibility Ideographs (U+F900..U+FAFF)
    /// commonly emitted by LaTeX/XeTeX PDF ToUnicode CMaps into standard CJK Unified Ideographs,
    /// while preserving full-width CJK punctuation intact.
    /// </summary>
    private static string NormalizePdfText(string s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\uFEFF' || c == '\0') continue;
            if ((c >= '\u2E80' && c <= '\u2FDF') || (c >= '\uF900' && c <= '\uFAFF'))
            {
                sb.Append(c.ToString().Normalize(NormalizationForm.FormKC));
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    private static BookDocument ParsePalmDb(string filePath, string fallbackTitle, string? forcedEncoding, bool reflow)
    {
        byte[] data = File.ReadAllBytes(filePath);
        if (data.Length < 78)
            throw new InvalidDataException("無效的 PDB / UPDB 檔案（標頭長度不足）");

        string dbType = Encoding.ASCII.GetString(data, 60, 4);
        string creator = Encoding.ASCII.GetString(data, 64, 4);
        int numRecs = (data[76] << 8) | data[77];

        if (numRecs <= 0 || 78 + numRecs * 8 > data.Length)
            throw new InvalidDataException("無效的 PDB / UPDB 紀錄表");

        var offsets = new int[numRecs + 1];
        for (int i = 0; i < numRecs; i++)
        {
            int pos = 78 + i * 8;
            uint off = ((uint)data[pos] << 24) | ((uint)data[pos + 1] << 16) | ((uint)data[pos + 2] << 8) | data[pos + 3];
            offsets[i] = (int)Math.Min(off, (uint)data.Length);
        }
        offsets[numRecs] = data.Length;

        byte[] GetRecord(int idx)
        {
            int start = offsets[idx];
            int end = Math.Max(start, offsets[idx + 1]);
            int len = end - start;
            var buf = new byte[len];
            Buffer.BlockCopy(data, start, buf, 0, len);
            return buf;
        }

        // Case 1: Haodoo Unicode PDB (BOOK / MTIU) or Haodoo Big5 PDB (BOOK / MTIT)
        if (dbType == "BOOK" && (creator == "MTIU" || creator == "MTIT"))
        {
            bool isUnicode = creator == "MTIU";
            Encoding textEnc = isUnicode ? Encoding.Unicode : Encoding.GetEncoding(950);

            var doc = new BookDocument
            {
                Title = fallbackTitle,
                Format = isUnicode ? "updb" : "pdb",
                DetectedEncoding = isUnicode ? "UTF-16LE (Haodoo UPDB)" : "Big5 (Haodoo PDB)"
            };

            byte[] rec0 = GetRecord(0);
            int chapterCount = Math.Max(0, numRecs - 1);
            var tocTitles = new List<string>();

            if (rec0.Length > 8)
            {
                byte[] headerPayload = rec0[8..];
                List<byte[]> parts = isUnicode
                    ? SplitByteSequence(headerPayload, new byte[] { 0x1B, 0x00 })
                    : SplitByteSequence(headerPayload, new byte[] { 0x1B });

                if (parts.Count > 0 && parts[0].Length > 0)
                {
                    string parsedTitle = CleanHaodooText(textEnc.GetString(parts[0])).Trim();
                    if (!string.IsNullOrWhiteSpace(parsedTitle))
                        doc.Title = parsedTitle;
                }

                if (parts.Count > 3 && parts[3].Length > 0)
                {
                    string countStr = Encoding.ASCII.GetString(parts[3]).Trim('\0', ' ', '\r', '\n');
                    if (int.TryParse(countStr, out int parsedCount) && parsedCount > 0)
                        chapterCount = Math.Min(parsedCount, numRecs - 1);
                }

                if (parts.Count > 4)
                {
                    if (isUnicode)
                    {
                        string tocRaw = CleanHaodooText(textEnc.GetString(parts[4]));
                        foreach (var line in tocRaw.Split('\n'))
                        {
                            string t = line.Trim();
                            if (t.Length > 0) tocTitles.Add(t);
                        }
                    }
                    else
                    {
                        // MTIT separates chapter titles either by 0x1B (extra parts) or by newlines
                        for (int p = 4; p < parts.Count; p++)
                        {
                            string chunk = CleanHaodooText(textEnc.GetString(parts[p]));
                            foreach (var line in chunk.Split('\n'))
                            {
                                string t = line.Trim();
                                if (t.Length > 0) tocTitles.Add(t);
                            }
                        }
                    }
                }
            }

            // Read chapter records 1 .. chapterCount (skip trailing 0xFFFF bookmark record)
            for (int r = 1; r <= chapterCount && r < numRecs; r++)
            {
                byte[] rec = GetRecord(r);
                if (rec.Length == 0 || (rec.Length <= 4 && rec[0] == 0xFF)) continue;

                string rawText = CleanHaodooText(textEnc.GetString(rec));
                string? tocTitle = (r - 1 < tocTitles.Count) ? tocTitles[r - 1] : null;
                int chapterBlockStart = doc.Blocks.Count;

                var lines = rawText.Split('\n');
                int startLineIdx = 0;

                // Skip leading blank lines
                while (startLineIdx < lines.Length && string.IsNullOrWhiteSpace(lines[startLineIdx]))
                    startLineIdx++;

                if (!string.IsNullOrWhiteSpace(tocTitle))
                {
                    doc.Blocks.Add(new BookBlock("heading", tocTitle, 1));
                    doc.Chapters.Add(new BookChapter(tocTitle, chapterBlockStart, 1));

                    // Avoid duplicating the chapter heading if the first body line repeats it
                    if (startLineIdx < lines.Length &&
                        lines[startLineIdx].Trim().Equals(tocTitle, StringComparison.Ordinal))
                    {
                        startLineIdx++;
                    }
                }

                var remaining = startLineIdx < lines.Length ? lines[startLineIdx..] : Array.Empty<string>();
                if (reflow)
                {
                    ReflowLinesToBlocks(remaining, doc.Blocks);
                }
                else
                {
                    foreach (var line in remaining)
                    {
                        string trimmed = line.Trim();
                        if (trimmed.Length == 0) continue;
                        doc.Blocks.Add(new BookBlock("paragraph", trimmed));
                    }
                }
            }

            return doc;
        }

        // Case 2: Standard PalmDOC (TEXt / REAd) — uncompressed (1) or LZ77 compressed (2)
        if (dbType == "TEXt" && creator == "REAd")
        {
            byte[] rec0 = GetRecord(0);
            int compression = rec0.Length >= 2 ? ((rec0[0] << 8) | rec0[1]) : 1;
            int textRecCount = rec0.Length >= 10 ? ((rec0[8] << 8) | rec0[9]) : (numRecs - 1);
            textRecCount = Math.Min(textRecCount, numRecs - 1);

            using var ms = new MemoryStream();
            for (int r = 1; r <= textRecCount; r++)
            {
                byte[] rec = GetRecord(r);
                if (compression == 2)
                {
                    byte[] decomp = DecompressPalmDocLz77(rec);
                    ms.Write(decomp, 0, decomp.Length);
                }
                else
                {
                    ms.Write(rec, 0, rec.Length);
                }
            }

            var (decoded, encName) = EncodingService.DecodeBytes(ms.ToArray(), forcedEncoding);
            string cleaned = CleanHaodooText(decoded);
            string pdbTitle = EncodingService.DecodeBytes(data[..32].TakeWhile(b => b != 0).ToArray()).Text.Trim();
            var doc = ParseRawText(cleaned, string.IsNullOrWhiteSpace(pdbTitle) ? fallbackTitle : pdbTitle, $"{encName} (PalmDOC)", reflow);
            doc.Format = "pdb";
            return doc;
        }

        throw new InvalidDataException($"不支援的 PalmDB 格式（Type={dbType}, Creator={creator}）");
    }

    private static BookDocument ParseMobi(string filePath, string fallbackTitle, string? forcedEncoding, bool reflow)
    {
        byte[] data = File.ReadAllBytes(filePath);
        if (data.Length < 78)
            throw new InvalidDataException("無效的 MOBI 檔案（標頭長度不足）");

        string dbType = Encoding.ASCII.GetString(data, 60, 4);
        string creator = Encoding.ASCII.GetString(data, 64, 4);

        // If a .prc file is actually a Haodoo/PalmDOC PDB, delegate cleanly
        if (dbType == "TEXt" && creator == "REAd")
            return ParsePalmDb(filePath, fallbackTitle, forcedEncoding, reflow);

        int numRecs = ReadUInt16BE(data, 76);
        if (numRecs <= 1 || 78 + numRecs * 8 > data.Length)
            throw new InvalidDataException("無效的 MOBI 紀錄表");

        var offsets = new int[numRecs + 1];
        for (int i = 0; i < numRecs; i++)
        {
            uint off = ReadUInt32BE(data, 78 + i * 8);
            offsets[i] = (int)Math.Min(off, (uint)data.Length);
        }
        offsets[numRecs] = data.Length;

        byte[] GetRecord(int idx)
        {
            int start = offsets[idx];
            int end = Math.Max(start, offsets[idx + 1]);
            int len = end - start;
            var buf = new byte[len];
            Buffer.BlockCopy(data, start, buf, 0, len);
            return buf;
        }

        byte[] rec0 = GetRecord(0);
        if (rec0.Length < 16)
            throw new InvalidDataException("無效的 MOBI Record 0 標頭");

        int compression = ReadUInt16BE(rec0, 0);
        uint textLength = ReadUInt32BE(rec0, 4);
        int textRecordCount = ReadUInt16BE(rec0, 8);
        int encryptionType = ReadUInt16BE(rec0, 12);

        if (encryptionType != 0)
            throw new InvalidDataException("此 MOBI / AZW 檔案受 DRM 加密保護，無法直接讀取（僅支援無 DRM 檔案）");

        if (compression != 1 && compression != 2)
        {
            if (compression == 17480)
                throw new InvalidDataException("此 MOBI 檔案使用 Huff/CDIC 壓縮格式，目前暫不支援（建議轉為 EPUB 或一般 MOBI）");
            throw new InvalidDataException($"不支援的 MOBI 壓縮類型（code={compression}）");
        }

        string title = fallbackTitle;
        string author = "";
        int textEncodingCode = 65001;
        int extraDataFlags = 0;

        // Parse MOBI Header if present at offset 16
        if (rec0.Length >= 32 && Encoding.ASCII.GetString(rec0, 16, 4) == "MOBI")
        {
            int headerLen = (int)ReadUInt32BE(rec0, 20);
            textEncodingCode = (int)ReadUInt32BE(rec0, 28);

            // Full book title in MOBI header
            if (rec0.Length >= 92)
            {
                int fullNameOff = (int)ReadUInt32BE(rec0, 84);
                int fullNameLen = (int)ReadUInt32BE(rec0, 88);
                if (fullNameOff > 0 && fullNameLen > 0 && fullNameOff + fullNameLen <= rec0.Length)
                {
                    var nameBytes = rec0[fullNameOff..(fullNameOff + fullNameLen)];
                    string parsedName = (textEncodingCode == 65001
                        ? Encoding.UTF8.GetString(nameBytes)
                        : EncodingService.DecodeBytes(nameBytes).Text).Trim('\0', ' ');
                    if (!string.IsNullOrWhiteSpace(parsedName))
                        title = parsedName;
                }
            }

            // Extra trailing data flags (present in MOBI6 / KF8 headers >= 228 bytes)
            if (headerLen >= 228 && rec0.Length >= 244)
            {
                extraDataFlags = ReadUInt16BE(rec0, 242);
            }

            // EXTH metadata (Author = 100, Updated Title = 503)
            if (rec0.Length >= 132)
            {
                uint exthFlags = ReadUInt32BE(rec0, 128);
                int exthStart = 16 + headerLen;
                if ((exthFlags & 0x40) != 0 && exthStart + 12 <= rec0.Length &&
                    Encoding.ASCII.GetString(rec0, exthStart, 4) == "EXTH")
                {
                    int exthCount = (int)ReadUInt32BE(rec0, exthStart + 8);
                    int pos = exthStart + 12;
                    for (int e = 0; e < exthCount && pos + 8 <= rec0.Length; e++)
                    {
                        uint recType = ReadUInt32BE(rec0, pos);
                        int recLen = (int)ReadUInt32BE(rec0, pos + 4);
                        if (recLen < 8 || pos + recLen > rec0.Length) break;

                        if (recType == 100 || recType == 503)
                        {
                            var valBytes = rec0[(pos + 8)..(pos + recLen)];
                            string val = (textEncodingCode == 65001
                                ? Encoding.UTF8.GetString(valBytes)
                                : EncodingService.DecodeBytes(valBytes).Text).Trim('\0', ' ');
                            if (!string.IsNullOrWhiteSpace(val))
                            {
                                if (recType == 100 && string.IsNullOrEmpty(author)) author = val;
                                else if (recType == 503) title = val;
                            }
                        }
                        pos += recLen;
                    }
                }
            }
        }
        else
        {
            // Fallback to PalmDB 32-byte title
            var pdbNameBytes = data[..32].TakeWhile(b => b != 0).ToArray();
            if (pdbNameBytes.Length > 0)
            {
                string pdbTitle = EncodingService.DecodeBytes(pdbNameBytes).Text.Trim();
                if (!string.IsNullOrWhiteSpace(pdbTitle)) title = pdbTitle;
            }
        }

        // Decompress text records 1 .. textRecordCount
        int actualCount = Math.Min(textRecordCount, numRecs - 1);
        using var ms = new MemoryStream((int)Math.Min(textLength > 0 ? textLength : (uint)data.Length, 32 * 1024 * 1024));
        for (int r = 1; r <= actualCount; r++)
        {
            byte[] rawRec = GetRecord(r);
            int cleanLen = StripMobiExtraDataLength(rawRec, extraDataFlags);
            if (cleanLen <= 0) continue;

            byte[] payload = cleanLen == rawRec.Length ? rawRec : rawRec[..cleanLen];
            if (compression == 2)
            {
                byte[] decomp = DecompressPalmDocLz77(payload);
                ms.Write(decomp, 0, decomp.Length);
            }
            else
            {
                ms.Write(payload, 0, payload.Length);
            }
        }

        byte[] allBytes = ms.ToArray();
        if (textLength > 0 && textLength < allBytes.Length)
            allBytes = allBytes[..(int)textLength];

        string effectiveEnc = !string.IsNullOrWhiteSpace(forcedEncoding) && !forcedEncoding.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? forcedEncoding
            : (textEncodingCode == 65001 ? "utf-8" : "auto");

        var (decoded, encName) = EncodingService.DecodeBytes(allBytes, effectiveEnc);
        decoded = CleanHaodooText(decoded);

        // Most MOBI files store HTML markup inside the text stream
        bool looksLikeHtml = Regex.IsMatch(decoded.Length > 4000 ? decoded[..4000] : decoded,
            @"<(?:html|body|p|div|br|h[1-4]|mbp:pagebreak)\b", RegexOptions.IgnoreCase);

        if (looksLikeHtml)
        {
            var doc = new BookDocument
            {
                Title = title,
                Author = author,
                Format = "mobi",
                DetectedEncoding = $"{encName} (MOBI)"
            };

            string html = Regex.Replace(decoded, @"<mbp:pagebreak\s*/?>", "<br/>", RegexOptions.IgnoreCase);
            var bodyMatch = Regex.Match(html, @"<body[^>]*>(.*?)</body>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            string body = bodyMatch.Success ? bodyMatch.Groups[1].Value : html;

            ExtractHtmlBlocks(body, doc.Blocks, null);
            return doc;
        }
        else
        {
            var doc = ParseRawText(decoded, title, $"{encName} (MOBI)", reflow);
            doc.Author = author;
            doc.Format = "mobi";
            return doc;
        }
    }

    private static int StripMobiExtraDataLength(byte[] rec, int extraFlags)
    {
        int end = rec.Length;
        if (extraFlags == 0 || end == 0) return end;

        // Bits 1..15: each enabled bit appends a trailing block whose backward-encoded varint size sits at the end
        for (int bit = 15; bit >= 1; bit--)
        {
            if ((extraFlags & (1 << bit)) == 0) continue;
            if (end <= 0) break;
            int size = 0;
            int shift = 0;
            int pos = end - 1;
            while (pos >= 0 && shift < 28)
            {
                byte b = rec[pos--];
                size |= (b & 0x7F) << shift;
                shift += 7;
                if ((b & 0x80) != 0) break;
            }
            if (size > 0 && size <= end)
                end -= size;
            else
                break;
        }

        // Bit 0: multibyte character overlap bytes at the very end
        if ((extraFlags & 1) != 0 && end > 0)
        {
            int overlap = (rec[end - 1] & 0x03) + 1;
            if (overlap <= end) end -= overlap;
        }

        return Math.Max(0, end);
    }

    private static int ReadUInt16BE(byte[] data, int offset) =>
        (data[offset] << 8) | data[offset + 1];

    private static uint ReadUInt32BE(byte[] data, int offset) =>
        ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16) | ((uint)data[offset + 2] << 8) | data[offset + 3];

    private static List<byte[]> SplitByteSequence(byte[] source, byte[] delimiter)
    {
        var result = new List<byte[]>();
        int start = 0;
        int dLen = delimiter.Length;
        int i = 0;
        while (i <= source.Length - dLen)
        {
            bool match = true;
            for (int k = 0; k < dLen; k++)
            {
                if (source[i + k] != delimiter[k]) { match = false; break; }
            }
            if (match)
            {
                var part = new byte[i - start];
                Buffer.BlockCopy(source, start, part, 0, part.Length);
                result.Add(part);
                i += dLen;
                start = i;
            }
            else
            {
                i++;
            }
        }
        var tail = new byte[source.Length - start];
        Buffer.BlockCopy(source, start, tail, 0, tail.Length);
        result.Add(tail);
        return result;
    }

    private static byte[] DecompressPalmDocLz77(byte[] input)
    {
        var output = new List<byte>(input.Length * 2);
        int i = 0;
        while (i < input.Length)
        {
            byte c = input[i++];
            if (c == 0 || (c >= 0x09 && c <= 0x7F))
            {
                output.Add(c);
            }
            else if (c >= 0x01 && c <= 0x08)
            {
                for (int k = 0; k < c && i < input.Length; k++)
                    output.Add(input[i++]);
            }
            else if (c >= 0xC0)
            {
                output.Add(0x20);
                output.Add((byte)(c ^ 0x80));
            }
            else if (c >= 0x80 && c <= 0xBF && i < input.Length)
            {
                int pair = ((c << 8) | input[i++]) & 0x3FFF;
                int dist = pair >> 3;
                int len = (pair & 0x07) + 3;
                for (int k = 0; k < len; k++)
                {
                    int srcIdx = output.Count - dist;
                    output.Add(srcIdx >= 0 && srcIdx < output.Count ? output[srcIdx] : (byte)0x20);
                }
            }
        }
        return output.ToArray();
    }

    /// <summary>
    /// Cleans Haodoo UPDB/PDB text: strips BOM/NUL control bytes and normalizes
    /// vertical presentation-form punctuation into standard CJK punctuation so
    /// both vertical-rl and horizontal-tb render crisply on any Windows font.
    /// </summary>
    private static string CleanHaodooText(string s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\uFEFF' || c == '\0' || c == '\x1B') continue;
            if (c == '\r') continue;
            sb.Append(c switch
            {
                '﹁' => '「',
                '﹂' => '」',
                '﹃' => '『',
                '﹄' => '』',
                '︵' => '（',
                '︶' => '）',
                '︽' => '《',
                '︾' => '》',
                '︿' => '〈',
                '﹀' => '〉',
                '︹' => '〔',
                '︺' => '〕',
                '︻' => '【',
                '︼' => '】',
                '︱' => '—',
                '︲' => '—',
                '︙' => '…',
                '︑' => '、',
                '︒' => '。',
                '︔' => '；',
                '︓' => '：',
                '︕' => '！',
                '︖' => '？',
                _ => c
            });
        }
        return sb.ToString();
    }

    private static void FinalizeDocument(BookDocument doc)
    {
        int totalChars = 0;
        var sampleSb = new StringBuilder(4096);

        // If no chapters were explicitly populated (e.g. from EPUB NCX), build from heading blocks
        bool buildChapters = doc.Chapters.Count == 0;

        for (int i = 0; i < doc.Blocks.Count; i++)
        {
            var b = doc.Blocks[i];
            totalChars += b.Text.Length;
            if (sampleSb.Length < 4000 && b.Text.Length > 0)
                sampleSb.Append(b.Text);

            if (buildChapters && b.Type == "heading")
            {
                doc.Chapters.Add(new BookChapter(b.Text, i, Math.Max(1, b.Level)));
            }
        }

        doc.TotalChars = totalChars;
        doc.IsLikelySimplified = EncodingService.IsLikelySimplified(sampleSb.ToString());
    }
}
