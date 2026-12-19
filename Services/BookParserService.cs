using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using ModernBookReader.Services.Parsers;

namespace ModernBookReader.Services;

public record BookBlock(
    string Type,
    string Text,
    int Level = 0,
    string? ImageData = null,
    string? Meta = null,
    string? RichText = null);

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

/// <summary>
/// Central facade that dispatches each book format to its dedicated IBookParser module
/// under Services/Parsers/ for clean long-term maintainability.
/// </summary>
public static class BookParserService
{
    private static readonly HttpClient SharedHttp = CreateHttpClient();
    private static readonly TextBookParser DefaultTextParser = new();
    private static readonly Dictionary<string, IBookParser> ParserRegistry = BuildRegistry(
        DefaultTextParser,
        new MarkdownBookParser(),
        new HtmlBookParser(),
        new EpubBookParser(),
        new DocxBookParser(),
        new PdfBookParser(),
        new PalmDbBookParser(),
        new MobiBookParser());

    private static Dictionary<string, IBookParser> BuildRegistry(params IBookParser[] parsers)
    {
        var map = new Dictionary<string, IBookParser>(StringComparer.OrdinalIgnoreCase);
        foreach (var parser in parsers)
        {
            foreach (var ext in parser.Extensions)
                map[ext] = parser;
        }
        return map;
    }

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

    public static BookDocument ParseFile(string filePath, string? forcedEncoding = null, bool reflow = false)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException("找不到指定檔案", filePath);

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        var parser = ParserRegistry.TryGetValue(ext, out var matched) ? matched : DefaultTextParser;
        var doc = parser.Parse(filePath, new BookParseOptions(forcedEncoding, reflow));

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
            ? (string.IsNullOrWhiteSpace(uri.AbsolutePath.Trim('/'))
                ? uri.Host
                : WebUtility.UrlDecode(Path.GetFileName(uri.AbsolutePath.TrimEnd('/'))))
            : url;

        BookDocument doc;
        if (mediaType != null && mediaType.Contains("text/plain", StringComparison.OrdinalIgnoreCase))
        {
            var (text, enc) = EncodingService.DecodeBytes(bytes, forcedEncoding ?? headerCharset);
            doc = TextBookParser.ParseRawText(text, fallbackTitle, enc, false);
            doc.Format = "txt";
        }
        else
        {
            doc = HtmlBookParser.ParseHtmlBytes(bytes, fallbackTitle, forcedEncoding ?? headerCharset, preferArticle: true);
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
            // Never alter source code blocks during Simplified/Traditional conversion
            if (b.Type == "code") continue;
            string newText = string.IsNullOrEmpty(b.Text) ? b.Text : converter.Convert(b.Text, mode, useTwPhrases);
            string? newRich = string.IsNullOrEmpty(b.RichText) ? b.RichText : converter.Convert(b.RichText, mode, useTwPhrases);
            if (newText != b.Text || newRich != b.RichText)
            {
                doc.Blocks[i] = b with { Text = newText, RichText = newRich };
            }
        }
        for (int i = 0; i < doc.Chapters.Count; i++)
        {
            var c = doc.Chapters[i];
            doc.Chapters[i] = c with { Title = converter.Convert(c.Title, mode, useTwPhrases) };
        }
    }

    private static void FinalizeDocument(BookDocument doc)
    {
        int totalChars = 0;
        var sampleSb = new StringBuilder(4096);
        bool buildChapters = doc.Chapters.Count == 0;

        for (int i = 0; i < doc.Blocks.Count; i++)
        {
            var b = doc.Blocks[i];
            totalChars += b.Text.Length;
            if (sampleSb.Length < 4000 && b.Text.Length > 0 && b.Type != "code")
                sampleSb.Append(b.Text);

            if (buildChapters && b.Type == "heading")
            {
                doc.Chapters.Add(new BookChapter(b.Text, i, Math.Clamp(b.Level, 1, 3)));
            }
        }

        doc.TotalChars = totalChars;
        doc.IsLikelySimplified = EncodingService.IsLikelySimplified(sampleSb.ToString());
    }
}
