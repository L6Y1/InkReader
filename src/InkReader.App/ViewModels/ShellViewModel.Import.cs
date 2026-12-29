using System.IO;
using InkReader.Data.Repositories;

namespace InkReader.App.ViewModels;

/// <summary>外壳的文件/文件夹批量导入编排。</summary>
public partial class ShellViewModel
{
    /// <summary>最近一次批量/文件夹导入任务，供单元测试与探针等待。</summary>
    public Task? PendingImport { get; private set; }

    /// <summary>从拖放入口导入一个或多个文件或文件夹。</summary>
    public Task ImportDroppedPathsAsync(IReadOnlyList<string> paths) => RunImportAsync(paths);

    private Task RunImportAsync(IReadOnlyList<string> paths)
    {
        var task = ImportPathsSafelyAsync(paths);
        PendingImport = task;
        return task;
    }

    private async Task ImportPathsSafelyAsync(IReadOnlyList<string> paths)
    {
        try
        {
            await ImportPathsAsync(paths);
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("ImportBooks", ex);
            ShowToast("导入失败：" + ex.Message);
        }
    }

    private async Task ImportPathsAsync(IReadOnlyList<string> rawPaths)
    {
        if (Shelf.IsBusy) return;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = new List<string>();
        var looseTxtFiles = new List<string>();
        int skippedNonTxt = 0;

        foreach (string raw in rawPaths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(raw);
            }
            catch
            {
                skippedNonTxt++;
                continue;
            }
            if (!seen.Add(fullPath)) continue;

            if (Directory.Exists(fullPath))
                directories.Add(fullPath);
            else if (File.Exists(fullPath) && fullPath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                looseTxtFiles.Add(fullPath);
            else
                skippedNonTxt++;
        }

        // 单选/单拖 1 个有效 TXT 保持现行直开体验
        if (directories.Count == 0 && looseTxtFiles.Count == 1 && skippedNonTxt == 0)
        {
            await OpenBookAsync(looseTxtFiles[0]);
            return;
        }

        Shelf.IsBusy = true;
        try
        {
            var rejectedFolders = new List<string>();
            var emptyFolders = new List<string>();
            var validFolders = new List<(string Name, List<string> Files)>();

            var enumOptions = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                MatchCasing = MatchCasing.CaseInsensitive,
            };

            foreach (string dir in directories)
            {
                string folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(dir)).Trim();
                if (folderName.Length == 0)
                {
                    rejectedFolders.Add("文件夹名称无效，已取消导入");
                    continue;
                }
                if (folderName.Length > ShelfRepository.MaxNameLength)
                {
                    rejectedFolders.Add($"文件夹「{TruncateName(folderName, 12)}」名称超过 {ShelfRepository.MaxNameLength} 个字，已取消导入");
                    continue;
                }
                if (string.Equals(folderName, ShelfRepository.AllBooksName, StringComparison.Ordinal))
                {
                    rejectedFolders.Add($"文件夹名称不能为内置名「{ShelfRepository.AllBooksName}」，已取消导入");
                    continue;
                }

                var txtFiles = Directory.EnumerateFiles(dir, "*.txt", enumOptions)
                    .Where(f => f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (txtFiles.Count == 0)
                {
                    emptyFolders.Add(folderName);
                    continue;
                }
                validFolders.Add((folderName, txtFiles));
            }

            if (validFolders.Count == 0 && looseTxtFiles.Count == 0)
            {
                ShowToast(BuildEmptyImportToast(rejectedFolders, emptyFolders));
                return;
            }

            ShowToast("正在导入…");
            var tocEngine = Settings.Toc.CreateGlobalEngine();

            int createdShelves = 0;
            int newlyImported = 0;
            int linkedToShelf = 0;
            int alreadyPresent = 0;
            int failedFiles = 0;
            long? singleFolderShelfId = null;
            bool singleFolderCreated = false;
            string singleFolderName = string.Empty;

            foreach (var (folderName, files) in validFolders)
            {
                var shelf = await _library.FindShelfByNameAsync(folderName);
                bool created = false;
                if (shelf is null)
                {
                    shelf = await _library.CreateShelfAsync(folderName);
                    created = true;
                    createdShelves++;
                }

                if (validFolders.Count == 1 && looseTxtFiles.Count == 0)
                {
                    singleFolderShelfId = shelf.Id;
                    singleFolderCreated = created;
                    singleFolderName = shelf.Name;
                }

                foreach (string file in files)
                {
                    try
                    {
                        var result = await _library.ImportBookAsync(file, tocRules: tocEngine);
                        bool added = await _library.AddBookToShelfAsync(shelf.Id, result.BookId);
                        if (result.IsNew) newlyImported++;
                        else if (added) linkedToShelf++;
                        else alreadyPresent++;
                    }
                    catch (Exception ex)
                    {
                        failedFiles++;
                        App.WriteCrashLog("ImportBooks/File", ex);
                    }
                }
            }

            long? looseTargetShelfId = Shelf.CurrentShelfId;
            foreach (string file in looseTxtFiles)
            {
                try
                {
                    var result = await _library.ImportBookAsync(file, tocRules: tocEngine);
                    bool added = looseTargetShelfId is { } sid && await _library.AddBookToShelfAsync(sid, result.BookId);
                    if (result.IsNew) newlyImported++;
                    else if (added) linkedToShelf++;
                    else alreadyPresent++;
                }
                catch (Exception ex)
                {
                    failedFiles++;
                    App.WriteCrashLog("ImportBooks/File", ex);
                }
            }

            if (createdShelves > 0 || newlyImported > 0 || linkedToShelf > 0)
                await Shelf.RefreshAsync();

            if (!IsReaderOpen && singleFolderShelfId is { } targetId)
                await Shelf.SelectShelfAsync(targetId);

            ShowToast(BuildImportSummaryToast(
                validFolders.Count,
                looseTxtFiles.Count,
                singleFolderCreated,
                singleFolderName,
                createdShelves,
                newlyImported,
                linkedToShelf,
                alreadyPresent,
                failedFiles,
                skippedNonTxt,
                rejectedFolders.Count,
                emptyFolders.Count));
        }
        finally
        {
            Shelf.IsBusy = false;
        }
    }

    private static string BuildEmptyImportToast(IReadOnlyList<string> rejectedFolders, IReadOnlyList<string> emptyFolders)
    {
        if (rejectedFolders.Count == 1) return rejectedFolders[0];
        if (rejectedFolders.Count > 1) return $"有 {rejectedFolders.Count} 个文件夹名称不合法，已取消导入";
        if (emptyFolders.Count == 1) return $"文件夹「{emptyFolders[0]}」中未找到可导入的 TXT 文件";
        if (emptyFolders.Count > 1) return "所选文件夹中未找到可导入的 TXT 文件";
        return "未找到可导入的 TXT 文件";
    }

    private string BuildImportSummaryToast(
        int validFolderCount,
        int looseFileCount,
        bool singleFolderCreated,
        string singleFolderName,
        int createdShelves,
        int newlyImported,
        int linkedToShelf,
        int alreadyPresent,
        int failedFiles,
        int skippedNonTxt,
        int rejectedFolderCount,
        int emptyFolderCount)
    {
        int added = newlyImported + linkedToShelf;
        string headline;

        if (validFolderCount == 1 && looseFileCount == 0)
        {
            if (added > 0)
                headline = singleFolderCreated
                    ? $"已新建书架「{singleFolderName}」并导入 {added} 本书"
                    : $"已将 {added} 本书加入「{singleFolderName}」";
            else if (alreadyPresent > 0)
                headline = $"「{singleFolderName}」中已包含全部 {alreadyPresent} 本书";
            else
                headline = $"导入失败 {failedFiles} 本";
        }
        else if (validFolderCount > 0)
        {
            if (added > 0)
                headline = createdShelves > 0
                    ? $"已新建 {createdShelves} 个书架并导入 {added} 本书"
                    : $"已导入 {added} 本书";
            else if (alreadyPresent > 0)
                headline = $"所选 {alreadyPresent} 本书均已在书架中";
            else
                headline = $"导入失败 {failedFiles} 本";
        }
        else
        {
            if (added > 0)
                headline = Shelf.CurrentShelfId is not null
                    ? $"已导入 {added} 本书到「{Shelf.CurrentShelfName}」"
                    : $"已导入 {added} 本书";
            else if (alreadyPresent > 0)
                headline = Shelf.CurrentShelfId is not null
                    ? $"所选 {alreadyPresent} 本书均已在「{Shelf.CurrentShelfName}」中"
                    : $"所选 {alreadyPresent} 本书均已在书架中";
            else
                headline = $"导入失败 {failedFiles} 本";
        }

        var notes = new List<string>();
        if (alreadyPresent > 0 && added > 0) notes.Add($"跳过 {alreadyPresent} 本已存在");
        if (skippedNonTxt > 0) notes.Add($"跳过 {skippedNonTxt} 个非 TXT 文件");
        if (rejectedFolderCount > 0) notes.Add($"跳过 {rejectedFolderCount} 个名称不合法文件夹");
        if (emptyFolderCount > 0) notes.Add($"跳过 {emptyFolderCount} 个空文件夹");
        if (failedFiles > 0 && (added > 0 || alreadyPresent > 0)) notes.Add($"失败 {failedFiles} 本");

        return notes.Count == 0 ? headline : $"{headline}（{string.Join("，", notes)}）";
    }

    private static string TruncateName(string name, int maxChars)
        => name.Length <= maxChars ? name : name[..maxChars] + "…";
}
