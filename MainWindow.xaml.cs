using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using ModernBookReader.Services;

namespace ModernBookReader;

public partial class MainWindow : Window
{
    private readonly FileSystemService _fs;
    private readonly ChineseConverterService _converter;
    private readonly JsonSerializerOptions _jsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private bool _isFullscreen;
    private WindowStyle _savedStyle;
    private WindowState _savedState;
    private ResizeMode _savedResize;
    private Rect _savedBounds;

    public MainWindow()
    {
        InitializeComponent();
        _fs = new FileSystemService();
        _converter = new ChineseConverterService(_fs.DictDir);
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            string userDataFolder = Path.Combine(_fs.DataDir, "WebView2Cache");
            Directory.CreateDirectory(userDataFolder);
            var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
            await WebView.EnsureCoreWebView2Async(env);

            var core = WebView.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreDevToolsEnabled = true;

            core.SetVirtualHostNameToFolderMapping(
                "app.local",
                _fs.AssetDir,
                CoreWebView2HostResourceAccessKind.Allow);

            core.WebMessageReceived += Core_WebMessageReceived;

            // Prevent accidental navigation away from reader when user drops a file
            core.NavigationStarting += (s, args) =>
            {
                if (!args.Uri.StartsWith("https://app.local/", StringComparison.OrdinalIgnoreCase))
                {
                    args.Cancel = true;
                }
            };

            core.Navigate("https://app.local/www/index.html");
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"初始化內嵌瀏覽器元件 (WebView2) 失敗：\n{ex.Message}\n\n請確認系統已安裝 Microsoft Edge WebView2 Runtime。",
                "啟動錯誤",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void Core_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string rawJson;
        try
        {
            rawJson = e.WebMessageAsJson;
        }
        catch
        {
            return;
        }

        using var doc = JsonDocument.Parse(rawJson);
        var root = doc.RootElement;
        string? requestId = root.TryGetProperty("requestId", out var ridEl) ? ridEl.GetString() : null;
        string action = root.TryGetProperty("action", out var actEl) ? actEl.GetString() ?? "" : "";
        JsonElement payload = root.TryGetProperty("payload", out var payEl) ? payEl : default;

        try
        {
            object? result = action switch
            {
                "init" => HandleInit(),
                "openFileDialog" => HandleOpenFileDialog(),
                "openDroppedFiles" => HandleDroppedFiles(e.AdditionalObjects),
                "loadBook" => await HandleLoadBookAsync(payload),
                "loadUrl" => await HandleLoadUrlAsync(payload),
                "convertText" => HandleConvertText(payload),
                "saveTextDialog" => HandleSaveTextDialog(payload),
                "getDrives" => _fs.GetDrives(),
                "listDir" => HandleListDir(payload),
                "getBackgrounds" => _fs.GetBackgrounds(),
                "openBackgroundFolder" => HandleOpenBackgroundFolder(),
                "openLegacyHelp" => HandleOpenLegacyHelp(),
                "findAdjacentFile" => HandleFindAdjacentFile(payload),
                "saveSettings" => HandleSaveJson("settings.json", payload),
                "saveReadingState" => HandleSaveJson("reading-state.json", payload),
                "setFullscreen" => HandleSetFullscreen(payload),
                "setWindowTitle" => HandleSetWindowTitle(payload),
                "closeApp" => HandleCloseApp(),
                _ => throw new InvalidOperationException($"未知指令：{action}")
            };

            if (requestId != null)
                SendResponse(requestId, true, result, null);
        }
        catch (Exception ex)
        {
            if (requestId != null)
                SendResponse(requestId, false, null, ex.Message);
        }
    }

    private void SendResponse(string requestId, bool ok, object? data, string? error)
    {
        var envelope = new { requestId, ok, data, error };
        string json = JsonSerializer.Serialize(envelope, _jsonOpts);
        Dispatcher.Invoke(() => WebView.CoreWebView2?.PostWebMessageAsJson(json));
    }

    private object HandleInit()
    {
        string settingsJson = _fs.LoadJsonFile("settings.json");
        string stateJson = _fs.LoadJsonFile("reading-state.json");
        var startupFiles = App.StartupArgs.Where(File.Exists).ToList();

        string legacyHelpPath = _fs.LegacyHelpPath;

        return new
        {
            backgrounds = _fs.GetBackgrounds(),
            fonts = _fs.GetSystemFonts(),
            drives = _fs.GetDrives(),
            defaultFolder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            settings = JsonSerializer.Deserialize<JsonElement>(settingsJson),
            readingState = JsonSerializer.Deserialize<JsonElement>(stateJson),
            phraseCount = _converter.LoadedPhraseCount,
            hasLegacyHelp = File.Exists(legacyHelpPath),
            systemLocale = CultureInfo.CurrentUICulture.Name,
            startupFiles
        };
    }

    private object HandleOpenFileDialog()
    {
        var dlg = new OpenFileDialog
        {
            Title = "開啟電子書檔案",
            Multiselect = true,
            Filter = "所有支援電子書 (*.txt;*.pdf;*.epub;*.mobi;*.azw;*.updb;*.pdb;*.docx;*.html;*.htm;*.md)|*.txt;*.pdf;*.epub;*.mobi;*.azw;*.updb;*.pdb;*.docx;*.html;*.htm;*.md|" +
                     "純文字檔 (*.txt)|*.txt|" +
                     "PDF 電子書 (*.pdf)|*.pdf|" +
                     "EPUB 電子書 (*.epub)|*.epub|" +
                     "Kindle 電子書 (*.mobi;*.azw)|*.mobi;*.azw|" +
                     "好讀 / PalmDB 電子書 (*.updb;*.pdb)|*.updb;*.pdb|" +
                     "Word 文件 (*.docx)|*.docx|" +
                     "網頁檔 (*.html;*.htm)|*.html;*.htm|" +
                     "Markdown (*.md)|*.md|" +
                     "所有檔案 (*.*)|*.*"
        };

        bool? ok = dlg.ShowDialog(this);
        return ok == true ? dlg.FileNames : Array.Empty<string>();
    }

    private object HandleDroppedFiles(IReadOnlyList<object>? additionalObjects)
    {
        var paths = new List<string>();
        if (additionalObjects != null)
        {
            foreach (var obj in additionalObjects)
            {
                if (obj is CoreWebView2File file && File.Exists(file.Path))
                {
                    paths.Add(file.Path);
                }
            }
        }
        return paths;
    }

    private async Task<object> HandleLoadBookAsync(JsonElement payload)
    {
        string path = payload.GetProperty("path").GetString() ?? "";
        string? encoding = payload.TryGetProperty("encoding", out var encEl) ? encEl.GetString() : "auto";
        bool reflow = payload.TryGetProperty("reflow", out var refEl) && refEl.GetBoolean();
        string convertMode = payload.TryGetProperty("convertMode", out var cmEl) ? cmEl.GetString() ?? "none" : "none";
        bool autoConvertS2T = payload.TryGetProperty("autoConvertS2T", out var acEl) && acEl.GetBoolean();
        bool useTwPhrases = !payload.TryGetProperty("useTwPhrases", out var twEl) || twEl.GetBoolean();

        var doc = await Task.Run(() =>
        {
            var parsed = BookParserService.ParseFile(path, encoding, reflow);
            string effectiveConvert = convertMode;
            if (effectiveConvert == "none" && autoConvertS2T && parsed.IsLikelySimplified)
                effectiveConvert = "s2tw";

            if (effectiveConvert != "none")
                BookParserService.ApplyConversion(parsed, _converter, effectiveConvert, useTwPhrases);

            return new { book = parsed, appliedConvert = effectiveConvert };
        });

        return doc;
    }

    private async Task<object> HandleLoadUrlAsync(JsonElement payload)
    {
        string url = payload.GetProperty("url").GetString() ?? "";
        string? encoding = payload.TryGetProperty("encoding", out var encEl) ? encEl.GetString() : "auto";
        string convertMode = payload.TryGetProperty("convertMode", out var cmEl) ? cmEl.GetString() ?? "none" : "none";
        bool autoConvertS2T = payload.TryGetProperty("autoConvertS2T", out var acEl) && acEl.GetBoolean();
        bool useTwPhrases = !payload.TryGetProperty("useTwPhrases", out var twEl) || twEl.GetBoolean();

        var parsed = await BookParserService.ParseUrlAsync(url, encoding);
        string effectiveConvert = convertMode;
        if (effectiveConvert == "none" && autoConvertS2T && parsed.IsLikelySimplified)
            effectiveConvert = "s2tw";

        if (effectiveConvert != "none")
            BookParserService.ApplyConversion(parsed, _converter, effectiveConvert, useTwPhrases);

        return new { book = parsed, appliedConvert = effectiveConvert };
    }

    private object HandleConvertText(JsonElement payload)
    {
        string text = payload.GetProperty("text").GetString() ?? "";
        string mode = payload.GetProperty("mode").GetString() ?? "s2tw";
        bool useTwPhrases = !payload.TryGetProperty("useTwPhrases", out var twEl) || twEl.GetBoolean();
        return new { text = _converter.Convert(text, mode, useTwPhrases) };
    }

    private object HandleSaveTextDialog(JsonElement payload)
    {
        string defaultName = payload.TryGetProperty("defaultName", out var dnEl) ? dnEl.GetString() ?? "電子書.txt" : "電子書.txt";
        string content = payload.GetProperty("content").GetString() ?? "";
        string targetEncoding = payload.TryGetProperty("encoding", out var encEl) ? encEl.GetString() ?? "utf-8" : "utf-8";

        var dlg = new SaveFileDialog
        {
            Title = "另存純文字檔",
            FileName = defaultName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? defaultName : defaultName + ".txt",
            Filter = "純文字檔 (*.txt)|*.txt|所有檔案 (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) != true)
            return new { saved = false };

        var enc = EncodingService.ResolveEncoding(targetEncoding);
        File.WriteAllText(dlg.FileName, content, enc);
        return new { saved = true, path = dlg.FileName };
    }

    private object HandleListDir(JsonElement payload)
    {
        string path = payload.TryGetProperty("path", out var pEl) ? pEl.GetString() ?? "" : "";
        string filter = payload.TryGetProperty("filter", out var fEl) ? fEl.GetString() ?? "all" : "all";
        var (currentPath, parentPath, entries) = _fs.ListDirectory(path, filter);
        return new { currentPath, parentPath, entries };
    }

    private object HandleOpenBackgroundFolder()
    {
        Directory.CreateDirectory(_fs.BackgroundDir);
        Process.Start(new ProcessStartInfo
        {
            FileName = _fs.BackgroundDir,
            UseShellExecute = true
        });
        return new { opened = true, path = _fs.BackgroundDir };
    }

    private object HandleOpenLegacyHelp()
    {
        string legacyHelpPath = _fs.LegacyHelpPath;
        if (!File.Exists(legacyHelpPath))
            throw new FileNotFoundException("找不到 2004 原版說明書 (Legacy_2004原版說明典藏\\Help.htm)");

        Process.Start(new ProcessStartInfo
        {
            FileName = legacyHelpPath,
            UseShellExecute = true
        });
        return new { opened = true, path = legacyHelpPath };
    }

    private object HandleFindAdjacentFile(JsonElement payload)
    {
        string path = payload.GetProperty("path").GetString() ?? "";
        int direction = payload.GetProperty("direction").GetInt32();
        string? found = _fs.FindAdjacentFile(path, direction);
        return new { path = found };
    }

    private object HandleSaveJson(string fileName, JsonElement payload)
    {
        _fs.SaveJsonFile(fileName, payload.GetRawText());
        return new { saved = true };
    }

    private object HandleSetFullscreen(JsonElement payload)
    {
        bool enable = payload.GetProperty("enable").GetBoolean();
        if (enable == _isFullscreen) return new { fullscreen = _isFullscreen };

        if (enable)
        {
            _savedStyle = WindowStyle;
            _savedState = WindowState;
            _savedResize = ResizeMode;
            _savedBounds = RestoreBounds;

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
            _isFullscreen = true;
        }
        else
        {
            WindowStyle = _savedStyle;
            ResizeMode = _savedResize;
            WindowState = _savedState;
            if (_savedState == WindowState.Normal && _savedBounds.Width > 0)
            {
                Left = _savedBounds.Left;
                Top = _savedBounds.Top;
                Width = _savedBounds.Width;
                Height = _savedBounds.Height;
            }
            _isFullscreen = false;
        }
        return new { fullscreen = _isFullscreen };
    }

    private object HandleSetWindowTitle(JsonElement payload)
    {
        string title = payload.GetProperty("title").GetString() ?? "鶯韻・中文電子書閱覽器";
        Title = title;
        return new { ok = true };
    }

    private object HandleCloseApp()
    {
        Close();
        return new { ok = true };
    }
}
