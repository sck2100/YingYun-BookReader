# 鶯韻・中文電子書閱覽器（YingYun Reader）

> [繁體中文](#主要功能) · [English Overview](#english-overview) · [測試報告 (TESTING.md)](TESTING.md) · [Latest Releases](https://github.com/sck2100/YingYun-BookReader/releases/latest)

一款專為 Windows 10 / 11 打造的**傳統直排雙頁**多語系電子書閱讀器，保留實體書卷般的翻頁手感、書本中縫陰影與紙張材質，**完全離線運作、零廣告、不蒐集個人資料**，並支援現代多種電子書格式與繁簡台灣正體轉換。

<p align="center">
  <img src="docs/demo.gif" alt="鶯韻・中文電子書閱覽器 (YingYun Reader) 10秒實機展示" width="880" />
</p>

> **緣起與致敬**  
> 本專案受 2004 年由 **林大右（RookieStudio）** 開發的經典免費軟體《中文電子書閱覽器 v2.0》所啟發。當年原版僅支援至 Windows XP 時代，為延續原作者「專為華人設計直排閱讀、免費分享給愛書人」的精神，本軟體以現代 .NET 8 + WebView2 技術**從零完全獨立重寫**，以 **MIT 授權完全開源**，歡迎自由使用、修改與分享。

---

## 主要功能

- **10 國介面語系（自動偵測系統語系）與全方向世界級排版**
  - 首次啟動自動偵測 Windows 系統語系並配對最自然的排版方向，內建 **繁體中文、简体中文、English、日本語、한국어、فارسی（波斯文 RTL）、العربية（阿拉伯文 RTL）、Русский（俄文）、Français（法文）、ภาษาไทย（泰文）** 一鍵即時切換，模組化存放於 `www/locales/*.json`。
  - **三種排版方向與原生語言斷詞**：**直排（由右至左，中／日文傳統書卷）**、**橫排（由左至右 LTR，中／英／韓／日／俄／法／泰，支援 Unicode 整詞斷行與泰文 `Intl.Segmenter` 原生斷詞＋聲調符號不分離）**、**橫排（由右至左 RTL，波斯文／阿拉伯文，支援整詞連寫量測與右至左實體書雙頁翻頁）**。
  - **書本中縫漸層陰影**與**古典書頁內框線**，模擬翻開實體書的視覺層次，並內建中文／日文**行頭避頭點**排版。
- **20 款原創高清無縫紙紋與護眼主題**
  - 內建宣紙米白、古籍泛黃、再生纖維紙、手工棉紙、雅致直格／櫻粉／天青信紙、護眼竹葉紙、亞麻帆布、古風竹簡、橡木／胡桃木紋、白玉／翡翠大理石等 20 款演算法原創無縫材質，外加 6 款護眼／夜間深色主題。
  - 支援平鋪、等比填滿、延展、背景柔化淡出與翻頁隨機切換；只要將喜愛的圖片放入 `Background/` 資料夾即可使用。
- **現代多格式與智慧編碼**
  - 支援 **`.txt`、`.pdf`（文字型 PDF 含書籤目錄與康熙部首碼修正）、`.epub`（含章節目錄與插圖）、`.mobi` / `.azw`（無 DRM）、`.updb` / `.pdb`（好讀電子書與 PalmDOC）、`.docx`、`.html` / `.htm`、`.md`（完整語意排版：H1–H4、引文框、清單與核取方塊、程式碼區塊、表格、本機圖片、行內粗斜體與行內碼）**，以及直接輸入網址抓取網頁文章閱讀。
  - 自動偵測 **UTF-8 / UTF-16 / Big5 / GBK (GB18030)**，並支援手動切換 **Windows-1251（俄文）**、**Windows-874（泰文）** 等傳統編碼重載。
  - 整合 **OpenCC（Apache-2.0）** 繁簡與台灣正體慣用語詞庫（超過 39,000 筆詞條），開檔自動偵測簡體並精準轉換。
- **豐富閱讀輔助**
  - **6 種翻頁動畫**：3D 書本翻頁、淡入淡出、滑動覆蓋、百葉窗、掃描線、條狀交錯（速度可調／可關閉）。
  - **字型與修飾**：完整列舉 Windows 系統字型、字級／字距／行距／粗斜體、5 種方向文字陰影與文字描邊。
  - **導覽與便利功能**：章節自動偵測、本機資料夾瀏覽、全書關鍵字搜尋與高亮、書籤、精準至字元的閱讀進度記憶、自動重新斷行、自動翻頁計時、上／下個檔案推算、多檔分頁、拖曳開檔、另存純文字檔與沉浸式全螢幕閱讀。

---

## 快速開始（使用者）

1. 前往本倉庫的 **Releases** 頁面下載：
   - **推薦（免安裝單檔版）**：`YingYun-BookReader-v3.3.1-Portable.exe`（內建 .NET 8，雙擊直接看書）
   - **輕量資料夾版**：`YingYun-BookReader-v3.3.1-Lite.zip`（解壓後雙擊 `鶯韻中文電子書閱覽器.exe`，需系統裝有 .NET 8 Desktop Runtime）
2. 開啟後歡迎頁附有內建古典文選試讀本，或直接把 `.txt` / `.epub` / `.docx` 拖進視窗即可閱讀。
3. **系統需求**：Windows 10 / 11（64 位元）、.NET 8 Desktop Runtime 與 Microsoft Edge WebView2 Runtime（Windows 11 與多數新版 Windows 10 已內建 WebView2）。

### 常用快捷鍵

| 快捷鍵 / 操作 | 功能 |
| --- | --- |
| `PageDown` / `↓` / `Space` / 滾輪向下 | 下一頁 |
| `PageUp` / `↑` / 滾輪向上 | 上一頁 |
| `Home` / `End` | 首頁／最末頁 |
| `Alt+Enter` / `F11` / 雙擊書頁 | 切換全螢幕閱讀（`Esc` 離開） |
| 滑鼠右鍵點擊書頁 | 呼叫快捷功能選單 |
| `Ctrl+O` / `Ctrl+U` / `Ctrl+S` | 開啟檔案／開啟網址／另存純文字檔 |
| `Ctrl+G` / `Ctrl+F` / `Ctrl+D` | 跳至頁次／全文搜尋／加入書籤 |
| `Ctrl+←` / `Ctrl+→` | 自動開啟同資料夾的上／下一個檔案 |

---

## 從原始碼建置（開發者）

需要安裝 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（Windows）：

```powershell
# 建置並執行
dotnet run --project ModernBookReader.csproj

# 發佈 64 位元 Release 版本
dotnet publish ModernBookReader.csproj -c Release -r win-x64 --self-contained false -o ./publish
```

---

## 授權與第三方聲明

- **本專案程式碼與 20 款原創紙紋背景（`Assets/Background/`）**：採 [MIT License](LICENSE.txt) 完全開源，歡迎自由免費使用、修改與散播。
- **繁簡與台灣正體詞庫（`Assets/Dict/`）**：採用 [OpenCC](https://github.com/BYVoid/OpenCC) 官方詞庫，授權為 **Apache License 2.0**（詳見 `Assets/Dict/OPENCC-LICENSE.txt`）。
- **歷史說明書典藏（`Assets/LegacyDoc/`）**：完整保留 2004 年《中文電子書閱覽器 v2.0》之圖文說明文件（`Help.htm` 及附圖，不含舊版執行檔），僅依原版 `donation.htm` 載明之免費自由散播條款留作懷舊與參考，原文件著作權仍歸原作者 **林大右（RookieStudio）** 所有。
- 完整第三方元件清單見 [THIRD_PARTY_LICENSES.txt](THIRD_PARTY_LICENSES.txt)。

---

## English Overview

**YingYun Reader** is a free, open-source (**MIT License**), **100% offline** desktop e-book and Markdown reader for **Windows 10 / 11**, inspired by the beloved 2004 classic Taiwanese vertical book reader and rebuilt from scratch with **.NET 8 + WebView2**.

### Highlights
- **3 Writing Directions & Dual-Page Physical Book Spread**:
  - **Vertical RTL** (right-to-left traditional Chinese & Japanese vertical layout with kinsoku punctuation rules)
  - **Horizontal LTR** (English, Korean, Chinese, Japanese, Russian, French & Thai — featuring Unicode word-boundary wrapping and built-in `Intl.Segmenter` Thai word segmentation)
  - **Horizontal RTL** (Persian & Arabic with whole-word cursive measurement and authentic right-to-left page turning)
- **10 Built-in UI Languages (Auto OS Detection)**: `繁體中文`, `简体中文`, `English`, `日本語`, `한국어`, `فارسی (RTL)`, `العربية (RTL)`, `Русский`, `Français`, and `ภาษาไทย` — modularized under `www/locales/*.json` for easy community translations.
- **Broad Format Support**: `.txt` (auto UTF-8 / UTF-16 / Big5 / GBK + manual Windows-1251 / Windows-874 + smart line reflow), `.md` (rich headings, quotes, code blocks, tables, task lists, local images & inline styles), `.pdf` (text layer + 3-level bookmarks + Kangxi radical normalization), `.epub`, `.mobi` / `.azw` (DRM-free), `.updb` / `.pdb` (Haodoo & PalmDOC), `.docx`, `.html`, and web URLs.
- **Tactile Book Aesthetic**: 20 original seamless paper/wood/linen/marble textures, 6 eye-care & dark themes, center spine crease shadow, 6 classic page-flip animations (including 3D BookFlip), and offline OpenCC Simplified ↔ Traditional Chinese conversion.
- **Privacy First**: Works completely offline with zero telemetry, zero ads, and zero cloud lock-in.

### Quick Download (Windows 10 / 11 x64)
1. Go to [**Releases**](https://github.com/sck2100/YingYun-BookReader/releases/latest).
2. Download **`YingYun-BookReader-v3.3.1-Portable.exe`** (self-contained single file, ~72 MB, no .NET installation required) — or **`YingYun-BookReader-v3.3.1-Lite.zip`** (~3.5 MB, requires .NET 8 Desktop Runtime).
3. Double-click to run and drag any book into the window. The interface language and default writing direction automatically adapt to your Windows system locale!

### Contributing
Issues, feature suggestions, new format parsers (`Services/Parsers/`), and new locale translations (`www/locales/*.json`) are all warmly welcome via Pull Requests! See [TESTING.md](TESTING.md) for verification details.
