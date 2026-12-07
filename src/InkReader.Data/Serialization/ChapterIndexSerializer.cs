using System.Text.Json;
using System.Text.Json.Serialization;
using InkReader.Core.Chaptering;

namespace InkReader.Data.Serialization;

/// <summary>章节索引 ↔ JSON 序列化（chapter_index_cache.chapters_json 使用）。</summary>
public static class ChapterIndexSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public sealed class ChapterIndexDto
    {
        public long TotalChars { get; set; }
        public long FileLength { get; set; }
        public bool IsVirtual { get; set; }
        public List<ChapterDto> Chapters { get; set; } = [];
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
    }

    public static string Serialize(ChapterIndex index)
    {
        var dto = new ChapterIndexDto
        {
            TotalChars = index.TotalChars,
            FileLength = index.FileLength,
            IsVirtual = index.IsVirtual,
            Chapters = [.. index.Chapters.Select(c => new ChapterDto
            {
                Index = c.Index,
                Title = c.Title,
                ByteOffset = c.ByteOffset,
                ByteLength = c.ByteLength,
                CharOffset = c.CharOffset,
                CharLength = c.CharLength,
                IsVirtual = c.IsVirtual,
            })],
        };
        return JsonSerializer.Serialize(dto, Options);
    }

    public static ChapterIndex Deserialize(string json)
    {
        var dto = JsonSerializer.Deserialize<ChapterIndexDto>(json, Options)
            ?? throw new InvalidDataException("章节索引缓存内容为空或格式非法。");
        var chapters = dto.Chapters.Select(c => ChapterEntry.Create(
            c.Index, c.Title, c.ByteOffset, c.ByteLength, c.CharOffset, c.CharLength, c.IsVirtual));
        return ChapterIndex.Reconstruct(chapters.ToList(), dto.TotalChars, dto.FileLength, dto.IsVirtual);
    }
}
