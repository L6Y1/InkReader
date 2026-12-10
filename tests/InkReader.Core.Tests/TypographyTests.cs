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
        Assert.True(t.HeadDivider);
        Assert.True(t.FootDivider);
        Assert.Equal(100, t.HeadLen);
        Assert.Equal(100, t.FootLen);
        Assert.Equal(202, t.HeadMl);
        Assert.Equal(202, t.HeadMr);
        Assert.Equal(202, t.FootMl);
        Assert.Equal(202, t.FootMr);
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
            HeadDivider = false,
            HeadLen = 40,
            HeadMl = 12,
            HeadMr = 20,
            FootDivider = true,
            FootLen = 88,
            FootMl = 30,
            FootMr = 8,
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
        Assert.Equal(t.HeadDivider, restored.HeadDivider);
        Assert.Equal(t.HeadLen, restored.HeadLen);
        Assert.Equal(t.HeadMl, restored.HeadMl);
        Assert.Equal(t.HeadMr, restored.HeadMr);
        Assert.Equal(t.FootDivider, restored.FootDivider);
        Assert.Equal(t.FootLen, restored.FootLen);
        Assert.Equal(t.FootMl, restored.FootMl);
        Assert.Equal(t.FootMr, restored.FootMr);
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

    [Fact]
    public void FromStorage_LegacySharedDivider_FeedsBothBands()
    {
        // 旧版上下共用一套（divider / hfMl / hfMr）：迁移后两组取值必须与升级前一致
        var t = Typography.FromStorage(
        [
            new(Typography.LegacyKeyDivider, "0"),
            new(Typography.LegacyKeyHfMl, "120"),
            new(Typography.LegacyKeyHfMr, "80"),
        ]);

        Assert.False(t.HeadDivider);
        Assert.False(t.FootDivider);
        Assert.Equal(120, t.HeadMl);
        Assert.Equal(120, t.FootMl);
        Assert.Equal(80, t.HeadMr);
        Assert.Equal(80, t.FootMr);
        Assert.Equal(100, t.HeadLen);   // 旧模型没有长度概念 → 100% 等价于「窗口宽 − 左右边距」
        Assert.Equal(100, t.FootLen);
    }

    [Fact]
    public void FromStorage_NewKeyWinsOverLegacy()
    {
        // 新键一旦写过，旧键不得再覆盖它（页眉页脚各自独立后可以只改一侧）
        var t = Typography.FromStorage(
        [
            new(Typography.LegacyKeyHfMl, "120"),
            new(Typography.KeyHeadMl, "30"),
            new(Typography.KeyFootMl, "0"),
        ]);

        Assert.Equal(30, t.HeadMl);
        Assert.Equal(0, t.FootMl);
    }

    [Theory]
    [InlineData("-10", 0)]      // 负数 → 0
    [InlineData("55", 55)]
    [InlineData("180", 100)]    // 超 100% → 夹到 100
    public void FromStorage_DividerLength_IsClamped(string stored, double expected)
    {
        Assert.Equal(expected, Typography.FromStorage([new(Typography.KeyHeadLen, stored)]).HeadLen);
        Assert.Equal(expected, Typography.FromStorage([new(Typography.KeyFootLen, stored)]).FootLen);
    }

    [Theory]
    [InlineData(1000, 100, 202, 202, 596)]   // 100% 撞间距上限：W − 2 × 202
    [InlineData(1000, 50, 100, 100, 500)]    // 50% 先撞线：W × 50%
    [InlineData(1000, 100, 400, 100, 200)]   // 左右不等 → 取较大者（400）
    [InlineData(1000, 0, 0, 0, 0)]           // 0% → 无线
    [InlineData(300, 100, 202, 202, 0)]      // 窗口比两侧留白还窄 → 0，不能出负宽
    public void DividerLength_IsMinOfPercentAndGap(
        double windowWidth, double lenPercent, double leftGap, double rightGap, double expected)
    {
        Assert.Equal(expected, Typography.DividerLength(windowWidth, lenPercent, leftGap, rightGap));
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
