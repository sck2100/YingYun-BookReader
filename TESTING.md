# 測試報告與驗證指南（TESTING）

本文件記錄 **《鶯韻・中文電子書閱覽器》（YingYun Reader）** 在開發與每次發版前所執行的驗證項目、真實檔案實測數據、測試中抓出並修復的實戰問題，以及開發者／貢獻者如何自行重現測試。

> **測試理念**  
> 本專案除了合成邊界樣本，也特別使用真實流通的繁簡中文電子書（古騰堡純文字古籍、好讀 UPDB、技術類 EPUB / PDF、專案自身 Markdown 與 2004 年 Big5 網頁）進行端對端實測，確保日常讀書真正順手不亂碼。

---

## 一、四層驗證架構總覽

| 測試層級 | 驗證目標 | 測試方式 | 狀態 |
| --- | --- | --- | --- |
| **1. 編碼與繁簡引擎** | UTF-8 / UTF-16 / Big5 / GB18030 判斷與 OpenCC 台灣正體轉換 | 自動化 .NET 測試程式（`VerifyRunner`） | ✅ 通過 |
| **2. 全 8 種格式解析** | `TXT` / `MD` / `PDF` / `UPDB` / `PDB` / `EPUB` / `MOBI` / `DOCX` / `HTML` | 真實書籍＋壓縮結構樣本回歸測試 | ✅ 通過 |
| **3. 單檔免安裝冷啟動** | 僅單一 `Portable.exe` 於完全空資料夾啟動與資源展開 | 清除 `%LocalAppData%\YingYunBookReader` 後冷啟動 | ✅ 通過 |
| **4. 實機端對端啟動** | WPF 視窗 → WebView2 → JS 分頁引擎 → 標題回寫與渲染 | 命令列傳入真實書籍啟動並驗證視窗存活與標題 | ✅ 通過 |

---

## 二、各格式實測數據（v3.1.0 模組化後回歸結果）

以下為拆分 `Services/Parsers/` 獨立模組後，實際執行的全格式回歸測試輸出紀錄：

| 格式 | 測試樣本 | 實測驗證重點 | 實測結果 |
| --- | --- | --- | --- |
| **TXT** | 《西遊記》古騰堡 2.26 MB（35 字硬換行） | UTF-8 偵測、101 回章節辨識、智慧斷行合併跨行對話、保留開頭《詩曰》逐行排版 | `5,310` 段、`101` 章節，零腰斬換行 |
| **TXT (GBK/Big5)** | 合成 GB18030 簡體與 Big5 繁體小說 | 編碼自動辨識、簡體偵測、OpenCC 39,801 筆詞庫轉換（`干杯→乾杯`、`内存→記憶體`、`硬盘→硬碟`） | 編碼與詞彙轉換 100% 準確 |
| **Markdown** | 本專案 `README.md` | H1–H4 標題層級、引文框、巢狀清單、表格去雜訊、程式碼區塊、分隔線、行內粗斜體／行內碼 | `51` 區塊（含 `31` 筆行內樣式）、`6` 章節 |
| **PDF** | 《GitHub 漫游指南》91 頁簡體 PDF | PdfPig 文字層擷取、三層書籤目錄、**康熙部首碼歸零**（`⽬⾔⼀⼤`→`目言一大`）、去除重複頁眉 | `540` 段、`96` 筆三層目錄、殘留部首碼 `0` |
| **UPDB / PDB** | 好讀《烽火下的上海》461 KB（`BOOK/MTIU`） | UTF-16LE 解析、書名與目錄抽取、直排全形標點（`﹁﹂︵︶︽︾︱`）正規化、略過 `0xFFFF` 書籤尾段 | `1,609` 段、`19` 章節、`220,280` 字零亂碼 |
| **EPUB** | 《GitHub 漫游指南》EPUB | OPF / Spine / NCX 目錄解析、內嵌插圖 Data URI、引文與程式碼區塊保留 | `1,836` 段、`9` 章節正常載入 |
| **MOBI / AZW** | 合成 PalmDOC LZ77 壓縮＋`extraDataFlags`＋EXTH 簡體檔 | LZ77 解壓縮、尾部額外位元組剝離、EXTH 書名與作者讀取、OpenCC 轉台灣正體 | `4` 區塊、`2` 章節，零尾部雜字 |
| **DOCX** | 含 `core.xml` 與 `Heading1` 樣式之 Word 檔 | ZIP/XML 解析書名、作者、標題樣式與內文 | 書名／作者／章節完整解析 |
| **HTML** | 2004 原版 Big5 `overview.htm` | `<meta charset=big5>` 偵測、去除雜訊標籤、標題與內文萃取 | `Big5` 偵測正確、`16` 段完整讀出 |

---

## 三、透過實測抓出並修復的 6 個真實問題

這些問題都不是空想，而是實際跑測試與開啟真實檔案時抓出來的：

1. **WPF 啟動閃退（`找不到資源 app.ico`）**：首次實機啟動測試時捕捉到非 ASCII 組件名稱在 XAML `Icon="app.ico"` 的 Pack URI 異常；改由 Win32 `<ApplicationIcon>` 繼承後徹底解決。
2. **古籍 TXT 35 字硬斷行腰斬句子**：實測《西遊記》時發現古騰堡版每 35 字強制換行，導致對話被切斷並誤加縮排；升級為動態偵測換行寬度＋成對引號追蹤＋預設啟用智慧斷行。
3. **中文 PDF 夾雜康熙部首碼**：實測簡體技術 PDF 時發現 LaTeX 匯出檔大量使用 `U+2F00..U+2FDF` 康熙部首碼（肉眼難辨但會害標楷體缺字、搜尋不到與繁簡漏轉）；加入選擇性 NFKC 正規化（僅轉部首碼、保留全形標點）後歸零。
4. **手動切回「原文顯示」被自動簡轉繁覆寫**：實測簡體 EPUB 時發現手動選 `none` 被誤判成首次開檔；修正為區分「首次自動偵測」與「使用者明確指定」。
5. **輕量版 ZIP 誤包個人快取**：打包監控檔案大小時發現 Lite ZIP 暴增至 15 MB，追查是打包到本機 `UserData/WebView2Cache`；改為從獨立暫存目錄乾淨發佈後穩定維持 3.4 MB 且不外洩任何個人快取。
6. **單檔免安裝版隔離冷啟動驗證**：將唯一一支 `Portable.exe` 放進完全空資料夾並清空 `%LocalAppData%\YingYunBookReader`，驗證首次自動展開 `www/`、20 款紙紋、5 份 OpenCC 詞庫與 2004 原版 `Help.htm` 全部到位。

---

## 四、如何自行執行測試（開發者與貢獻者）

### 1. 編譯與靜態檢查
確認 0 錯誤、0 警告：

```powershell
dotnet build ModernBookReader.csproj -c Release
```

### 2. 執行解析器單元／回歸驗證
可建立一個暫時 Console 測試專案引用 `ModernBookReader.csproj`，直接呼叫 `BookParserService.ParseFile(...)` 與 `ChineseConverterService.Convert(...)` 測試你手邊的電子書：

```csharp
using ModernBookReader.Services;

var converter = new ChineseConverterService(@"Assets\Dict");
var doc = BookParserService.ParseFile(@"README.md", "auto", reflow: true);
Console.WriteLine($"Title={doc.Title}, Blocks={doc.Blocks.Count}, Chapters={doc.Chapters.Count}");

// 測試簡轉繁台灣正體（注意：程式碼區塊會自動跳過保護）
BookParserService.ApplyConversion(doc, converter, "s2tw", useTwPhrases: true);
```

### 3. 單檔免安裝版獨立冷啟動測試
1. 編譯出單檔 `Portable.exe` 後，只複製這**單獨一個檔案**到全新的空資料夾。
2. 暫時移除或更名 `%LocalAppData%\YingYunBookReader` 以模擬全新電腦。
3. 雙擊啟動或以命令列傳入書籍測試：`.\YingYun-BookReader-v3.1.0-Portable.exe ".\README.md"`。

### 4. 發版前手動 UI 檢查清單
- [x] 直排（由右至左雙頁）與橫排（由左至右雙頁）切換無裁字、無標點孤懸行首
- [x] 開啟 `.md` 時，H1–H4 標題、引文框、清單、程式碼區塊、表格、行內粗斜體與行內碼顯示正常
- [x] 點擊左側目錄（特別是落在同一頁的小節）時，內文對應標題亮起朱砂琥珀反白光暈
- [x] 簡體書籍開檔自動轉台灣正體，手動切換「原文顯示」後穩定維持簡體原文
- [x] 6 種翻頁動畫、全螢幕（`Alt+Enter` / 雙擊書頁 / `Esc`）與右鍵選單皆正常
- [x] 拔除網路（完全離線）狀態下，開啟各類本機書籍與繁簡轉換 100% 正常運作

---

## 五、歡迎協助回報測試案例

如果你在閱讀某本特別的 `.txt`、`.pdf`、`.epub`、`.mobi`、`.updb` 或 `.md` 時遇到排版異常或亂碼，歡迎到本專案的 [Issues](https://github.com/sck2100/YingYun-BookReader/issues) 回報（附上檔案格式、異常截圖或幾行去識別化的問題片段），就能幫助我們把解析器越磨越精準！
