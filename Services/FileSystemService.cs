using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Markup;
using System.Windows.Media;

namespace ModernBookReader.Services;

public record DriveEntry(string Name, string Label);
public record FsEntry(string Name, string FullPath, bool IsDirectory, long Size, string Extension);
public record FontInfo(string Family, string DisplayName, bool IsPreferred);
public record BackgroundItem(string Name, string FileName, string Url);

public class FileSystemService
{
    public static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".pdf", ".epub", ".mobi", ".azw", ".updb", ".pdb", ".docx", ".html", ".htm", ".md", ".markdown"
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp"
    };

    private static readonly string[] PreferredFontNames =
    {
        "標楷體", "DFKai-SB",
        "微軟正黑體", "Microsoft JhengHei",
        "新細明體", "PMingLiU",
        "細明體", "MingLiU",
        "思源宋體", "Noto Serif TC", "Noto Serif CJK TC",
        "思源黑體", "Noto Sans TC", "Noto Sans CJK TC",
        "王漢宗", "文鼎", "華康", "方正",
        "楷體", "KaiTi", "仿宋", "FangSong", "宋體", "SimSun", "微軟雅黑", "Microsoft YaHei",
        "Yu Mincho", "游明朝", "Meiryo", "メイリオ", "MS Mincho",
        "Malgun Gothic", "맑은 고딕", "Batang",
        "Leelawadee UI",
        "Vazirmatn", "B Nazanin", "Tahoma", "Segoe UI", "Georgia"
    };

    public string AppDir { get; }
    public string AssetDir { get; }
    public string BackgroundDir { get; }
    public string DictDir { get; }
    public string LegacyHelpPath { get; }
    public string DataDir { get; }

    private const string BundleVersion = "3.3.0-yingyun";

    public FileSystemService()
    {
        AppDir = AppContext.BaseDirectory;
        AssetDir = ResolveAssetDir(AppDir);
        BackgroundDir = Path.Combine(AssetDir, "Background");
        DictDir = Path.Combine(AssetDir, "Dict");
        LegacyHelpPath = Path.Combine(AssetDir, "Legacy_2004原版說明典藏", "Help.htm");
        Directory.CreateDirectory(BackgroundDir);

        // Prefer portable storage next to exe; fallback to LocalAppData if directory is read-only
        string portableData = Path.Combine(AppDir, "UserData");
        if (File.Exists(Path.Combine(AppDir, "www", "index.html")) && CanWriteToDir(portableData))
        {
            DataDir = portableData;
        }
        else
        {
            DataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "YingYunBookReader");
            Directory.CreateDirectory(DataDir);
        }
    }

    private static string ResolveAssetDir(string appDir)
    {
        // Normal folder mode: www/index.html sits right next to the executable
        if (File.Exists(Path.Combine(appDir, "www", "index.html")))
            return appDir;

        // Single-file portable mode: extract embedded AssetsBundle.zip once into LocalAppData
        string cacheRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "YingYunBookReader",
            "AppAssets");
        string markerPath = Path.Combine(cacheRoot, ".bundle_version");

        bool needsExtract = !File.Exists(Path.Combine(cacheRoot, "www", "index.html"))
            || !File.Exists(markerPath)
            || File.ReadAllText(markerPath).Trim() != BundleVersion;

        if (needsExtract)
        {
            var asm = Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream("ModernBookReader.AssetsBundle.zip");
            if (stream != null)
            {
                Directory.CreateDirectory(cacheRoot);
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    string destPath = Path.Combine(cacheRoot, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                    string? destParent = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(destParent))
                        Directory.CreateDirectory(destParent);
                    // Preserve user-added custom backgrounds while refreshing built-in assets
                    entry.ExtractToFile(destPath, overwrite: true);
                }
                File.WriteAllText(markerPath, BundleVersion);
            }
        }

        return cacheRoot;
    }

    private static bool CanWriteToDir(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            string probe = Path.Combine(dir, ".write_test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public List<BackgroundItem> GetBackgrounds()
    {
        var result = new List<BackgroundItem>();
        if (!Directory.Exists(BackgroundDir)) return result;

        var files = Directory.GetFiles(BackgroundDir)
            .Where(f => ImageExtensions.Contains(Path.GetExtension(f)))
            .OrderBy(f => Path.GetFileNameWithoutExtension(f), NaturalStringComparer.Instance);

        foreach (var file in files)
        {
            string fileName = Path.GetFileName(file);
            string displayName = Path.GetFileNameWithoutExtension(file);
            string url = $"https://app.local/Background/{Uri.EscapeDataString(fileName)}";
            result.Add(new BackgroundItem(displayName, fileName, url));
        }

        return result;
    }

    public List<DriveEntry> GetDrives()
    {
        var list = new List<DriveEntry>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady) continue;
                string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.Name : $"{d.VolumeLabel} ({d.Name.TrimEnd('\\')})";
                list.Add(new DriveEntry(d.Name, label));
            }
            catch { }
        }
        return list;
    }

    public (string CurrentPath, string? ParentPath, List<FsEntry> Entries) ListDirectory(string path, string? filterExt = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            path = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        var dirInfo = new DirectoryInfo(path);
        string? parent = dirInfo.Parent?.FullName;
        var entries = new List<FsEntry>();

        try
        {
            foreach (var sub in dirInfo.GetDirectories().OrderBy(d => d.Name, NaturalStringComparer.Instance))
            {
                if ((sub.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                entries.Add(new FsEntry(sub.Name, sub.FullName, true, 0, ""));
            }

            foreach (var f in dirInfo.GetFiles().OrderBy(f => f.Name, NaturalStringComparer.Instance))
            {
                if ((f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                string ext = f.Extension.ToLowerInvariant();
                if (!string.IsNullOrEmpty(filterExt) && filterExt != "all")
                {
                    if (!ext.Equals(filterExt, StringComparison.OrdinalIgnoreCase)) continue;
                }
                else
                {
                    if (!SupportedExtensions.Contains(ext)) continue;
                }
                entries.Add(new FsEntry(f.Name, f.FullName, false, f.Length, ext));
            }
        }
        catch { }

        return (dirInfo.FullName, parent, entries);
    }

    public string? FindAdjacentFile(string currentFilePath, int direction)
    {
        if (string.IsNullOrWhiteSpace(currentFilePath) || !File.Exists(currentFilePath))
            return null;

        string? dir = Path.GetDirectoryName(currentFilePath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;

        // First try original BookReader-style numeric increment/decrement (e.g. Book01.txt -> Book02.txt)
        string nameNoExt = Path.GetFileNameWithoutExtension(currentFilePath);
        string ext = Path.GetExtension(currentFilePath);
        var m = Regex.Match(nameNoExt, @"^(.*?)(\d+)(\D*)$");
        if (m.Success)
        {
            string prefix = m.Groups[1].Value;
            string digits = m.Groups[2].Value;
            string suffix = m.Groups[3].Value;
            if (long.TryParse(digits, out long num))
            {
                long targetNum = num + direction;
                if (targetNum >= 0)
                {
                    string padded = targetNum.ToString().PadLeft(digits.Length, '0');
                    string candidate = Path.Combine(dir, $"{prefix}{padded}{suffix}{ext}");
                    if (File.Exists(candidate)) return candidate;
                    string unpadded = Path.Combine(dir, $"{prefix}{targetNum}{suffix}{ext}");
                    if (File.Exists(unpadded)) return unpadded;
                }
            }
        }

        // Fallback: natural-sorted sibling files of supported formats in the same folder
        var siblings = Directory.GetFiles(dir)
            .Where(f => SupportedExtensions.Contains(Path.GetExtension(f)))
            .OrderBy(f => Path.GetFileName(f), NaturalStringComparer.Instance)
            .ToList();

        int idx = siblings.FindIndex(f => string.Equals(f, currentFilePath, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return null;
        int nextIdx = idx + direction;
        return (nextIdx >= 0 && nextIdx < siblings.Count) ? siblings[nextIdx] : null;
    }

    public List<FontInfo> GetSystemFonts()
    {
        var zhTw = XmlLanguage.GetLanguage("zh-tw");
        var zhHant = XmlLanguage.GetLanguage("zh-hant");
        var zhCn = XmlLanguage.GetLanguage("zh-cn");
        var enUs = XmlLanguage.GetLanguage("en-us");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var preferred = new List<FontInfo>();
        var others = new List<FontInfo>();

        foreach (var ff in Fonts.SystemFontFamilies)
        {
            string family = ff.FamilyNames.TryGetValue(enUs, out var enName)
                ? enName
                : ff.Source;

            string display =
                ff.FamilyNames.TryGetValue(zhTw, out var twName) ? twName :
                ff.FamilyNames.TryGetValue(zhHant, out var hantName) ? hantName :
                ff.FamilyNames.TryGetValue(zhCn, out var cnName) ? cnName :
                family;

            if (!seen.Add(family)) continue;

            bool isPref = PreferredFontNames.Any(p =>
                display.Contains(p, StringComparison.OrdinalIgnoreCase) ||
                family.Contains(p, StringComparison.OrdinalIgnoreCase));

            var info = new FontInfo(family, display == family ? family : $"{display} ({family})", isPref);
            if (isPref) preferred.Add(info);
            else others.Add(info);
        }

        // Sort preferred fonts in the exact curated order
        preferred.Sort((a, b) =>
        {
            int ia = Array.FindIndex(PreferredFontNames, p => a.DisplayName.Contains(p, StringComparison.OrdinalIgnoreCase));
            int ib = Array.FindIndex(PreferredFontNames, p => b.DisplayName.Contains(p, StringComparison.OrdinalIgnoreCase));
            if (ia != ib) return ia.CompareTo(ib);
            return string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase);
        });

        others.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase));
        preferred.AddRange(others);
        return preferred;
    }

    public string LoadJsonFile(string fileName)
    {
        string path = Path.Combine(DataDir, fileName);
        if (!File.Exists(path)) return "{}";
        try { return File.ReadAllText(path); }
        catch { return "{}"; }
    }

    public void SaveJsonFile(string fileName, string json)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            string path = Path.Combine(DataDir, fileName);
            File.WriteAllText(path, json);
        }
        catch { }
    }
}

public sealed class NaturalStringComparer : IComparer<string>
{
    public static readonly NaturalStringComparer Instance = new();

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string psz1, string psz2);

    public int Compare(string? x, string? y)
    {
        if (x == y) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        return StrCmpLogicalW(x, y);
    }
}
