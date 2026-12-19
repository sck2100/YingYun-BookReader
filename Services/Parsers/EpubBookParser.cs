using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ModernBookReader.Services.Parsers;

public sealed class EpubBookParser : IBookParser
{
    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".epub" };

    public BookDocument Parse(string filePath, BookParseOptions options)
    {
        string fallbackTitle = Path.GetFileNameWithoutExtension(filePath);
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

        var metaTitle = opfDoc.Descendants().FirstOrDefault(x => x.Name.LocalName == "title")?.Value?.Trim();
        var metaAuthor = opfDoc.Descendants().FirstOrDefault(x => x.Name.LocalName == "creator")?.Value?.Trim();
        if (!string.IsNullOrWhiteSpace(metaTitle)) doc.Title = metaTitle;
        if (!string.IsNullOrWhiteSpace(metaAuthor)) doc.Author = metaAuthor;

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

            HtmlBookParser.ExtractHtmlBlocks(body, doc.Blocks, imgSrc =>
            {
                if (imgSrc.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return imgSrc;
                string resolved = ResolveZipPath(itemDir, imgSrc);
                if (!entryLookup.TryGetValue(resolved, out var imgEntry)) return null;
                if (imgEntry.Length > 4 * 1024 * 1024) return null;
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
}
