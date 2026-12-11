using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InkReader.Core.IO;
using InkReader.Core.Search;

namespace InkReader.App.ViewModels;

/// <summary>
/// 全文搜索：结果流式加入列表；开始新的搜索时，上一次搜索被取消，它的结果不再加入列表。
/// </summary>
public partial class SearchViewModel(Func<BookContext?> bookProvider) : ObservableObject
{
    public const string IdleStatus = "输入关键词回车搜索；搜索过程流式呈现";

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

        Results.Clear();
        StatusText = "搜索中…";
        int generation = ++_generation;
        var chapters = book.Index.Chapters;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            // 文件扫描在后台线程进行；结果回到界面线程后再加入列表
            await Task.Run(async () =>
            {
                var searcher = new StreamSearcher();
                await foreach (var hit in searcher.SearchAsync(book, keyword).WithCancellation(token))
                {
                    var result = new SearchResultVm
                    {
                        ChapterTitle = chapters[hit.ChapterIndex].Title,
                        Excerpt = ReaderViewModel.CollapseSpaces(hit.Excerpt),
                        Keyword = keyword,
                        GlobalOffset = hit.GlobalCharOffset,
                        KeywordLength = keyword.Length,
                    };
                    await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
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
            // 被新的搜索或换书取消
        }
        catch (Exception ex)
        {
            StatusText = "搜索失败：" + ex.Message;
        }
    }

    private int _generation;

    /// <summary>取消正在进行的搜索（换书或关闭阅读页时调用）。</summary>
    public void Cancel() => SearchCommand.Cancel();
}
