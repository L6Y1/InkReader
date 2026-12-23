using System.Text;
using InkReader.Core.Replacement;

namespace InkReader.App.ViewModels;

/// <summary>
/// 一章用于朗读的可见正文与其到原文的映射。
/// 被规则删除的片段本就不在净化文本里；折叠态作者话整段剔除（折叠条文案不读），
/// 展开态作者话照常保留。朗读脚本按 <see cref="Text"/> 计算偏移，
/// 再由 <see cref="RawStartAt"/> / <see cref="RawEndAt"/> 映射回章内原文坐标，
/// 跟随翻页与「从这里开始听」都继续使用原文坐标。
/// </summary>
internal sealed class SpokenChapterText
{
    private readonly record struct Segment(int SpokenStart, int CleanStart, int Length);

    private readonly TextMap _map;
    private readonly Segment[] _segments;

    private SpokenChapterText(TextMap map, string text, Segment[] segments)
    {
        _map = map;
        Text = text;
        _segments = segments;
    }

    /// <summary>朗读文本（净化文本去掉折叠态作者话）。</summary>
    public string Text { get; }

    /// <summary>
    /// 按当前作者话展开状态整理朗读文本。<paramref name="isNoteExpanded"/> 为空或返回 false 的作者话按折叠处理。
    /// </summary>
    public static SpokenChapterText Create(CleanedChapter chapter, Func<int, bool>? isNoteExpanded = null)
    {
        string clean = chapter.Text;
        if (chapter.Notes.Count == 0)
        {
            Segment[] single = clean.Length > 0 ? [new Segment(0, 0, clean.Length)] : [];
            return new SpokenChapterText(chapter.Map, clean, single);
        }

        var segments = new List<Segment>(chapter.Notes.Count + 1);
        var text = new StringBuilder(clean.Length);
        int cursor = 0;

        void Keep(int from, int to)
        {
            if (to <= from) return;
            segments.Add(new Segment(text.Length, from, to - from));
            text.Append(clean, from, to - from);
        }

        foreach (var note in chapter.Notes)
        {
            if (isNoteExpanded is not null && isNoteExpanded(note.Index)) continue;
            int start = Math.Clamp(note.Start, cursor, clean.Length);
            int end = Math.Clamp(note.End, start, clean.Length);
            Keep(cursor, start);
            cursor = end;
        }
        Keep(cursor, clean.Length);
        return new SpokenChapterText(chapter.Map, text.ToString(), segments.ToArray());
    }

    /// <summary>
    /// 朗读文本下标 → 章内原文偏移：取该下标所在可见段的起点；
    /// 下标落在折叠作者话之后（下一段的开头）时取下一段的起点，落在末尾时取最后一段的结尾。
    /// </summary>
    public int RawStartAt(int spokenIndex)
    {
        if (_segments.Length == 0) return _map.Raw.Length;
        int index = Math.Clamp(spokenIndex, 0, Text.Length);
        foreach (var segment in _segments)
        {
            if (index < segment.SpokenStart + segment.Length)
                return _map.ToRaw(segment.CleanStart + (index - segment.SpokenStart));
        }
        return EndOfLast();
    }

    /// <summary>
    /// 朗读文本结束下标 → 章内原文偏移：取该下标之前那个可见字符所在段的结尾，
    /// 不把紧随其后的折叠 / 删除区间并入。
    /// </summary>
    public int RawEndAt(int spokenIndex)
    {
        if (_segments.Length == 0) return _map.Raw.Length;
        int index = Math.Clamp(spokenIndex, 0, Text.Length);
        if (index == 0) return RawStartAt(0);
        foreach (var segment in _segments)
        {
            if (index <= segment.SpokenStart + segment.Length)
                return _map.ToRaw(segment.CleanStart + (index - segment.SpokenStart));
        }
        return EndOfLast();
    }

    private int EndOfLast()
    {
        var last = _segments[^1];
        return _map.ToRaw(last.CleanStart + last.Length);
    }
}
