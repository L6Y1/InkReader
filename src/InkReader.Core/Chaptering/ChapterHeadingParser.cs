using System.Text.RegularExpressions;

namespace InkReader.Core.Chaptering;

/// <summary>章节标题行解析：识别是否为标题、是否卷 / 部分组头、单位与编号。</summary>
public static class ChapterHeadingParser
{
    private static readonly HashSet<char> FirstChars =
    [
        '第', 'C', 'c',
        '序', '楔', '引', '尾', '后', '番', '请', '完', '上', '终', '前', '外', '附',
    ];

    public static bool TryParse(string line, out ChapterHeadingInfo info)
    {
        info = default;
        string text = line.Trim();
        if (text.Length == 0 || !FirstChars.Contains(text[0])) return false;

        try
        {
            var m = ChapterRegexes.Numbered.Match(text);
            if (m.Success)
            {
                var unitGroup = m.Groups["unit"];
                ChapterUnit unit = UnitOf(unitGroup.Value[0]);
                string tail = text[(unitGroup.Index + 1)..];

                // 正文里的完整句子（以句号收尾且较长、含逗号等）不是标题，
                // 如「第三卷内容至此，也修炼完成。」「第一部以男性视角……的作品。」
                if (LooksLikeSentence(tail)) return false;

                int? number = ChapterNumerals.TryParse(m.Groups["num"].Value, out int n) ? n : null;
                if (unit is ChapterUnit.Juan or ChapterUnit.Bu)
                {
                    // 同行先卷后章：卷前缀之后出现章节标记时，这一行是带卷前缀的章节标题
                    // （如「第五卷名震一方第六百四十八章至木灵婴」「第十卷魔界之战一千八百零五章一抓,一拳,一掌」）
                    var em = ChapterRegexes.EmbeddedChapter.Match(text, unitGroup.Index + 1);
                    if (em.Success)
                    {
                        string volTitle = text[..em.Index].Trim();
                        string rawChapter = text[em.Index..].Trim();
                        if (volTitle.Length > 0 && rawChapter.Length > 0)
                        {
                            ChapterUnit chUnit = UnitOf(em.Groups["unit"].Value[0]);
                            int? chNumber = ChapterNumerals.TryParse(em.Groups["num"].Value, out int cn) ? cn : null;
                            // 章号与章名统一用一个半角空格分隔（如「第六百四十八章 至木灵婴」）
                            string chTitle = JoinChapterTitle(text, em.Index, em.Groups["unit"].Index + 1);
                            info = new ChapterHeadingInfo(false, chUnit, chNumber, chTitle,
                                volTitle, unit, number);
                            return true;
                        }
                    }

                    info = new ChapterHeadingInfo(true, unit, number, text);
                    return true;
                }

                string title = JoinChapterTitle(text, 0, unitGroup.Index + 1);
                info = new ChapterHeadingInfo(false, unit, number, title);
                return true;
            }

            m = ChapterRegexes.EnglishChapter.Match(text);
            if (m.Success)
            {
                int? number = int.TryParse(m.Groups["num"].Value, out int n) ? n : null;
                var numGroup = m.Groups["num"];
                string title = JoinChapterTitle(text, 0, numGroup.Index + numGroup.Length);
                info = new ChapterHeadingInfo(false, null, number, title);
                return true;
            }

            if (ChapterRegexes.Special.IsMatch(text))
            {
                info = new ChapterHeadingInfo(false, null, null, text);
                return true;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }

        return false;
    }

    /// <summary>
    /// 章号标记（如「第六百四十八章」）与章名之间统一一个半角空格：
    /// 无空格时补一个，已有空白（半角 / 全角 / 多个）收成一个；没有章名时只保留章号标记。
    /// </summary>
    private static string JoinChapterTitle(string text, int markerStart, int markerEnd)
    {
        string marker = text[markerStart..markerEnd];
        string tail = text[markerEnd..].Trim();
        return tail.Length == 0 ? marker : $"{marker} {tail}";
    }

    /// <summary>标题尾部像是正文句子：含句号且尾部较长（或带句内标点）。短标题保留原文（如「神念附灵。」）。</summary>
    private static bool LooksLikeSentence(string tail)
    {
        if (tail.IndexOf('。') < 0) return false;
        string t = tail.TrimEnd();
        if (t.Length > 8) return true;
        return t.Contains('，') || t.Contains('；') || t.Contains('：');
    }

    private static ChapterUnit UnitOf(char unit) => unit switch
    {
        '章' => ChapterUnit.Zhang,
        '回' => ChapterUnit.Hui,
        '节' => ChapterUnit.Jie,
        '话' => ChapterUnit.Hua,
        '篇' => ChapterUnit.Pian,
        '集' => ChapterUnit.Ji,
        '卷' => ChapterUnit.Juan,
        '部' => ChapterUnit.Bu,
        _ => ChapterUnit.Zhang,
    };
}
