using System.IO;
using System.Windows.Markup;
using System.Windows.Media;
using InkReader.App.ViewModels;

namespace InkReader.App.Services;

/// <summary>已导入的本地字体元数据，持久化于 settings 表（reader.custom_fonts）。</summary>
public sealed record ImportedFontRecord(
    string Id,
    string FileName,
    string FamilyName,
    string DisplayName,
    string OriginalFileName);

/// <summary>候选字体文件的解析与校验结果。</summary>
public sealed record FontInspectResult(
    bool IsValid,
    string FamilyName,
    string DisplayName,
    string? Error,
    string OriginalFileName);

/// <summary>
/// 正文字体的统一解析、导入与本地存储助手。
/// 分页器、阅读版心、纸面预览与字体弹窗共用 <see cref="CreateFontFamily"/>，避免渲染口径漂移。
/// </summary>
public static class BodyFontResolver
{
    public const string FallbackStack = "LXGW WenKai, KaiTi, STKaiti, SimSun, serif";
    public const string ImportedPrefix = "@font:";

    public static readonly string[] SupportedExtensions = [".ttf", ".otf", ".ttc"];

    private static readonly XmlLanguage LangZhCn = XmlLanguage.GetLanguage("zh-cn");
    private static readonly XmlLanguage LangZhHans = XmlLanguage.GetLanguage("zh-hans");
    private static readonly XmlLanguage LangZh = XmlLanguage.GetLanguage("zh");
    private static readonly XmlLanguage LangEnUs = XmlLanguage.GetLanguage("en-us");

    /// <summary>应用托管的字体复制目录；Debug 探针模式下自动重定向到临时输出目录。</summary>
    public static string GetFontsDirectory()
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("INKREADER_PROBE") is { Length: > 0 } probeDir)
            return Path.GetFullPath(Path.Combine(probeDir, "fonts"));
#endif
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "InkReader", "fonts");
    }

    /// <summary>生成已导入字体的内部栈令牌（便于分页缓存精确区分且避免逗号解析冲突）。</summary>
    public static string MakeImportedStack(string fileName, string familyName)
        => $"{ImportedPrefix}{fileName}|{familyName}";

    /// <summary>生成系统字体的内部栈字符串。</summary>
    public static string MakeSystemStack(string familyName)
        => $"{familyName}, {FallbackStack}";

    /// <summary>把字体栈令牌解析为 WPF <see cref="FontFamily"/>；文件缺失时安全回退默认字体栈。</summary>
    public static FontFamily CreateFontFamily(string fontStack, string? fontsDir = null)
    {
        if (string.IsNullOrWhiteSpace(fontStack))
            return new FontFamily(FallbackStack);

        if (fontStack.StartsWith(ImportedPrefix, StringComparison.Ordinal))
        {
            string rest = fontStack[ImportedPrefix.Length..];
            int sep = rest.IndexOf('|');
            if (sep > 0)
            {
                string fileName = rest[..sep];
                string familyName = rest[(sep + 1)..];
                string dir = Path.GetFullPath(fontsDir ?? GetFontsDirectory());
                string fullPath = Path.Combine(dir, fileName);
                if (File.Exists(fullPath))
                {
                    string dirUri = EnsureTrailingSlash(dir);
                    string escapedFile = Uri.EscapeDataString(fileName);
                    return new FontFamily(
                        new Uri(dirUri, UriKind.Absolute),
                        $"./{escapedFile}#{familyName}, {FallbackStack}");
                }
            }
            return new FontFamily(FallbackStack);
        }

        return new FontFamily(fontStack);
    }

    /// <summary>校验并解析待导入字体文件（不修改、不锁定原文件）。</summary>
    public static FontInspectResult InspectFontFile(string filePath)
    {
        string originalName = Path.GetFileName(filePath);
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return new FontInspectResult(false, string.Empty, string.Empty, "文件不存在", originalName);

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (!SupportedExtensions.Contains(ext))
            return new FontInspectResult(false, string.Empty, string.Empty, "仅支持 .ttf / .otf / .ttc", originalName);

        try
        {
            var info = new FileInfo(filePath);
            if (info.Length < 64)
                return new FontInspectResult(false, string.Empty, string.Empty, "文件过小或已损坏", originalName);

            Span<byte> header = stackalloc byte[4];
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (fs.Read(header) != 4)
                    return new FontInspectResult(false, string.Empty, string.Empty, "无法读取文件头", originalName);
            }

            if (!IsRecognizedSfntHeader(header))
                return new FontInspectResult(false, string.Empty, string.Empty, "不是有效的字体文件", originalName);

            string? dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
            if (string.IsNullOrEmpty(dir))
                return new FontInspectResult(false, string.Empty, string.Empty, "无法解析文件路径", originalName);

            var baseUri = new Uri(EnsureTrailingSlash(dir), UriKind.Absolute);
            string escaped = Uri.EscapeDataString(originalName);
            var families = Fonts.GetFontFamilies(baseUri, "./" + escaped);
            var first = families.FirstOrDefault();
            if (first is null)
                return new FontInspectResult(false, string.Empty, string.Empty, "未解析到字体族", originalName);

            string familyName = ExtractCanonicalFamilyName(first);
            string displayName = ExtractDisplayName(first, familyName);
            if (string.IsNullOrWhiteSpace(familyName))
                return new FontInspectResult(false, string.Empty, string.Empty, "字体族名为空", originalName);

            return new FontInspectResult(true, familyName, displayName, null, originalName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                       or UriFormatException or FileFormatException)
        {
            return new FontInspectResult(false, string.Empty, string.Empty, "字体文件已损坏或无法读取", originalName);
        }
    }

    /// <summary>将校验通过的字体复制到应用字体目录（纯 ASCII 随机文件名避免 WPF URI 编码问题）。</summary>
    public static ImportedFontRecord ImportFontFile(
        string sourcePath,
        FontInspectResult inspected,
        string? fontsDir = null)
    {
        if (!inspected.IsValid)
            throw new InvalidOperationException(inspected.Error ?? "字体文件无效");

        string dir = Path.GetFullPath(fontsDir ?? GetFontsDirectory());
        Directory.CreateDirectory(dir);

        string id = Guid.NewGuid().ToString("N")[..12];
        string ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        string fileName = $"f_{id}{ext}";
        string targetPath = Path.Combine(dir, fileName);

        File.Copy(sourcePath, targetPath, overwrite: false);
        return new ImportedFontRecord(id, fileName, inspected.FamilyName, inspected.DisplayName, inspected.OriginalFileName);
    }

    /// <summary>尽最大努力删除托管目录中的字体文件（若 DirectWrite 暂未释放句柄，下次启动时由 <see cref="CleanupOrphanFiles"/> 清理）。</summary>
    public static bool TryDeleteFontFile(string fileName, string? fontsDir = null)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        try
        {
            string dir = Path.GetFullPath(fontsDir ?? GetFontsDirectory());
            string fullPath = Path.Combine(dir, Path.GetFileName(fileName));
            if (!File.Exists(fullPath)) return true;
            File.Delete(fullPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>清理目录中不再被记录引用的孤儿字体文件。</summary>
    public static void CleanupOrphanFiles(IEnumerable<ImportedFontRecord> activeRecords, string? fontsDir = null)
    {
        try
        {
            string dir = Path.GetFullPath(fontsDir ?? GetFontsDirectory());
            if (!Directory.Exists(dir)) return;

            var keep = activeRecords.Select(r => r.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.EnumerateFiles(dir))
            {
                string name = Path.GetFileName(file);
                if (keep.Contains(name)) continue;
                try { File.Delete(file); }
                catch { /* 可能仍被占用，留待下次启动清理 */ }
            }
        }
        catch
        {
            // 启动清理失败不阻塞正常阅读
        }
    }

    /// <summary>枚举本机已安装的系统字体（优先中文名，中文名排前，排除内置预设重名项）。</summary>
    public static IReadOnlyList<FontOptionVm> LoadSystemFonts(ISet<string>? excludeNames = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<FontOptionVm>();

        foreach (var ff in Fonts.SystemFontFamilies)
        {
            string familyName = ExtractCanonicalFamilyName(ff);
            if (string.IsNullOrWhiteSpace(familyName)) continue;
            if (excludeNames?.Contains(familyName) == true) continue;
            if (!seen.Add(familyName)) continue;

            string displayName = ExtractDisplayName(ff, familyName);
            list.Add(new FontOptionVm
            {
                Name = familyName,
                FamilyName = familyName,
                Stack = MakeSystemStack(familyName),
                DisplayName = displayName,
                Source = FontSourceKind.System,
                CachedFamily = ff,
            });
        }

        return list
            .OrderByDescending(f => ContainsCjk(f.DisplayName))
            .ThenBy(f => f.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>构造已导入字体对应的视图选项。</summary>
    public static FontOptionVm ToOptionVm(ImportedFontRecord record, string? fontsDir = null)
    {
        string stack = MakeImportedStack(record.FileName, record.FamilyName);
        return new FontOptionVm
        {
            Name = MakeSettingName(record.Id),
            FamilyName = record.FamilyName,
            Stack = stack,
            DisplayName = record.DisplayName,
            Source = FontSourceKind.Imported,
            ImportedId = record.Id,
            FileName = record.FileName,
            OriginalFileName = record.OriginalFileName,
            CachedFamily = CreateFontFamily(stack, fontsDir),
        };
    }

    /// <summary>已导入字体写入 reader.font_family 时的稳定键。</summary>
    public static string MakeSettingName(string importedId) => $"imported:{importedId}";

    private static bool IsRecognizedSfntHeader(ReadOnlySpan<byte> h)
    {
        // TrueType 0x00010000
        if (h[0] == 0x00 && h[1] == 0x01 && h[2] == 0x00 && h[3] == 0x00) return true;
        // 'OTTO' (CFF OpenType), 'ttcf' (TrueType Collection), 'true' (Apple TTF), 'typ1'
        return (h[0] == 'O' && h[1] == 'T' && h[2] == 'T' && h[3] == 'O')
            || (h[0] == 't' && h[1] == 't' && h[2] == 'c' && h[3] == 'f')
            || (h[0] == 't' && h[1] == 'r' && h[2] == 'u' && h[3] == 'e')
            || (h[0] == 't' && h[1] == 'y' && h[2] == 'p' && h[3] == '1');
    }

    private static string ExtractCanonicalFamilyName(FontFamily ff)
    {
        if (ff.FamilyNames.TryGetValue(LangEnUs, out string? en) && !string.IsNullOrWhiteSpace(en))
            return en.Trim();
        var any = ff.FamilyNames.Values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        if (!string.IsNullOrWhiteSpace(any)) return any.Trim();

        string source = ff.Source ?? string.Empty;
        int hash = source.IndexOf('#');
        return (hash >= 0 ? source[(hash + 1)..] : source).Trim();
    }

    private static string ExtractDisplayName(FontFamily ff, string fallback)
    {
        if (ff.FamilyNames.TryGetValue(LangZhCn, out string? zhCn) && !string.IsNullOrWhiteSpace(zhCn))
            return zhCn.Trim();
        if (ff.FamilyNames.TryGetValue(LangZhHans, out string? zhHans) && !string.IsNullOrWhiteSpace(zhHans))
            return zhHans.Trim();
        if (ff.FamilyNames.TryGetValue(LangZh, out string? zh) && !string.IsNullOrWhiteSpace(zh))
            return zh.Trim();
        return fallback;
    }

    private static bool ContainsCjk(string text)
    {
        foreach (char ch in text)
        {
            if (ch is >= '\u4E00' and <= '\u9FFF') return true;
        }
        return false;
    }

    private static string EnsureTrailingSlash(string dir)
        => dir.EndsWith(Path.DirectorySeparatorChar) || dir.EndsWith(Path.AltDirectorySeparatorChar)
            ? dir
            : dir + Path.DirectorySeparatorChar;
}
