using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ModernBookReader.Services.Parsers;

public sealed class MobiBookParser : IBookParser
{
    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".mobi", ".azw", ".prc" };

    public BookDocument Parse(string filePath, BookParseOptions options)
    {
        string fallbackTitle = Path.GetFileNameWithoutExtension(filePath);
        byte[] data = File.ReadAllBytes(filePath);
        if (data.Length < 78)
            throw new InvalidDataException("無效的 MOBI 檔案（標頭長度不足）");

        string dbType = Encoding.ASCII.GetString(data, 60, 4);
        string creator = Encoding.ASCII.GetString(data, 64, 4);

        if (dbType == "TEXt" && creator == "REAd")
            return new PalmDbBookParser().Parse(filePath, options);

        int numRecs = ParserCommon.ReadUInt16BE(data, 76);
        if (numRecs <= 1 || 78 + numRecs * 8 > data.Length)
            throw new InvalidDataException("無效的 MOBI 紀錄表");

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

        byte[] rec0 = GetRecord(0);
        if (rec0.Length < 16)
            throw new InvalidDataException("無效的 MOBI Record 0 標頭");

        int compression = ParserCommon.ReadUInt16BE(rec0, 0);
        uint textLength = ParserCommon.ReadUInt32BE(rec0, 4);
        int textRecordCount = ParserCommon.ReadUInt16BE(rec0, 8);
        int encryptionType = ParserCommon.ReadUInt16BE(rec0, 12);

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

        if (rec0.Length >= 32 && Encoding.ASCII.GetString(rec0, 16, 4) == "MOBI")
        {
            int headerLen = (int)ParserCommon.ReadUInt32BE(rec0, 20);
            textEncodingCode = (int)ParserCommon.ReadUInt32BE(rec0, 28);

            if (rec0.Length >= 92)
            {
                int fullNameOff = (int)ParserCommon.ReadUInt32BE(rec0, 84);
                int fullNameLen = (int)ParserCommon.ReadUInt32BE(rec0, 88);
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

            if (headerLen >= 228 && rec0.Length >= 244)
                extraDataFlags = ParserCommon.ReadUInt16BE(rec0, 242);

            if (rec0.Length >= 132)
            {
                uint exthFlags = ParserCommon.ReadUInt32BE(rec0, 128);
                int exthStart = 16 + headerLen;
                if ((exthFlags & 0x40) != 0 && exthStart + 12 <= rec0.Length &&
                    Encoding.ASCII.GetString(rec0, exthStart, 4) == "EXTH")
                {
                    int exthCount = (int)ParserCommon.ReadUInt32BE(rec0, exthStart + 8);
                    int pos = exthStart + 12;
                    for (int e = 0; e < exthCount && pos + 8 <= rec0.Length; e++)
                    {
                        uint recType = ParserCommon.ReadUInt32BE(rec0, pos);
                        int recLen = (int)ParserCommon.ReadUInt32BE(rec0, pos + 4);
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
            var pdbNameBytes = data[..32].TakeWhile(b => b != 0).ToArray();
            if (pdbNameBytes.Length > 0)
            {
                string pdbTitle = EncodingService.DecodeBytes(pdbNameBytes).Text.Trim();
                if (!string.IsNullOrWhiteSpace(pdbTitle)) title = pdbTitle;
            }
        }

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
                byte[] decomp = ParserCommon.DecompressPalmDocLz77(payload);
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

        string effectiveEnc = !string.IsNullOrWhiteSpace(options.ForcedEncoding) && !options.ForcedEncoding.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? options.ForcedEncoding
            : (textEncodingCode == 65001 ? "utf-8" : "auto");

        var (decoded, encName) = EncodingService.DecodeBytes(allBytes, effectiveEnc);
        decoded = ParserCommon.CleanHaodooText(decoded);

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

            HtmlBookParser.ExtractHtmlBlocks(body, doc.Blocks, null);
            return doc;
        }
        else
        {
            var doc = TextBookParser.ParseRawText(decoded, title, $"{encName} (MOBI)", options.Reflow);
            doc.Author = author;
            doc.Format = "mobi";
            return doc;
        }
    }

    private static int StripMobiExtraDataLength(byte[] rec, int extraFlags)
    {
        int end = rec.Length;
        if (extraFlags == 0 || end == 0) return end;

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
            if (size > 0 && size <= end) end -= size;
            else break;
        }

        if ((extraFlags & 1) != 0 && end > 0)
        {
            int overlap = (rec[end - 1] & 0x03) + 1;
            if (overlap <= end) end -= overlap;
        }

        return Math.Max(0, end);
    }
}
