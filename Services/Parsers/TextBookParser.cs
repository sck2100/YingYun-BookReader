using System.IO;

namespace ModernBookReader.Services.Parsers;

public sealed class TextBookParser : IBookParser
{
    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".txt" };

    public BookDocument Parse(string filePath, BookParseOptions options)
    {
        byte[] bytes = File.ReadAllBytes(filePath);
        var (text, encName) = EncodingService.DecodeBytes(bytes, options.ForcedEncoding);
        string title = Path.GetFileNameWithoutExtension(filePath);
        return ParseRawText(text, title, encName, options.Reflow);
    }

    public static BookDocument ParseRawText(string text, string title, string encName, bool reflow)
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
            ParserCommon.ReflowLinesToBlocks(rawLines, doc.Blocks);
        }
        else
        {
            foreach (var raw in rawLines)
            {
                string trimmed = raw.Trim();
                if (trimmed.Length == 0) continue;
                if (ParserCommon.IsChapterHeading(trimmed))
                    doc.Blocks.Add(new BookBlock("heading", trimmed, 1));
                else
                    doc.Blocks.Add(new BookBlock("paragraph", trimmed));
            }
        }

        return doc;
    }
}
