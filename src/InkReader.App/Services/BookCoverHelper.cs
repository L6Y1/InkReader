using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace InkReader.App.Services;

/// <summary>
/// 自定义封面图片加载、拷贝与清理工具。
/// 加载时使用 OnLoad + Freeze 避免锁定磁盘文件，删书或恢复默认时只清理托管目录下的文件。
/// </summary>
public static class BookCoverHelper
{
    private static readonly HashSet<string> SupportedExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".bmp" };

    public static ImageSource? LoadCoverImage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            string full = Path.GetFullPath(path);
            if (!File.Exists(full)) return null;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.UriSource = new Uri(full, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public static string CopyToManagedCovers(string sourcePath, string coversDir, long bookId)
    {
        Directory.CreateDirectory(coversDir);
        string ext = Path.GetExtension(sourcePath);
        if (!SupportedExtensions.Contains(ext)) ext = ".png";
        string destName = $"book_{bookId}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}{ext.ToLowerInvariant()}";
        string destPath = Path.Combine(coversDir, destName);
        File.Copy(sourcePath, destPath, overwrite: true);
        return Path.GetFullPath(destPath);
    }

    public static void TryDeleteManagedCover(string? path, string coversDir)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            string dir = Path.GetFullPath(coversDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                         + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(path);
            if (full.StartsWith(dir, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                File.Delete(full);
        }
        catch
        {
            // 删除旧封面失败不影响主流程
        }
    }
}
