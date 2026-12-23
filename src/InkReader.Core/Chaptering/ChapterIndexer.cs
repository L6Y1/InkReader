using System.Text;
using InkReader.Core.IO;
using InkReader.Core.Toc;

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

        /// <summary>重复章节（正文近乎相同的插错位置副本）已被去重，不进入目录与正文。</summary>
        public bool Dropped;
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
        IProgress<float>? progress = null, CancellationToken ct = default, TocRuleEngine? rules = null)
    {
        var engine = rules ?? TocRuleEngine.Default;
        var ruleHits = new Dictionary<string, int>(StringComparer.Ordinal);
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

            // 目录规则引擎内部做去装饰、40 字上限、整行匹配与内置防误判
            if (!blank && engine.TryMatch(text, out var matched))
            {
                var heading = matched.ToHeading();
                if (!RequireBlankLineBeforeHeading || prevBlank)
                {
                    ruleHits.TryGetValue(matched.RuleId, out int hitCount);
                    ruleHits[matched.RuleId] = hitCount + 1;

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
        List<ScanItem> droppedItems = [];
        bool isVirtual;

        if (items.Any(it => !it.IsVolume))
        {
            MarkDuplicateChapters(items, filePath, encoding, fileLength, droppedItems, ct);
            finalChapters = new List<ChapterEntry>();
            var builders = new List<GroupBuilder>();
            ScanItem? pendingVolume = null;

            foreach (var item in items)
            {
                if (item.Dropped) continue;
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
        int dropCursor = 0;
        droppedItems.Sort((a, b) => a.ByteOffset.CompareTo(b.ByteOffset));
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

            // 被去重的重复章节整段不属于任何章节：前一章在重复副本处截断，副本内容不再显示 / 搜索 / 朗读
            while (dropCursor < droppedItems.Count && droppedItems[dropCursor].ByteOffset <= e.ByteOffset)
                dropCursor++;
            if (dropCursor < droppedItems.Count && droppedItems[dropCursor].ByteOffset < endByte)
            {
                endByte = droppedItems[dropCursor].ByteOffset;
                endChar = droppedItems[dropCursor].CharOffset;
            }

            e.ByteLength = endByte - e.ByteOffset;
            e.CharLength = endChar - e.CharOffset;
        }

        return new ChapterIndex(finalChapters, groups, charOffset, fileLength, isVirtual,
            engine.Fingerprint, ruleHits);
    }

    // ---- 重复章节去重 ----

    /// <summary>只跟相邻多少个章节内的同名章节比较正文（限制读取量，也避免误伤远隔的同名番外）。</summary>
    private const int DuplicateChapterWindow = 30;

    /// <summary>去空白与标点后正文少于此长度时不做重复判定（短章 / 短番外保留）。</summary>
    private const int DuplicateMinBodyChars = 120;

    /// <summary>单章重复比较最多读取的字节数。</summary>
    private const int DuplicateMaxCompareBytes = 300_000;

    /// <summary>去掉标点空白后的正文二元组 Dice 相似度阈值。</summary>
    private const double DuplicateBodySimilarity = 0.8;

    /// <summary>丢掉紧邻重复标题行后，前一个标题下剩余正文（去掉标题本身）允许的最大去标点字符数。</summary>
    private const int InlineRepeatMaxBodyChars = 20;

    /// <summary>
    /// 查找重复章节：书名相同、正文近乎相同（如同一章被错误地拼进前后两处）的副本从索引中去掉，
    /// 只保留位置正确的一份；被去重副本的整段正文作为边界截断，不归入前后章节。
    /// 另外处理两类结构性噪声：
    /// ① 装饰标题后紧跟一行重复的纯标题（如「===第一百七十章（求票）===」+「第一百七十章」）——丢掉前一个标题，章节从重复标题行开始；
    /// ② 连续编号中间插入的外来章节（如站点推广的另一本书章节）——整段移除。
    /// </summary>
    private static void MarkDuplicateChapters(List<ScanItem> items, string filePath, Encoding encoding,
        long fileLength, List<ScanItem> dropped, CancellationToken ct)
    {
        var chapters = new List<ScanItem>();
        var ends = new List<long>();
        var volumeOffsets = new List<long>();
        for (int m = 0; m < items.Count; m++)
        {
            if (items[m].IsVolume)
            {
                volumeOffsets.Add(items[m].ByteOffset);
                continue;
            }
            chapters.Add(items[m]);
            long end = m + 1 < items.Count ? items[m + 1].ByteOffset : fileLength;
            ends.Add(end);
        }
        if (chapters.Count < 2) return;

        var titles = new string[chapters.Count];
        for (int i = 0; i < chapters.Count; i++) titles[i] = NormalizeForCompare(chapters[i].Title);

        var bodies = new string?[chapters.Count];
        FileStream? fs = null;
        try
        {
            string Body(int i)
            {
                if (bodies[i] is not null) return bodies[i]!;
                long len = ends[i] - chapters[i].ByteOffset;
                if (len <= 0) return bodies[i] = string.Empty;
                fs ??= new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
                fs.Seek(chapters[i].ByteOffset, SeekOrigin.Begin);
                int toRead = (int)Math.Min(len, DuplicateMaxCompareBytes);
                var buf = new byte[toRead];
                int read = 0;
                while (read < toRead)
                {
                    int n = fs.Read(buf, read, toRead - read);
                    if (n <= 0) break;
                    read += n;
                }
                return bodies[i] = NormalizeForCompare(encoding.GetString(buf, 0, read));
            }

            // ① 装饰标题后紧跟一行重复标题：前一个标题下几乎没有正文时，丢掉前一个标题（连同其装饰行），
            //    章节从重复标题行开始，正文里不再夹带重复标题
            for (int i = 0; i + 1 < chapters.Count; i++)
            {
                if (chapters[i].Dropped) continue;
                int j = i + 1;
                while (j < chapters.Count && chapters[j].Dropped) j++;
                if (j >= chapters.Count) break;
                if (!IsInlineRepeatedHeading(chapters[i], chapters[j], titles[i], Body(i))) continue;
                chapters[i].Dropped = true;
                dropped.Add(chapters[i]);
            }

            // ② 同名同文重复副本
            for (int i = 0; i < chapters.Count; i++)
            {
                if (chapters[i].Dropped) continue;
                for (int j = i + 1; j < chapters.Count && j - i <= DuplicateChapterWindow; j++)
                {
                    if (chapters[j].Dropped) continue;
                    if (!string.Equals(titles[i], titles[j], StringComparison.Ordinal)) continue;
                    ct.ThrowIfCancellationRequested();
                    string a = Body(i);
                    string b = Body(j);
                    if (a.Length < DuplicateMinBodyChars || b.Length < DuplicateMinBodyChars) continue;
                    if (!BodiesLookDuplicated(a, b)) continue;

                    int drop = ChooseDuplicateToDrop(chapters, i, j);
                    chapters[drop].Dropped = true;
                    dropped.Add(chapters[drop]);
                    if (drop == i) break;
                }
            }

            // ③ 连续编号中间插入的外来章节（推广/广告章节）：前后两章同单位且编号连续（p → p+1），
            //    中间的章节却是同单位的「第一章」，且中间没有卷头，整段不属于本书
            for (int i = 1; i + 1 < chapters.Count; i++)
            {
                if (chapters[i].Dropped) continue;
                var cur = chapters[i];
                if (cur.Number != 1 || cur.Unit is null) continue;
                ScanItem? prev = null, next = null;
                for (int k = i - 1; k >= 0; k--)
                    if (!chapters[k].Dropped) { prev = chapters[k]; break; }
                for (int k = i + 1; k < chapters.Count; k++)
                    if (!chapters[k].Dropped) { next = chapters[k]; break; }
                if (prev is null || next is null) continue;
                if (prev.Unit != cur.Unit || next.Unit != cur.Unit) continue;
                if (prev.Number is not { } pn || pn < 2 || next.Number != pn + 1) continue;
                if (volumeOffsets.Any(v => v > prev.ByteOffset && v < next.ByteOffset)) continue;
                cur.Dropped = true;
                dropped.Add(cur);
            }
        }
        finally
        {
            fs?.Dispose();
        }
    }

    /// <summary>
    /// 两个相邻标题是否是「装饰标题 + 紧随其后的重复纯标题」：单位与编号相同、标题归一化后互为前缀，
    /// 且前一个标题下（去掉标题自身）几乎没有正文。
    /// </summary>
    private static bool IsInlineRepeatedHeading(ScanItem a, ScanItem b, string normalizedTitleA, string normalizedBodyA)
    {
        if (a.Unit is null || a.Unit != b.Unit) return false;
        if (a.Number is null || a.Number != b.Number) return false;
        if (normalizedBodyA.Length - normalizedTitleA.Length > InlineRepeatMaxBodyChars) return false;
        string tb = NormalizeForCompare(b.Title);
        if (normalizedTitleA.Length == 0 || tb.Length == 0) return false;
        return normalizedTitleA.StartsWith(tb, StringComparison.Ordinal)
               || tb.StartsWith(normalizedTitleA, StringComparison.Ordinal);
    }

    private static string NormalizeForCompare(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    /// <summary>两份正文是否近乎相同：长度相近且去标点空白后的字符二元组 Dice 相似度达到阈值。</summary>
    private static bool BodiesLookDuplicated(string a, string b)
    {
        if (a.Length < 2 || b.Length < 2) return false;
        if (a.Length * 10 < b.Length * 7 || b.Length * 10 < a.Length * 7) return false;

        var ga = new HashSet<int>();
        for (int i = 0; i + 1 < a.Length; i++) ga.Add((a[i] << 16) | a[i + 1]);
        var gb = new HashSet<int>();
        for (int i = 0; i + 1 < b.Length; i++) gb.Add((b[i] << 16) | b[i + 1]);
        if (ga.Count == 0 || gb.Count == 0) return false;

        int common = 0;
        foreach (int g in ga)
            if (gb.Contains(g)) common++;
        double dice = 2.0 * common / (ga.Count + gb.Count);
        return dice >= DuplicateBodySimilarity;
    }

    /// <summary>
    /// 两份重复章节中留哪一份：优先丢弃「删掉它后，它前后的章节编号正好连续」的那一份。
    /// 例如第227章 → 重复的第一章 → 第228章 → 真正第一章 → 第二章：前者删掉后 227→228 连续，是插错位置的副本；
    /// 后者删掉后 228→第二章 不连续，保留。两份都满足或都不满足时保留先出现的一份。
    /// </summary>
    private static int ChooseDuplicateToDrop(List<ScanItem> chapters, int i, int j)
    {
        if (NeighborsAreConsecutive(chapters, i)) return i;
        if (NeighborsAreConsecutive(chapters, j)) return j;
        return j;
    }

    private static bool NeighborsAreConsecutive(List<ScanItem> chapters, int index)
    {
        ScanItem? prev = null, next = null;
        for (int k = index - 1; k >= 0; k--)
            if (!chapters[k].Dropped) { prev = chapters[k]; break; }
        for (int k = index + 1; k < chapters.Count; k++)
            if (!chapters[k].Dropped) { next = chapters[k]; break; }
        if (prev?.Number is not { } pn || next?.Number is not { } nn) return false;
        if (prev.Unit is null || prev.Unit != next.Unit) return false;
        return nn == pn + 1;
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
