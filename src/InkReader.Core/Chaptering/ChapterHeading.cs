namespace InkReader.Core.Chaptering;

/// <summary>章节结构单位：章 / 回 / 节 / 话 / 篇 / 集是章节条目，卷 / 部是分组单位。</summary>
public enum ChapterUnit
{
    Zhang,
    Hui,
    Jie,
    Hua,
    Pian,
    Ji,
    Juan,
    Bu,
}

/// <summary>
/// 标题行识别结果。
/// IsVolume 为 true 表示分组头（卷 / 部），Title 为整行文本，Unit / Number 是该卷的单位与编号；
/// IsVolume 为 false 表示章节条目，Title 是章节标题（同行带卷前缀时已去掉前缀），Unit / Number 是章节的单位与编号；
/// VolumeTitle 非空表示这一行同时带有卷前缀（如「第五卷名震一方第六百四十八章至木灵婴」），
/// 此时 VolumeTitle / VolumeUnit / VolumeNumber 描述前缀对应的卷。
/// </summary>
public readonly record struct ChapterHeadingInfo(
    bool IsVolume,
    ChapterUnit? Unit,
    int? Number,
    string Title,
    string? VolumeTitle = null,
    ChapterUnit? VolumeUnit = null,
    int? VolumeNumber = null);
