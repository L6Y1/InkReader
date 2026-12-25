namespace InkReader.Data.Models;

/// <summary>自定义书架。</summary>
public sealed record ShelfRecord(
    long Id,
    string Name,
    DateTimeOffset CreatedAt);

/// <summary>某个书架视图下的一本书：JoinedAt 为该视图的加入时间（「全部书籍」取导入时间）。</summary>
public sealed record ShelfBookEntry(
    BookRecord Book,
    DateTimeOffset JoinedAt);
