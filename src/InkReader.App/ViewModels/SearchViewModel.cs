using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InkReader.Core.Replacement;
using InkReader.Core.IO;
using InkReader.Core.Search;

namespace InkReader.App.ViewModels;

/// <summary>
/// 全文搜索：结果流式加入列表；开始新的搜索时，上一次搜索被取消，它的结果不再加入列表。
/// 搜索以原文为底本，但命中落在被净化删除的区间内时由 <see cref="StreamSearcher"/> 过滤掉
/// （作者话保留在正文里，照常命中）。规则或总开关变化后调用 <see cref="OnCleanupChanged"/>。
/// </summary>
public partial class SearchViewModel(
    Func<BookContext?> bookProvider,
    Func<ReplacementEngine?>? cleanupProvider = null,
    Func<int, string>? chapterTitleProvider = null) : ObservableObject
{
    public const string IdleStatus = "输入关键词回车搜索；搜索过程流式呈现";
    public const string ReplacementChangedStatus = "替换净化设置已变更，请重新搜索";
    public const string IndexChangedStatus = "目录规则已变更，请重新搜索";

    public ObservableCollection<SearchResultVm> Results { get; } = [];

    [ObservableProperty]
    private string _keyword = string.Empty;

    [ObservableProperty]
    private string _statusText = IdleStatus;

    [ObservableProperty]
    private SearchResultVm? _selectedResult;

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task SearchAsync(CancellationToken token)
    {
        var book = bookProvider();
        string keyword = Keyword.Trim();
        if (book is null || keyword.Length == 0) return;

        var cleanup = cleanupProvider?.Invoke();
        Results.Clear();
        StatusText = "搜索中…";
        int generation = ++_generation;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            // 文件扫描在后台线程进行；结果回到界面线程后再加入列表
            await Task.Run(async () =>
            {
                var searcher = new StreamSearcher();
                await foreach (var hit in searcher.SearchAsync(book, keyword, ct: token, cleanup: cleanup).WithCancellation(token))
                {
                    var result = new SearchResultVm
                    {
                        ChapterTitle = chapterTitleProvider?.Invoke(hit.ChapterIndex)
                                       ?? book.Index.QualifiedTitle(hit.ChapterIndex),
                        Excerpt = ReaderViewModel.CollapseSpaces(hit.Excerpt),
                        Keyword = keyword,
                        GlobalOffset = hit.GlobalCharOffset,
                        KeywordLength = keyword.Length,
                    };
                    var app = System.Windows.Application.Current;
                    if (app is null)
                    {
                        // 无界面宿主（单元测试）直接加入；正式运行由界面线程调度
                        if (generation != _generation) return;
                        Results.Add(result);
                        if (Results.Count % 50 == 0)
                            StatusText = $"已找到 {Results.Count} 处…";
                        continue;
                    }
                    await app.Dispatcher.InvokeAsync(() =>
                    {
                        if (generation != _generation) return;   // 已经开始了新的搜索
                        Results.Add(result);
                        if (Results.Count % 50 == 0)
                            StatusText = $"已找到 {Results.Count} 处…";
                    });
                }
            }, token);
            StatusText = $"「{keyword}」共 {Results.Count} 处 · 流式搜索完成用时 {elapsed.Elapsed.TotalSeconds:0.0}s";
        }
        catch (OperationCanceledException)
        {
            // 被新的搜索、换书或净化设置变更取消
        }
        catch (Exception ex)
        {
            StatusText = "搜索失败：" + ex.Message;
        }
    }

    private int _generation;

    /// <summary>取消正在进行的搜索（换书或关闭阅读页时调用）。</summary>
    public void Cancel() => SearchCommand.Cancel();

    /// <summary>
    /// 净化规则或总开关变化：终止进行中的搜索，清空结果与状态行，
    /// 状态改为「净化设置已变更，请重新搜索」（被删除的命中不可再展示）。
    /// </summary>
    public void OnCleanupChanged() => OnIndexChanged(ReplacementChangedStatus);

    /// <summary>索引重建或目录规则变化后：终止搜索、清空结果并显示指定提示。</summary>
    public void OnIndexChanged(string status)
    {
        Cancel();
        _generation++;   // 让旧搜索已经排队的界面回调一并作废
        Results.Clear();
        StatusText = status;
    }
}
