using System.Text;
using InkReader.Core.IO;

namespace InkReader.Core.Chaptering;

/// <summary>
/// 章节索引器：流式扫描全文，识别卷 / 部分组头与章节标题并记录字节 / 字符偏移。
/// 全文正文不进入内存，仅保留章节元数据；卷 / 部不进入可阅读章节序列，只形成目录分组。
/// 兼容「第五卷名震一方第六百四十八章至木灵婴」这类卷前缀与章标题同行的写法。
/// </summary>
public sealed class ChapterIndexer
{
    private const int PreambleMinChars = 20; // 首个标题前内容超过该值才生成「开篇」伪章节

    /// <summary>要求标题行之前必须是空行（抑制正文误判，默认开）。卷头之后紧跟的章标题不受此限。</summary>
    public bool RequireBlankLineBeforeHeading { get; init; } = true;

    /// <summary>标题行最大长度（超过视为正文）。</summary>
    public int MaxHeadingLength { get; init; } = 40;

    /// <summary>无标题文件的虚拟分章粒度（字符数）。</summary>
    public int VirtualChapterChars { get; init; } = 50_000;

    /// <summary>进度报告间隔（行数）。</summary>
    public int ProgressIntervalLines { get; init; } = 4096;

    /// <summary>首个标题前内容的伪章节标题。</summary>
    public string PreambleTitle { get; init; } = "开篇";

    private sealed class ScanItem
    {
        public bool IsVolume;
        public string Title = string.Empty;
        public long ByteOffset;
        public long CharOffset;
        public ChapterEntry? Entry;

        /// <summary>卷项为卷的单位 / 编号；章节项为章节的单位 / 编号。</summary>
        public ChapterUnit? Unit;
        public int? Number;
    }

    private sealed class GroupBuilder(string title, bool isImplicit, ChapterUnit? unit = null, int? number = null)
    {
        public string Title { get; } = title;
        public bool IsImplicit { get; } = isImplicit;
        public ChapterUnit? Unit { get; } = unit;
        public int? Number { get; } = number;
        public int Count { get; set; }
    }

    public ChapterIndex BuildIndex(string filePath, Encoding encoding, int bomLength,
        IProgress<float>? progress = null, CancellationToken ct = default)
    {
        long fileLength = new FileInfo(filePath).Length;
        var items = new List<ScanItem>();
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
            bool acceptedHeading = false;
            bool acceptedVolume = false;

            if (!blank && text.Length <= MaxHeadingLength &&
                ChapterHeadingParser.TryParse(text, out var heading))
            {
                if (!RequireBlankLineBeforeHeading || prevBlank)
                {
                    if (heading.IsVolume)
                    {
                        items.Add(new ScanItem
                        {
                            IsVolume = true,
                            Title = heading.Title,
                            Unit = heading.Unit,
                            Number = heading.Number,
                            ByteOffset = line.ByteOffset,
                            CharOffset = charOffset,
                        });
                        sawHeading = true;
                        acceptedHeading = true;
                        acceptedVolume = true;
                    }
                    else
                    {
                        if (!sawHeading && items.Count == 0 && charOffset >= PreambleMinChars)
                        {
                            items.Add(new ScanItem
                            {
                                Title = PreambleTitle,
                                ByteOffset = bomLength,
                                CharOffset = 0,
                                Entry = new ChapterEntry
                                {
                                    Title = PreambleTitle,
                                    ByteOffset = bomLength,
                                    CharOffset = 0,
                                    IsVirtual = false,
                                },
                            });
                        }

                        // 同行卷前缀：先登记一个卷项（与章节同一偏移），分组时按卷号归并
                        if (heading.VolumeTitle is not null)
                        {
                            items.Add(new ScanItem
                            {
                                IsVolume = true,
                                Title = heading.VolumeTitle,
                                Unit = heading.VolumeUnit,
                                Number = heading.VolumeNumber,
                                ByteOffset = line.ByteOffset,
                                CharOffset = charOffset,
                            });
                        }

                        items.Add(new ScanItem
                        {
                            Title = heading.Title,
                            Unit = heading.Unit,
                            Number = heading.Number,
                            ByteOffset = line.ByteOffset,
                            CharOffset = charOffset,
                            Entry = new ChapterEntry
                            {
                                Title = heading.Title,
                                ByteOffset = line.ByteOffset,
                                CharOffset = charOffset,
                                IsVirtual = false,
                                Unit = heading.Unit,
                                Number = heading.Number,
                            },
                        });
                        sawHeading = true;
                        acceptedHeading = true;
                    }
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
            // 卷头之后紧跟章标题（中间没有空行）时仍应识别为标题
            prevBlank = blank || (acceptedHeading && acceptedVolume);

            if (progress != null && ++lineCount % ProgressIntervalLines == 0)
                progress.Report((float)((double)line.ByteOffset / fileLength));
        }

        if (progress != null) progress.Report(1f);

        List<ChapterEntry> finalChapters;
        List<ChapterGroup> groups;
        List<ScanItem> volumeItems = [];
        bool isVirtual;

        if (items.Any(it => !it.IsVolume))
        {
            finalChapters = new List<ChapterEntry>();
            var builders = new List<GroupBuilder>();
            ScanItem? pendingVolume = null;

            foreach (var item in items)
            {
                if (item.IsVolume)
                {
                    // 与当前卷同卷号、且整行在当前卷名之后还有文字：这是缺失章标记的章节标题
                    // （如「第十卷魔界之战1875」「第十卷魔界之战人魔之战（二）」），按章节收下
                    if (builders.Count > 0 && !builders[^1].IsImplicit &&
                        SameVolume(builders[^1], item) &&
                        item.Title.StartsWith(builders[^1].Title, StringComparison.Ordinal))
                    {
                        string remainder = item.Title[builders[^1].Title.Length..].Trim();
                        if (remainder.Length >= 2 && !remainder.StartsWith('第'))
                        {
                            var rescued = new ChapterEntry
                            {
                                Title = remainder,
                                ByteOffset = item.ByteOffset,
                                CharOffset = item.CharOffset,
                                IsVirtual = false,
                                GroupIndex = builders.Count - 1,
                            };
                            builders[^1].Count++;
                            finalChapters.Add(rescued);
                            pendingVolume = null;
                            continue;
                        }
                    }

                    // 同一卷号再次出现（重复卷头、后续章节再次带同一卷前缀）：沿用当前卷，不拆卷
                    if (builders.Count > 0 && !builders[^1].IsImplicit && SameVolume(builders[^1], item))
                    {
                        pendingVolume = null;
                        volumeItems.Add(item);
                        continue;
                    }

                    // 新卷头先挂起，等其后的第一个章节才成立分组（连续卷头 / 末尾卷头形成的空卷丢弃）
                    pendingVolume = item;
                    volumeItems.Add(item);
                    continue;
                }

                var entry = item.Entry!;
                if (pendingVolume is not null)
                {
                    builders.Add(new GroupBuilder(pendingVolume.Title, isImplicit: false,
                        pendingVolume.Unit, pendingVolume.Number));
                    pendingVolume = null;
                }
                else if (builders.Count == 0)
                {
                    // 首个卷头之前的章节归入隐含的「未分卷」组
                    builders.Add(new GroupBuilder(ChapterIndex.UnsectionedGroupTitle, isImplicit: true));
                }

                entry.GroupIndex = builders.Count - 1;
                builders[^1].Count++;
                finalChapters.Add(entry);
            }

            bool hasRealGroup = builders.Any(b => !b.IsImplicit);
            if (hasRealGroup)
            {
                groups = new List<ChapterGroup>(builders.Count);
                int start = 0;
                for (int g = 0; g < builders.Count; g++)
                {
                    groups.Add(new ChapterGroup
                    {
                        Index = g,
                        Title = builders[g].Title,
                        IsImplicit = builders[g].IsImplicit,
                        StartChapter = start,
                        ChapterCount = builders[g].Count,
                    });
                    start += builders[g].Count;
                }
            }
            else
            {
                // 没有真正生效的卷分组：目录平铺
                groups = [];
                foreach (var c in finalChapters) c.GroupIndex = -1;
            }
            isVirtual = false;
        }
        else
        {
            isVirtual = true;
            groups = [];
            finalChapters = new List<ChapterEntry>(virtuals.Count + 1)
            {
                new()
                {
                    Title = virtuals.Count > 0 ? "片段 1" : "全文",
                    ByteOffset = bomLength,
                    CharOffset = 0,
                    IsVirtual = true,
                },
            };
            finalChapters.AddRange(virtuals);
        }

        int volumeCursor = 0;
        for (int i = 0; i < finalChapters.Count; i++)
        {
            var e = finalChapters[i];
            e.Index = i;
            long endByte = i + 1 < finalChapters.Count ? finalChapters[i + 1].ByteOffset : fileLength;
            long endChar = i + 1 < finalChapters.Count ? finalChapters[i + 1].CharOffset : charOffset;

            // 卷头行不属于任何章节正文：前一章在卷头处截断，卷头也不进入后一章开头
            while (volumeCursor < volumeItems.Count && volumeItems[volumeCursor].ByteOffset <= e.ByteOffset)
                volumeCursor++;
            if (volumeCursor < volumeItems.Count && volumeItems[volumeCursor].ByteOffset < endByte)
            {
                endByte = volumeItems[volumeCursor].ByteOffset;
                endChar = volumeItems[volumeCursor].CharOffset;
            }

            e.ByteLength = endByte - e.ByteOffset;
            e.CharLength = endChar - e.CharOffset;
        }

        return new ChapterIndex(finalChapters, groups, charOffset, fileLength, isVirtual);
    }

    /// <summary>两个卷头是否属于同一卷：都有编号时按编号（同号即同一卷，卷名细节差异视为同一卷），否则按标题。</summary>
    private static bool SameVolume(GroupBuilder builder, ScanItem item)
    {
        if (builder.Unit is null || builder.Unit != item.Unit) return false;
        if (builder.Number is not null && item.Number is not null)
            return builder.Number == item.Number;
        return string.Equals(builder.Title, item.Title, StringComparison.Ordinal);
    }
}
