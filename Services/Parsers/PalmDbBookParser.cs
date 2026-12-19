using System.IO;
using System.Text;

namespace ModernBookReader.Services.Parsers;

public sealed class PalmDbBookParser : IBookParser
{
    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".updb", ".pdb" };

    public BookDocument Parse(string filePath, BookParseOptions options)
    {
        string fallbackTitle = Path.GetFileNameWithoutExtension(filePath);
        byte[] data = File.ReadAllBytes(filePath);
        if (data.Length < 78)
            throw new InvalidDataException("無效的 PDB / UPDB 檔案（標頭長度不足）");

        string dbType = Encoding.ASCII.GetString(data, 60, 4);
        string creator = Encoding.ASCII.GetString(data, 64, 4);
        int numRecs = ParserCommon.ReadUInt16BE(data, 76);

        if (numRecs <= 0 || 78 + numRecs * 8 > data.Length)
            throw new InvalidDataException("無效的 PDB / UPDB 紀錄表");

        var offsets = new int[numRecs + 1];
        for (int i = 0; i < numRecs; i++)
        {
            uint off = ParserCommon.ReadUInt32BE(data, 78 + i * 8);
            offsets[i] = (int)Math.Min(off, (uint)data.Length);
        }
        offsets[numRecs] = data.Length;

        byte[] GetRecord(int idx)
        {
            int start = offsets[idx];
            int end = Math.Max(start, offsets[idx + 1]);
            var buf = new byte[end - start];
            Buffer.BlockCopy(data, start, buf, 0, buf.Length);
            return buf;
        }

        // Case 1: Haodoo Unicode PDB (BOOK / MTIU) or Big5 PDB (BOOK / MTIT)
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
                    ? ParserCommon.SplitByteSequence(headerPayload, new byte[] { 0x1B, 0x00 })
                    : ParserCommon.SplitByteSequence(headerPayload, new byte[] { 0x1B });

                if (parts.Count > 0 && parts[0].Length > 0)
                {
                    string parsedTitle = ParserCommon.CleanHaodooText(textEnc.GetString(parts[0])).Trim();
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
                        string tocRaw = ParserCommon.CleanHaodooText(textEnc.GetString(parts[4]));
                        foreach (var line in tocRaw.Split('\n'))
                        {
                            string t = line.Trim();
                            if (t.Length > 0) tocTitles.Add(t);
                        }
                    }
                    else
                    {
                        for (int p = 4; p < parts.Count; p++)
                        {
                            string chunk = ParserCommon.CleanHaodooText(textEnc.GetString(parts[p]));
                            foreach (var line in chunk.Split('\n'))
                            {
                                string t = line.Trim();
                                if (t.Length > 0) tocTitles.Add(t);
                            }
                        }
                    }
                }
            }

            for (int r = 1; r <= chapterCount && r < numRecs; r++)
            {
                byte[] rec = GetRecord(r);
                if (rec.Length == 0 || (rec.Length <= 4 && rec[0] == 0xFF)) continue;

                string rawText = ParserCommon.CleanHaodooText(textEnc.GetString(rec));
                string? tocTitle = (r - 1 < tocTitles.Count) ? tocTitles[r - 1] : null;
                int chapterBlockStart = doc.Blocks.Count;

                var lines = rawText.Split('\n');
                int startLineIdx = 0;
                while (startLineIdx < lines.Length && string.IsNullOrWhiteSpace(lines[startLineIdx]))
                    startLineIdx++;

                if (!string.IsNullOrWhiteSpace(tocTitle))
                {
                    doc.Blocks.Add(new BookBlock("heading", tocTitle, 1));
                    doc.Chapters.Add(new BookChapter(tocTitle, chapterBlockStart, 1));
                    if (startLineIdx < lines.Length &&
                        lines[startLineIdx].Trim().Equals(tocTitle, StringComparison.Ordinal))
                    {
                        startLineIdx++;
                    }
                }

                var remaining = startLineIdx < lines.Length ? lines[startLineIdx..] : Array.Empty<string>();
                if (options.Reflow)
                {
                    ParserCommon.ReflowLinesToBlocks(remaining, doc.Blocks);
                }
                else
                {
                    foreach (var line in remaining)
                    {
                        string trimmed = line.Trim();
                        if (trimmed.Length > 0)
                            doc.Blocks.Add(new BookBlock("paragraph", trimmed));
                    }
                }
            }

            return doc;
        }

        // Case 2: Standard PalmDOC (TEXt / REAd)
        if (dbType == "TEXt" && creator == "REAd")
        {
            byte[] rec0 = GetRecord(0);
            int compression = rec0.Length >= 2 ? ParserCommon.ReadUInt16BE(rec0, 0) : 1;
            int textRecCount = rec0.Length >= 10 ? ParserCommon.ReadUInt16BE(rec0, 8) : (numRecs - 1);
            textRecCount = Math.Min(textRecCount, numRecs - 1);

            using var ms = new MemoryStream();
            for (int r = 1; r <= textRecCount; r++)
            {
                byte[] rec = GetRecord(r);
                if (compression == 2)
                {
                    byte[] decomp = ParserCommon.DecompressPalmDocLz77(rec);
                    ms.Write(decomp, 0, decomp.Length);
                }
                else
                {
                    ms.Write(rec, 0, rec.Length);
                }
            }

            var (decoded, encName) = EncodingService.DecodeBytes(ms.ToArray(), options.ForcedEncoding);
            string cleaned = ParserCommon.CleanHaodooText(decoded);
            string pdbTitle = EncodingService.DecodeBytes(data[..32].TakeWhile(b => b != 0).ToArray()).Text.Trim();
            var doc = TextBookParser.ParseRawText(
                cleaned,
                string.IsNullOrWhiteSpace(pdbTitle) ? fallbackTitle : pdbTitle,
                $"{encName} (PalmDOC)",
                options.Reflow);
            doc.Format = "pdb";
            return doc;
        }

        throw new InvalidDataException($"不支援的 PalmDB 格式（Type={dbType}, Creator={creator}）");
    }
}
