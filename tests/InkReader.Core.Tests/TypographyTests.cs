using InkReader.Core.Settings;
using Xunit;

namespace InkReader.Core.Tests;

/// <summary>排版自定义面板模型（规范 v2.2 §4.3）：默认快照、持久化往返、逐项回退与夹取。</summary>
public class TypographyTests
{
    [Fact]
    public void NewInstance_IsDefaultSnapshot()
    {
        var t = new Typography();

        Assert.Equal(HeadAlign.Left, t.HeadAlign);
        Assert.Equal(FootAlign.Split, t.FootAlign);
        Assert.Equal(58, t.HeadMt);
        Assert.Equal(12, t.HeadMb);
        Assert.Equal(12, t.FootMt);
        Assert.Equal(86, t.FootMb);
        Assert.True(t.Divider);
        Assert.Equal(202, t.HfMl);
        Assert.Equal(202, t.HfMr);
        Assert.Equal(10, t.BodyMt);
        Assert.Equal(10, t.BodyMb);
        Assert.Equal(202, t.BodyMl);
        Assert.Equal(202, t.BodyMr);
        Assert.Equal(0, t.LetterSpacing);
        Assert.Equal(0.55, t.ParaSpacing);
        Assert.Equal(400, t.FontWeight);
    }

    [Fact]
    public void ToStorage_CoversEveryKey()
    {
        var rows = new Typography().ToStorage();

        Assert.Equal(Typography.StorageKeys.Length, rows.Count);
        foreach (string key in Typography.StorageKeys)
            Assert.True(rows.ContainsKey(key), $"missing key {key}");
    }

    [Fact]
    public void Storage_RoundTrips()
    {
        var t = new Typography
        {
            HeadAlign = HeadAlign.Center,
            FootAlign = FootAlign.Right,
            HeadMt = 6,
            HeadMb = 14,
            FootMt = 4,
            FootMb = 8,
            Divider = false,
            HfMl = 12,
            HfMr = 20,
            BodyMt = 18,
            BodyMb = 24,
            BodyMl = 40,
            BodyMr = 36,
            LetterSpacing = 0.12,
            ParaSpacing = 0.9,
            FontWeight = 600,
        };

        var restored = Typography.FromStorage(
            t.ToStorage().Select(kv => new KeyValuePair<string, string?>(kv.Key, kv.Value)));

        Assert.Equal(t.HeadAlign, restored.HeadAlign);
        Assert.Equal(t.FootAlign, restored.FootAlign);
        Assert.Equal(t.HeadMt, restored.HeadMt);
        Assert.Equal(t.HeadMb, restored.HeadMb);
        Assert.Equal(t.FootMt, restored.FootMt);
        Assert.Equal(t.FootMb, restored.FootMb);
        Assert.Equal(t.Divider, restored.Divider);
        Assert.Equal(t.HfMl, restored.HfMl);
        Assert.Equal(t.HfMr, restored.HfMr);
        Assert.Equal(t.BodyMt, restored.BodyMt);
        Assert.Equal(t.BodyMb, restored.BodyMb);
        Assert.Equal(t.BodyMl, restored.BodyMl);
        Assert.Equal(t.BodyMr, restored.BodyMr);
        Assert.Equal(t.LetterSpacing, restored.LetterSpacing);
        Assert.Equal(t.ParaSpacing, restored.ParaSpacing);
        Assert.Equal(t.FontWeight, restored.FontWeight);
    }

    [Fact]
    public void FromStorage_EmptyInput_IsDefault()
    {
        var t = Typography.FromStorage([]);
        var defaults = new Typography();
        foreach (string key in Typography.StorageKeys)
            Assert.Equal(defaults.ToStorage()[key], t.ToStorage()[key]);
    }

    [Fact]
    public void FromStorage_MissingOrUnknownKeys_AreIgnoredPerItem()
    {
        var t = Typography.FromStorage(
        [
            new(Typography.KeyHeadAlign, "center"),
            new("page.bogus", "999"),
            new(Typography.KeyBodyMl, null),           // null 值直接跳过
            new(Typography.KeyFootAlign, "sideways"),   // 未知 id → 该项默认
        ]);

        Assert.Equal(HeadAlign.Center, t.HeadAlign);
        Assert.Equal(FootAlign.Split, t.FootAlign);
        Assert.Equal(202, t.BodyMl);
    }

    [Theory]
    [InlineData("-5", 0)]        // 负数 → 夹到 0
    [InlineData("6", 6)]
    [InlineData("999", 160)]     // 超上限 → 夹到上限
    public void FromStorage_OutOfRange_IsClamped(string stored, double expected)
    {
        var t = Typography.FromStorage([new(Typography.KeyHeadMt, stored)]);
        Assert.Equal(expected, t.HeadMt);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("NaN")]
    public void FromStorage_GarbageNumber_FallsBackToItemDefault(string stored)
    {
        // 页眉上边距默认 58、页眉下边距默认 12、正文上下边距默认 10：非法值必须回各自默认而非 0
        var top = Typography.FromStorage([new(Typography.KeyHeadMt, stored)]);
        var bottom = Typography.FromStorage([new(Typography.KeyHeadMb, stored)]);
        var bodyTop = Typography.FromStorage([new(Typography.KeyBodyMt, stored)]);
        var bodyBottom = Typography.FromStorage([new(Typography.KeyBodyMb, stored)]);
        var para = Typography.FromStorage([new(Typography.KeyParaSpacing, stored)]);

        Assert.Equal(58, top.HeadMt);
        Assert.Equal(12, bottom.HeadMb);
        Assert.Equal(10, bodyTop.BodyMt);
        Assert.Equal(10, bodyBottom.BodyMb);
        Assert.Equal(0.55, para.ParaSpacing);
    }

    [Theory]
    [InlineData("0", 300)]      // 最近档位
    [InlineData("320", 300)]
    [InlineData("460", 500)]
    [InlineData("900", 600)]    // 夹到最高档
    [InlineData("-1", 400)]     // 非法 → 常规
    [InlineData("bold", 400)]
    [InlineData(null, 400)]
    public void SnapWeight_NearestTierOrFallback(string? stored, int expected)
    {
        Assert.Equal(expected, Typography.SnapWeight(stored));
    }

    [Theory]
    [InlineData("left", HeadAlign.Left)]
    [InlineData("CENTER", HeadAlign.Center)]
    [InlineData("flex-end", HeadAlign.Right)]
    public void ParseHeadAlign_AcceptsIdsAndCssAliases(string id, HeadAlign expected)
    {
        Assert.True(Typography.TryParseHeadAlign(id, out var a));
        Assert.Equal(expected, a);
    }

    [Theory]
    [InlineData("split", FootAlign.Split)]
    [InlineData("space-between", FootAlign.Split)]
    [InlineData("center", FootAlign.Center)]
    [InlineData("flex-end", FootAlign.Right)]
    public void ParseFootAlign_AcceptsIdsAndCssAliases(string id, FootAlign expected)
    {
        Assert.True(Typography.TryParseFootAlign(id, out var a));
        Assert.Equal(expected, a);
    }

    [Fact]
    public void AlignIds_AreStable()
    {
        Assert.Equal("left", Typography.ToId(HeadAlign.Left));
        Assert.Equal("split", Typography.ToId(FootAlign.Split));
        Assert.Equal("right", Typography.ToId(FootAlign.Right));
        Assert.False(Typography.TryParseHeadAlign("sideways", out _));
        Assert.False(Typography.TryParseFootAlign("sideways", out _));
    }
}
