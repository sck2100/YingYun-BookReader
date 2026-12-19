using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ModernBookReader.Services.Parsers;

public sealed class HtmlBookParser : IBookParser
{
    private static readonly Regex MetaCharsetRegex = new(
        @"<meta[^>]+charset\s*=\s*[""']?\s*([a-zA-Z0-9_\-]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".html", ".htm" };

    public BookDocument Parse(string filePath, BookParseOptions options)
    {
        byte[] bytes = File.ReadAllBytes(filePath);
        string title = Path.GetFileNameWithoutExtension(filePath);
        return ParseHtmlBytes(bytes, title, options.ForcedEncoding, preferArticle: false);
    }

    public static BookDocument ParseHtmlBytes(byte[] bytes, string fallbackTitle, string? forcedEncoding, bool preferArticle)
    {
        string? effectiveForced = forcedEncoding;
        if (string.IsNullOrWhiteSpace(effectiveForced) || effectiveForced.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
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
            string parsedTitle = ParserCommon.NormalizeWhitespace(
                WebUtility.HtmlDecode(Regex.Replace(titleMatch.Groups[1].Value, "<[^>]+>", "")));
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

    public static void ExtractHtmlBlocks(string html, List<BookBlock> blocks, Func<string, string?>? imageResolver)
    {
        html = Regex.Replace(html, @"<!--.*?-->", "", RegexOptions.Singleline);
        html = Regex.Replace(html, @"<(script|style|noscript|svg|iframe|nav|footer|aside)\b[^>]*>.*?</\1>", "", RegexOptions.IgnoreCase | RegexOptions.Singleline);

        var tokenRegex = new Regex(
            @"(<h([1-4])\b[^>]*>.*?</h\2>)|(<blockquote\b[^>]*>.*?</blockquote>)|(<pre\b[^>]*>.*?</pre>)|(<hr\s*/?>)|(<img\b[^>]*>)|(<(?:p|div|li|tr|section|article|dt|dd)\b[^>]*>)|(</(?:p|div|li|tr|section|article|dt|dd)>)|(<br\s*/?>)",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        int lastPos = 0;
        var currentChunk = new StringBuilder();

        void FlushChunk()
        {
            if (currentChunk.Length == 0) return;
            string text = StripTagsAndDecode(currentChunk.ToString());
            currentChunk.Clear();
            if (text.Length == 0) return;
            if (ParserCommon.IsChapterHeading(text))
                blocks.Add(new BookBlock("heading", text, 1));
            else
                blocks.Add(new BookBlock("paragraph", text));
        }

        foreach (Match m in tokenRegex.Matches(html))
        {
            if (m.Index > lastPos)
                currentChunk.Append(html, lastPos, m.Index - lastPos);

            if (m.Groups[1].Success) // <h1>-<h4>
            {
                FlushChunk();
                int level = int.Parse(m.Groups[2].Value);
                string hText = StripTagsAndDecode(m.Groups[1].Value);
                if (hText.Length > 0)
                    blocks.Add(new BookBlock("heading", hText, level));
            }
            else if (m.Groups[3].Success) // <blockquote>
            {
                FlushChunk();
                string qText = StripTagsAndDecode(m.Groups[3].Value);
                if (qText.Length > 0)
                    blocks.Add(new BookBlock("quote", qText));
            }
            else if (m.Groups[4].Success) // <pre>
            {
                FlushChunk();
                string rawCode = WebUtility.HtmlDecode(Regex.Replace(m.Groups[4].Value, @"<[^>]+>", ""))
                    .Replace("\r\n", "\n").Replace("\r", "\n");
                foreach (var cl in rawCode.Split('\n'))
                {
                    if (cl.Trim().Length > 0)
                        blocks.Add(new BookBlock("code", cl.TrimEnd()));
                }
            }
            else if (m.Groups[5].Success) // <hr>
            {
                FlushChunk();
                blocks.Add(new BookBlock("divider", ""));
            }
            else if (m.Groups[6].Success) // <img>
            {
                if (imageResolver != null)
                {
                    var srcMatch = Regex.Match(m.Groups[6].Value, @"src\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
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
            else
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
        return ParserCommon.NormalizeWhitespace(decoded);
    }
}
