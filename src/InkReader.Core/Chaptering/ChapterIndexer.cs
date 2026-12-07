using System.Text;
using System.Text.RegularExpressions;
using InkReader.Core.IO;

namespace InkReader.Core.Chaptering;

/// <summary>
/// 章节索引器：流式扫描全文，识别章节标题并记录字节/字符偏移。
/// 全文正文不进入内存，仅保留章节元数据。
/// </summary>
public sealed class ChapterIndexer
{
    private const int PreambleMinChars = 20; // 首个标题前内容超过该值才生成「开篇」伪章节

    private static readonly HashSet<char> HeadingFirstChars = new()
        { '第', 'C', 'c', '序', '楔', '尾', '后', '番' };

    private readonly Regex _regex;

    /// <summary>要求标题行之前必须是空行（抑制正文误判，默认开）。</summary>
    public bool RequireBlankLineBeforeHeading { get; init; } = true;

    /// <summary>标题行最大长度（超过视为正文）。</summary>
    public int MaxHeadingLength { get; init; } = 40;

    /// <summary>无标题文件的虚拟分章粒度（字符数）。</summary>
    public int VirtualChapterChars { get; init; } = 50_000;

    /// <summary>进度报告间隔（行数）。</summary>
    public int ProgressIntervalLines { get; init; } = 4096;

    /// <summary>首个标题前内容的伪章节标题。</summary>
    public string PreambleTitle { get; init; } = "开篇";

    public ChapterIndexer(Regex? regex = null)
    {
        _regex = regex ?? ChapterRegexes.CreateDefault();
    }

    public ChapterIndex BuildIndex(string filePath, Encoding encoding, int bomLength,
        IProgress<float>? progress = null, CancellationToken ct = default)
    {
        long fileLength = new FileInfo(filePath).Length;
        var chapters = new List<ChapterEntry>();
        var virtuals = new List<ChapterEntry>();
        long charOffset = 0;
        long lastVirtualChar = 0;
        bool sawHeading = false;
        bool prevBlank = true; // 文件开头视作空行，允许首个标题出现在第 0 行
        int lineCount = 0;

        foreach (var line in new RawLineScanner(filePath, encoding, bomLength).ReadLines(ct))
        {
            string text = line.Text;
            bool blank = string.IsNullOrWhiteSpace(text);

            if (!blank && text.Length <= MaxHeadingLength && IsHeading(text))
            {
                if (!RequireBlankLineBeforeHeading || prevBlank)
                {
                    if (!sawHeading && chapters.Count == 0 && charOffset >= PreambleMinChars)
                    {
                        chapters.Add(new ChapterEntry
                        {
                            Title = PreambleTitle,
                            ByteOffset = bomLength,
                            CharOffset = 0,
                            IsVirtual = false,
                        });
                    }
                    chapters.Add(new ChapterEntry
                    {
                        Title = text.Trim(),
                        ByteOffset = line.ByteOffset,
                        CharOffset = charOffset,
                        IsVirtual = false,
                    });
                    sawHeading = true;
                }
            }
            else if (!sawHeading && !blank &&
                     charOffset - lastVirtualChar >= VirtualChapterChars &&
                     line.ByteOffset > bomLength)
            {
                virtuals.Add(new ChapterEntry
                {
                    Title = $"片段 {virtuals.Count + 2}",
                    ByteOffset = line.ByteOffset,
                    CharOffset = charOffset,
                    IsVirtual = true,
                });
                lastVirtualChar = charOffset;
            }

            charOffset += line.CharLength;
            prevBlank = blank;

            if (progress != null && ++lineCount % ProgressIntervalLines == 0)
                progress.Report((float)((double)line.ByteOffset / fileLength));
        }

        if (progress != null) progress.Report(1f);

        List<ChapterEntry> finalChapters;
        bool isVirtual;
        if (chapters.Count > 0)
        {
            finalChapters = chapters;
            isVirtual = false;
        }
        else
        {
            isVirtual = true;
            finalChapters = new List<ChapterEntry>(virtuals.Count + 1)
            {
                new ChapterEntry
                {
                    Title = virtuals.Count > 0 ? "片段 1" : "全文",
                    ByteOffset = bomLength,
                    CharOffset = 0,
                    IsVirtual = true,
                },
            };
            finalChapters.AddRange(virtuals);
        }

        for (int i = 0; i < finalChapters.Count; i++)
        {
            var e = finalChapters[i];
            e.Index = i;
            e.ByteLength = (i + 1 < finalChapters.Count ? finalChapters[i + 1].ByteOffset : fileLength) - e.ByteOffset;
            e.CharLength = (i + 1 < finalChapters.Count ? finalChapters[i + 1].CharOffset : charOffset) - e.CharOffset;
        }

        return new ChapterIndex(finalChapters, charOffset, fileLength, isVirtual);
    }

    private bool IsHeading(string text)
    {
        string trimmed = text.Trim();
        if (trimmed.Length == 0 || !HeadingFirstChars.Contains(trimmed[0])) return false;
        try
        {
            return _regex.IsMatch(trimmed);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}
