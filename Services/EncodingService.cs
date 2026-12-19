using System.Text;

namespace ModernBookReader.Services;

public static class EncodingService
{
    static EncodingService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    // High-frequency Traditional-distinct characters
    private static readonly HashSet<char> TradDistinct = new(
        "這個人們來為國說時會對能過發後裡種經麼學現當沒動還進樣開實軍無與長機關點業將兩間問並應戰頭體見產制話內給門聲員真論處義幾認條氣題別變總電數報結務場計區決馬書則聽卻達強難權記類據邊張該規萬覺術領確傳師觀讓識帶導爭運飛風聯組濟車親極辦議證轉單擊備連調質團百價黨華離況亞請際複線視須寫稱嗎查輕農裝廣顯標談圖歷醫專費號較語僅選響雖勢參眾構節維劃敵態護興驗責營夠嚴續講終緊絕願錢網熱屬臉職樂剛彈創劃讀寫聽說畫買賣點鐘電話車門書頁體語東風雲龍鳥魚馬車門頁風飛馬鳥龍齊龜"
    );

    // High-frequency Simplified-distinct characters
    private static readonly HashSet<char> SimpDistinct = new(
        "这个人们来为国说时会对能过发后里种经么学现当没动还进样开实军无与长机关点业将两间问并应战头体见产制话内给门声员真论处义几认条气题别变总电数报结务场计区决马书则听却达强难权记类据边张该规万觉术领确传师观让识带导争运飞风联组济车亲极办议证转单击备连调质团百价党华离况亚请际复线视须写称吗查轻农装广显标谈图历医专费号较语仅选响虽势参众构节维划敌态护兴验责营够严续讲终紧绝愿钱网热属脸职乐刚弹创划读写听说画买卖点钟电话车门书页体语东风云龙鸟鱼齐龟"
    );

    // Common CJK characters shared by both Big5 and GBK
    private static readonly HashSet<char> CommonChars = new(
        "的一是不了在人有我他中上大和水地到以要就出可也你生而子那得下自之年作行所用道家事成方多去法如都同面起看定天分好小部其些主理心她本前但因只從想日者意力它把十民第公此已工使情明性知全三又正外高由很最重物手向文美相被利什二等或新己身果加西斯月合回特代信表化老世位次度任常先海通教原東提立及比解名走各入口平系活更打女四神何安少才反受目太再感建做接必件管期市直德命山金指克許統保至隊形社便空治展科司五基眼非白界光放即像且思王象完設式色路南品住告求程北死交取拉格望共今切院候笑步改收根造言持每服快往元英士近失夫令布始怎呢存未遠叫台影具字愛流兵深商算集需花城石整府技約示病息究似官火精滿支消越器容照九增研企八功包片史委乎易早曾除找吧阿李吃念六引首局突另周注考落青列武紅推希古房半土投某案黑革致陳律足七派孩章音跟志底站巴例防族供效施留型料答黃奇察母京段依批群故按河米圍江害雙客紀舉殺攻父蘇密低朝友訴止細千值仍男破助倒育坐帝限船速刻否威毛狀率甚獨球般普怕校苦假"
    );

    public static (string Text, string EncodingName) DecodeBytes(byte[] bytes, string? forcedEncoding = null)
    {
        if (bytes.Length == 0)
            return (string.Empty, "UTF-8");

        if (!string.IsNullOrWhiteSpace(forcedEncoding) &&
            !forcedEncoding.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            var enc = ResolveEncoding(forcedEncoding);
            return (StripBom(enc.GetString(bytes)), GetCanonicalName(enc));
        }

        // 1. Check BOM
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), "UTF-8");
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return (Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2), "UTF-16LE");
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return (Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2), "UTF-16BE");

        // 2. Check UTF-16 heuristic (many zero bytes in alternating positions)
        int sampleLen = Math.Min(bytes.Length, 4096);
        int evenZeros = 0, oddZeros = 0;
        for (int i = 0; i < sampleLen; i++)
        {
            if (bytes[i] == 0)
            {
                if ((i & 1) == 0) evenZeros++;
                else oddZeros++;
            }
        }
        if (sampleLen >= 32)
        {
            if (oddZeros > sampleLen / 6 && evenZeros < sampleLen / 20)
                return (StripBom(Encoding.Unicode.GetString(bytes)), "UTF-16LE");
            if (evenZeros > sampleLen / 6 && oddZeros < sampleLen / 20)
                return (StripBom(Encoding.BigEndianUnicode.GetString(bytes)), "UTF-16BE");
        }

        // 3. Strict UTF-8 validation
        try
        {
            var strictUtf8 = new UTF8Encoding(false, true);
            var utf8Text = strictUtf8.GetString(bytes);
            return (StripBom(utf8Text), "UTF-8");
        }
        catch (DecoderFallbackException)
        {
            // Not valid UTF-8 -> decide between Big5 (CP950) and GB18030 (CP54936)
        }

        var big5 = Encoding.GetEncoding(950);
        var gb18030 = Encoding.GetEncoding(54936);

        int testLen = Math.Min(bytes.Length, 16384);
        var sampleBytes = testLen == bytes.Length ? bytes : bytes[..testLen];

        string big5Sample = big5.GetString(sampleBytes);
        string gbSample = gb18030.GetString(sampleBytes);

        double big5Score = ScoreChineseText(big5Sample);
        double gbScore = ScoreChineseText(gbSample);

        if (big5Score >= gbScore)
            return (StripBom(big5.GetString(bytes)), "Big5");
        else
            return (StripBom(gb18030.GetString(bytes)), "GB18030");
    }

    public static bool IsLikelySimplified(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        int trad = 0, simp = 0;
        int limit = Math.Min(text.Length, 12000);
        for (int i = 0; i < limit; i++)
        {
            char c = text[i];
            bool inT = TradDistinct.Contains(c);
            bool inS = SimpDistinct.Contains(c);
            if (inT && !inS) trad++;
            else if (inS && !inT) simp++;
        }
        return simp > 10 && simp > trad * 1.4;
    }

    public static Encoding ResolveEncoding(string name)
    {
        return name.Trim().ToLowerInvariant() switch
        {
            "utf-8" or "utf8" => new UTF8Encoding(false),
            "utf-8-bom" => new UTF8Encoding(true),
            "utf-16" or "utf-16le" or "unicode" => Encoding.Unicode,
            "utf-16be" => Encoding.BigEndianUnicode,
            "big5" or "cp950" or "950" => Encoding.GetEncoding(950),
            "gbk" or "gb2312" or "gb18030" or "cp936" or "936" => Encoding.GetEncoding(54936),
            "windows-1251" or "cp1251" or "1251" => Encoding.GetEncoding(1251),
            "windows-874" or "cp874" or "874" or "tis-620" => Encoding.GetEncoding(874),
            _ => Encoding.UTF8
        };
    }

    private static string GetCanonicalName(Encoding enc) => enc.CodePage switch
    {
        65001 => "UTF-8",
        1200 => "UTF-16LE",
        1201 => "UTF-16BE",
        950 => "Big5",
        54936 or 936 => "GB18030",
        1251 => "Windows-1251",
        874 => "Windows-874",
        _ => enc.WebName.ToUpperInvariant()
    };

    private static string StripBom(string s) => s.Length > 0 && s[0] == '\uFEFF' ? s[1..] : s;

    private static double ScoreChineseText(string text)
    {
        double score = 0;
        foreach (char c in text)
        {
            if (c == '\uFFFD')
            {
                score -= 15;
            }
            else if (c < 0x20 && c != '\r' && c != '\n' && c != '\t')
            {
                score -= 10;
            }
            else if (CommonChars.Contains(c))
            {
                score += 4.5;
            }
            else if (TradDistinct.Contains(c) || SimpDistinct.Contains(c))
            {
                score += 3.5;
            }
            else if (c is '，' or '。' or '、' or '？' or '！' or '：' or '；' or '「' or '」' or '『' or '』' or '（' or '）' or '《' or '》' or '“' or '”' or '　')
            {
                score += 4.0;
            }
            else if (c >= 0x4E00 && c <= 0x9FFF)
            {
                score += 0.5;
            }
            else if (c >= 0xE000 && c <= 0xF8FF) // Private use / mojibake
            {
                score -= 8;
            }
        }
        return score;
    }
}
