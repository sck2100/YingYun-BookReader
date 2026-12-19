using System.Text;
using System.Text.RegularExpressions;

namespace ModernBookReader.Services.Parsers;

public record BookParseOptions(string? ForcedEncoding = null, bool Reflow = false);

public interface IBookParser
{
    IReadOnlyCollection<string> Extensions { get; }
    BookDocument Parse(string filePath, BookParseOptions options);
}

public static class ParserCommon
{
    public static readonly Regex ChapterRegex = new(
        @"^(?:第[零一二三四五六七八九十百千萬兩○〇0-9]{1,8}[章節回部篇卷集話幕]|(?:序章|序言|楔子|前言|引子|目錄|尾聲|後記|跋|番外|附錄|終章|大結局)(?:[\s：:　].*)?|卷[零一二三四五六七八九十百0-9]{1,5}(?:[\s：:　].*)?|Chapter\s+[0-9IVXivx]+).*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool IsChapterHeading(string line)
    {
        if (line.Length < 2 || line.Length > 48) return false;
        if (line.EndsWith('，') || line.EndsWith('。') || line.EndsWith('、') || line.EndsWith('；')) return false;
        return ChapterRegex.IsMatch(line);
    }

    public static bool IsAsciiWord(char c) =>
        (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');

    public static bool EndsWithSentencePunct(char c) =>
        c is '。' or '！' or '？' or '」' or '』' or '”' or '…' or '：' or '）' or '》' or '.' or '!' or '?' or ':';

    public static string NormalizeWhitespace(string s) =>
        Regex.Replace(s, @"[ \t\r\n]+", " ").Trim();

    public static int ReadUInt16BE(byte[] data, int offset) =>
        (data[offset] << 8) | data[offset + 1];

    public static uint ReadUInt32BE(byte[] data, int offset) =>
        ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16) | ((uint)data[offset + 2] << 8) | data[offset + 3];

    public static List<byte[]> SplitByteSequence(byte[] source, byte[] delimiter)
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

    public static byte[] DecompressPalmDocLz77(byte[] input)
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

    public static string CleanHaodooText(string s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\uFEFF' || c == '\0' || c == '\x1B' || c == '\r') continue;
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

    public static void ReflowLinesToBlocks(string[] rawLines, List<BookBlock> blocks)
    {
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

            if (trimmed.Length == 0)
            {
                Flush();
                continue;
            }

            if (IsChapterHeading(trimmed))
            {
                Flush();
                blocks.Add(new BookBlock("heading", trimmed, 1));
                continue;
            }

            bool hasIndent = raw.StartsWith('\u3000') || raw.StartsWith("  ") || raw.StartsWith('\t');
            bool prevEndedCleanly = current.Length == 0 || EndsWithSentencePunct(current[^1]);

            if (current.Length > 0 && hasIndent && prevEndedCleanly)
            {
                Flush();
            }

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
                if (strongEnd || trimmed.Length > 45) Flush();
            }
            else
            {
                if (strongEnd && quoteDepth == 0 && trimmed.Length < wrapThreshold) Flush();
            }
        }

        Flush();
    }
}
