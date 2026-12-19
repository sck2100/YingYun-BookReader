using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ModernBookReader.Services.Parsers;

public sealed class DocxBookParser : IBookParser
{
    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".docx" };

    public BookDocument Parse(string filePath, BookParseOptions options)
    {
        string fallbackTitle = Path.GetFileNameWithoutExtension(filePath);
        var doc = new BookDocument
        {
            Title = fallbackTitle,
            Format = "docx",
            DetectedEncoding = "UTF-8 (DOCX)"
        };

        using var zip = ZipFile.OpenRead(filePath);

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
                else if (ParserCommon.IsChapterHeading(trimmed))
                    doc.Blocks.Add(new BookBlock("heading", trimmed, 1));
                else
                    doc.Blocks.Add(new BookBlock("paragraph", trimmed));
            }
        }

        return doc;
    }
}
