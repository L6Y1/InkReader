using System.Text.Json;
using System.Text.Json.Serialization;
using InkReader.Core.Chaptering;

namespace InkReader.Data.Serialization;

/// <summary>
/// 章节索引 ↔ JSON 序列化（chapter_index_cache.chapters_json 使用）。
/// 结构或识别规则变化时递增 <see cref="CurrentVersion"/>；版本不匹配的旧缓存按未命中处理并重建。
/// </summary>
public static class ChapterIndexSerializer
{
    /// <summary>当前索引缓存格式版本（v2 起包含卷分组、单位与编号；v3 为同行卷前缀与重复卷头归并规则；v4 为章节标题章号与章名统一空格；v5 排除标题 / 卷头叙述句；v6 重复章节去重；v7 装饰符标题与内嵌重复标题、外来插入章节清理；v8 目录规则指纹与逐规则命中数）。</summary>
    public const int CurrentVersion = 8;

    private static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public sealed class ChapterIndexDto
    {
        public int Version { get; set; }
        public long TotalChars { get; set; }
        public long FileLength { get; set; }
        public bool IsVirtual { get; set; }
        public string RulesFingerprint { get; set; } = string.Empty;
        public Dictionary<string, int> RuleHits { get; set; } = [];
        public List<ChapterGroupDto> Groups { get; set; } = [];
        public List<ChapterDto> Chapters { get; set; } = [];
    }

    public sealed class ChapterGroupDto
    {
        public int Index { get; set; }
        public string Title { get; set; } = string.Empty;
        public bool IsImplicit { get; set; }
        public int StartChapter { get; set; }
        public int ChapterCount { get; set; }
    }

    public sealed class ChapterDto
    {
        public int Index { get; set; }
        public string Title { get; set; } = string.Empty;
        public long ByteOffset { get; set; }
        public long ByteLength { get; set; }
        public long CharOffset { get; set; }
        public long CharLength { get; set; }
        public bool IsVirtual { get; set; }
        public int GroupIndex { get; set; } = -1;
        public int? Unit { get; set; }
        public int? Number { get; set; }
    }

    public static string Serialize(ChapterIndex index)
    {
        var dto = new ChapterIndexDto
        {
            Version = CurrentVersion,
            TotalChars = index.TotalChars,
            FileLength = index.FileLength,
            IsVirtual = index.IsVirtual,
            RulesFingerprint = index.RulesFingerprint,
            RuleHits = new Dictionary<string, int>(index.RuleHits, StringComparer.Ordinal),
            Groups = [.. index.Groups.Select(g => new ChapterGroupDto
            {
                Index = g.Index,
                Title = g.Title,
                IsImplicit = g.IsImplicit,
                StartChapter = g.StartChapter,
                ChapterCount = g.ChapterCount,
            })],
            Chapters = [.. index.Chapters.Select(c => new ChapterDto
            {
                Index = c.Index,
                Title = c.Title,
                ByteOffset = c.ByteOffset,
                ByteLength = c.ByteLength,
                CharOffset = c.CharOffset,
                CharLength = c.CharLength,
                IsVirtual = c.IsVirtual,
                GroupIndex = c.GroupIndex,
                Unit = c.Unit is { } unit ? (int)unit : null,
                Number = c.Number,
            })],
        };
        return JsonSerializer.Serialize(dto, Options);
    }

    /// <summary>反序列化缓存内容；格式非法或版本不是当前版本时返回 false（调用方按缓存未命中重建）。</summary>
    public static bool TryDeserialize(string json, out ChapterIndex? index)
    {
        index = null;
        ChapterIndexDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<ChapterIndexDto>(json, Options);
        }
        catch (JsonException)
        {
            return false;
        }
        if (dto is null || dto.Version != CurrentVersion) return false;

        var groups = dto.Groups.Select(g => new ChapterGroup
        {
            Index = g.Index,
            Title = g.Title,
            IsImplicit = g.IsImplicit,
            StartChapter = g.StartChapter,
            ChapterCount = g.ChapterCount,
        }).ToList();
        var chapters = dto.Chapters.Select(c => ChapterEntry.Create(
            c.Index, c.Title, c.ByteOffset, c.ByteLength, c.CharOffset, c.CharLength, c.IsVirtual,
            c.GroupIndex, c.Unit is { } u && Enum.IsDefined(typeof(ChapterUnit), u) ? (ChapterUnit)u : null,
            c.Number)).ToList();
        index = ChapterIndex.Reconstruct(chapters, groups, dto.TotalChars, dto.FileLength, dto.IsVirtual,
            dto.RulesFingerprint ?? string.Empty,
            dto.RuleHits is null
                ? null
                : new Dictionary<string, int>(dto.RuleHits, StringComparer.Ordinal));
        return true;
    }
}
