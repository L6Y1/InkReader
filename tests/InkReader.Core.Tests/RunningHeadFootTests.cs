using InkReader.Core.Settings;
using Xunit;

namespace InkReader.Core.Tests;

public class RunningHeadFootTests
{
    [Fact]
    public void Default_IsChapterHead_PageAndProgressFoot_Size11()
    {
        var s = RunningHeadFoot.Default;

        Assert.Equal(RunningHeadMode.Chapter, s.Head);
        Assert.Equal(RunningFootMode.PageAndProgress, s.Foot);
        Assert.Equal(11, s.FontSize);
        Assert.True(s.HeadVisible);
        Assert.True(s.FootVisible);
        Assert.True(s.FootShowsPage);
        Assert.True(s.FootShowsProgress);
    }

    [Fact]
    public void With_ReplacesOneField_AndKeepsOriginalUntouched()
    {
        var s = RunningHeadFoot.Default;

        var head = s.WithHead(RunningHeadMode.BookAndChapter);
        var foot = s.WithFoot(RunningFootMode.ProgressOnly);
        var size = s.WithFontSize(12);

        Assert.Equal(RunningHeadMode.BookAndChapter, head.Head);
        Assert.Equal(RunningFootMode.PageAndProgress, head.Foot);   // 其它字段不变
        Assert.Equal(RunningHeadMode.Chapter, s.Head);              // 不可变

        Assert.Equal(RunningFootMode.ProgressOnly, foot.Foot);
        Assert.False(foot.FootShowsPage);
        Assert.True(foot.FootShowsProgress);

        Assert.Equal(12, size.FontSize);
        Assert.Equal(11, s.FontSize);
    }

    [Fact]
    public void Hidden_Modes_ReportInvisible()
    {
        var s = RunningHeadFoot.Default
            .WithHead(RunningHeadMode.Hidden)
            .WithFoot(RunningFootMode.Hidden);

        Assert.False(s.HeadVisible);
        Assert.False(s.FootVisible);
        Assert.False(s.FootShowsPage);
        Assert.False(s.FootShowsProgress);
    }

    [Fact]
    public void Storage_RoundTrips()
    {
        var s = RunningHeadFoot.Default
            .WithHead(RunningHeadMode.BookAndChapter)
            .WithFoot(RunningFootMode.PageOnly)
            .WithFontSize(10);

        var restored = RunningHeadFoot.FromStorage(
            RunningHeadFoot.ToId(s.Head),
            RunningHeadFoot.ToId(s.Foot),
            s.FontSize);

        Assert.Equal(s.Head, restored.Head);
        Assert.Equal(s.Foot, restored.Foot);
        Assert.Equal(s.FontSize, restored.FontSize);
    }

    [Fact]
    public void FromStorage_NullOrUnknown_FallsBackPerField()
    {
        var all = RunningHeadFoot.FromStorage(null, null, null);
        Assert.Equal(RunningHeadMode.Chapter, all.Head);
        Assert.Equal(RunningFootMode.PageAndProgress, all.Foot);
        Assert.Equal(11, all.FontSize);

        // 未知 id 逐项回退，不互相牵连
        var partial = RunningHeadFoot.FromStorage("bogus", "page", null);
        Assert.Equal(RunningHeadMode.Chapter, partial.Head);
        Assert.Equal(RunningFootMode.PageOnly, partial.Foot);
        Assert.Equal(11, partial.FontSize);
    }

    [Theory]
    [InlineData(0, 10)]        // 低于下限 → 夹到 10
    [InlineData(9.4, 10)]
    [InlineData(11, 11)]
    [InlineData(11.4, 11)]     // 吸附到整数档
    [InlineData(11.5, 12)]
    [InlineData(12.4, 12)]
    [InlineData(99, 12)]       // 高于上限 → 夹到 12
    public void FontSize_IsClampedAndSnapped(double stored, double expected)
    {
        Assert.Equal(expected, RunningHeadFoot.FromStorage(null, null, stored).FontSize);
    }

    [Fact]
    public void FontSize_NonFinite_FallsBackToDefault()
    {
        Assert.Equal(11, RunningHeadFoot.FromStorage(null, null, double.NaN).FontSize);
        Assert.Equal(11, RunningHeadFoot.FromStorage(null, null, double.PositiveInfinity).FontSize);
        Assert.Equal(11, RunningHeadFoot.SnapFontSize(double.NaN));
    }

    [Fact]
    public void Ids_AreStableStrings_AndCaseInsensitive()
    {
        Assert.Equal("chapter", RunningHeadFoot.ToId(RunningHeadMode.Chapter));
        Assert.Equal("bookchapter", RunningHeadFoot.ToId(RunningHeadMode.BookAndChapter));
        Assert.Equal("custom", RunningHeadFoot.ToId(RunningHeadMode.Custom));
        Assert.Equal("none", RunningHeadFoot.ToId(RunningHeadMode.Hidden));

        Assert.Equal("full", RunningHeadFoot.ToId(RunningFootMode.PageAndProgress));
        Assert.Equal("page", RunningHeadFoot.ToId(RunningFootMode.PageOnly));
        Assert.Equal("progress", RunningHeadFoot.ToId(RunningFootMode.ProgressOnly));
        Assert.Equal("custom", RunningHeadFoot.ToId(RunningFootMode.Custom));
        Assert.Equal("none", RunningHeadFoot.ToId(RunningFootMode.Hidden));

        Assert.True(RunningHeadFoot.TryParseHead("BookChapter", out var h));
        Assert.Equal(RunningHeadMode.BookAndChapter, h);
        Assert.True(RunningHeadFoot.TryParseFoot("PROGRESS", out var f));
        Assert.Equal(RunningFootMode.ProgressOnly, f);
        Assert.True(RunningHeadFoot.TryParseHead("template", out var hc));
        Assert.Equal(RunningHeadMode.Custom, hc);
        Assert.True(RunningHeadFoot.TryParseFoot("template", out var fc));
        Assert.Equal(RunningFootMode.Custom, fc);

        Assert.False(RunningHeadFoot.TryParseHead("unknown", out _));
        Assert.False(RunningHeadFoot.TryParseFoot("unknown", out _));
    }

    [Fact]
    public void CustomMode_KeepsTemplateThroughStorage()
    {
        var s = RunningHeadFoot.Default
            .WithHead(RunningHeadMode.Custom)
            .WithFoot(RunningFootMode.Custom)
            .WithHeadCustom("{书名} / {章节}")
            .WithFootCustom("p{本章页码}");

        Assert.True(s.HeadVisible);
        Assert.True(s.FootVisible);
        Assert.False(s.FootShowsPage);      // 自定义模式由模板自带占位符，不再走内置分段
        Assert.False(s.FootShowsProgress);

        var restored = RunningHeadFoot.FromStorage(
            RunningHeadFoot.ToId(s.Head), RunningHeadFoot.ToId(s.Foot), s.FontSize,
            s.HeadCustom, s.FootCustom);

        Assert.Equal(RunningHeadMode.Custom, restored.Head);
        Assert.Equal(RunningFootMode.Custom, restored.Foot);
        Assert.Equal("{书名} / {章节}", restored.HeadCustom);
        Assert.Equal("p{本章页码}", restored.FootCustom);
    }

    [Fact]
    public void CustomTemplate_BlankOrNull_FallsBackToDefault()
    {
        Assert.Equal(RunningHeadFoot.DefaultHeadCustom, RunningHeadFoot.NormalizeCustom(null));
        Assert.Equal(RunningHeadFoot.DefaultHeadCustom, RunningHeadFoot.NormalizeCustom("   "));
        Assert.Equal("{章节}", RunningHeadFoot.NormalizeCustom("  {章节} "));

        var restored = RunningHeadFoot.FromStorage("custom", "custom", 11, "  ", null);
        Assert.Equal(RunningHeadFoot.DefaultHeadCustom, restored.HeadCustom);
        Assert.Equal(RunningHeadFoot.DefaultFootCustom, restored.FootCustom);
    }

    [Fact]
    public void FillPlaceholders_ReplacesAllKnownTokens()
    {
        string filled = RunningHeadFoot.FillPlaceholders(
            "{书名} · {章节} 第{本章页码}/{本章页数}页 {进度}",
            "墨阅", "第一章", 3, 42, "18%");

        Assert.Equal("墨阅 · 第一章 第3/42页 18%", filled);
    }

    [Fact]
    public void FillPlaceholders_AcceptsEnglishTokens_CaseInsensitive()
    {
        string filled = RunningHeadFoot.FillPlaceholders(
            "{Book} {CHAPTER} {Page}/{Total} {Progress}",
            "墨阅", "第一章", 3, 42, "18%");

        Assert.Equal("墨阅 第一章 3/42 18%", filled);
    }

    [Fact]
    public void FillPlaceholders_LeavesUnknownTokensUntouched()
    {
        Assert.Equal("{未知} 第一章",
            RunningHeadFoot.FillPlaceholders("{未知} {章节}", "墨阅", "第一章", 1, 1, "0%"));
        Assert.Equal(string.Empty, RunningHeadFoot.FillPlaceholders("", "墨阅", "第一章", 1, 1, "0%"));
    }
}
