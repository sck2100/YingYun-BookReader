using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ModernBookReader.Services;

/// <summary>
/// Simplified/Traditional Chinese converter powered by Windows native LCMapStringEx
/// combined with Apache-2.0 OpenCC phrase dictionaries (STPhrases, TWPhrases, TWVariants, TSPhrases).
/// </summary>
public class ChineseConverterService
{
    private const uint LCMAP_SIMPLIFIED_CHINESE = 0x02000000;
    private const uint LCMAP_TRADITIONAL_CHINESE = 0x04000000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int LCMapStringEx(
        string? lpLocaleName,
        uint dwMapFlags,
        string lpSrcStr,
        int cchSrc,
        [Out] char[]? lpDestStr,
        int cchDest,
        IntPtr lpVersionInformation,
        IntPtr lpReserved,
        IntPtr sortHandle);

    private readonly Dictionary<char, List<(string Src, string Dst)>> _stPhrases = new();
    private readonly Dictionary<char, List<(string Src, string Dst)>> _twPhrases = new();
    private readonly Dictionary<char, List<(string Src, string Dst)>> _twVariants = new();
    private readonly Dictionary<char, List<(string Src, string Dst)>> _tsPhrases = new();
    private int _totalEntries;

    public ChineseConverterService(string dictDir)
    {
        LoadOpenCcDict(Path.Combine(dictDir, "STPhrases.txt"), _stPhrases);
        LoadOpenCcDict(Path.Combine(dictDir, "TWPhrases.txt"), _twPhrases);
        LoadOpenCcDict(Path.Combine(dictDir, "TWVariants.txt"), _twVariants);
        LoadOpenCcDict(Path.Combine(dictDir, "TSPhrases.txt"), _tsPhrases);

        SortBuckets(_stPhrases);
        SortBuckets(_twPhrases);
        SortBuckets(_twVariants);
        SortBuckets(_tsPhrases);
    }

    public int LoadedPhraseCount => _totalEntries;

    public string Convert(string input, string mode, bool useTwPhrases = true)
    {
        if (string.IsNullOrEmpty(input)) return input;

        return mode.ToLowerInvariant() switch
        {
            "s2t" => ConvertWithPhrasesAndCharMap(input, _stPhrases, LCMAP_TRADITIONAL_CHINESE),
            "s2tw" => ConvertS2Tw(input, useTwPhrases),
            "t2s" => ConvertWithPhrasesAndCharMap(input, _tsPhrases, LCMAP_SIMPLIFIED_CHINESE),
            _ => input
        };
    }

    private string ConvertS2Tw(string input, bool useTwPhrases)
    {
        string trad = ConvertWithPhrasesAndCharMap(input, _stPhrases, LCMAP_TRADITIONAL_CHINESE);
        if (useTwPhrases)
        {
            trad = ApplyPhraseDictOnly(trad, _twPhrases);
        }
        trad = ApplyPhraseDictOnly(trad, _twVariants);
        return trad;
    }

    /// <summary>
    /// Matches phrases longest-first directly on source text; unmatched spans are passed
    /// through Windows native LCMapStringEx so phrases are never double-converted.
    /// </summary>
    private static string ConvertWithPhrasesAndCharMap(
        string text,
        Dictionary<char, List<(string Src, string Dst)>> phraseIndex,
        uint mapFlags)
    {
        if (string.IsNullOrEmpty(text)) return text;
        if (phraseIndex.Count == 0) return MapString(text, mapFlags);

        var result = new StringBuilder(text.Length);
        var unmatched = new StringBuilder(256);

        void FlushUnmatched()
        {
            if (unmatched.Length == 0) return;
            result.Append(MapString(unmatched.ToString(), mapFlags));
            unmatched.Clear();
        }

        int i = 0;
        int n = text.Length;
        while (i < n)
        {
            char c = text[i];
            if (phraseIndex.TryGetValue(c, out var candidates))
            {
                bool matched = false;
                for (int k = 0; k < candidates.Count; k++)
                {
                    var (src, dst) = candidates[k];
                    if (i + src.Length <= n && string.CompareOrdinal(text, i, src, 0, src.Length) == 0)
                    {
                        FlushUnmatched();
                        result.Append(dst);
                        i += src.Length;
                        matched = true;
                        break;
                    }
                }
                if (matched) continue;
            }
            unmatched.Append(c);
            i++;
        }

        FlushUnmatched();
        return result.ToString();
    }

    private static string ApplyPhraseDictOnly(string text, Dictionary<char, List<(string Src, string Dst)>> index)
    {
        if (string.IsNullOrEmpty(text) || index.Count == 0) return text;

        var sb = new StringBuilder(text.Length);
        int i = 0;
        int n = text.Length;
        while (i < n)
        {
            char c = text[i];
            if (index.TryGetValue(c, out var candidates))
            {
                bool matched = false;
                for (int k = 0; k < candidates.Count; k++)
                {
                    var (src, dst) = candidates[k];
                    if (i + src.Length <= n && string.CompareOrdinal(text, i, src, 0, src.Length) == 0)
                    {
                        sb.Append(dst);
                        i += src.Length;
                        matched = true;
                        break;
                    }
                }
                if (matched) continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    private static string MapString(string src, uint flags)
    {
        if (string.IsNullOrEmpty(src)) return src;
        const int chunkSize = 250_000;
        if (src.Length <= chunkSize)
            return MapChunk(src, flags);

        var sb = new StringBuilder(src.Length);
        for (int i = 0; i < src.Length; i += chunkSize)
        {
            int len = Math.Min(chunkSize, src.Length - i);
            sb.Append(MapChunk(src.Substring(i, len), flags));
        }
        return sb.ToString();
    }

    private static string MapChunk(string src, uint flags)
    {
        int needed = LCMapStringEx("zh-TW", flags, src, src.Length, null, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (needed <= 0) return src;
        var buf = new char[needed];
        int written = LCMapStringEx("zh-TW", flags, src, src.Length, buf, needed, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        return written > 0 ? new string(buf, 0, written) : src;
    }

    private void LoadOpenCcDict(string path, Dictionary<char, List<(string Src, string Dst)>> index)
    {
        if (!File.Exists(path)) return;
        var seen = new HashSet<string>();

        foreach (var rawLine in File.ReadLines(path, Encoding.UTF8))
        {
            var line = rawLine.Trim();
            if (line.Length < 3 || line.StartsWith('#')) continue;
            int tab = line.IndexOf('\t');
            if (tab <= 0 || tab >= line.Length - 1) continue;

            string src = line[..tab].Trim();
            string rhs = line[(tab + 1)..].Trim();
            // OpenCC may list multiple space-separated candidates; take the primary first one
            int space = rhs.IndexOf(' ');
            string dst = space > 0 ? rhs[..space] : rhs;

            if (src.Length == 0 || dst.Length == 0 || src == dst) continue;
            if (!seen.Add(src)) continue;

            char first = src[0];
            if (!index.TryGetValue(first, out var list))
            {
                list = new List<(string, string)>();
                index[first] = list;
            }
            list.Add((src, dst));
            _totalEntries++;
        }
    }

    private static void SortBuckets(Dictionary<char, List<(string Src, string Dst)>> index)
    {
        foreach (var list in index.Values)
            list.Sort((a, b) => b.Src.Length.CompareTo(a.Src.Length));
    }
}
