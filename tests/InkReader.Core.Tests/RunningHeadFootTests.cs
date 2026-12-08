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
        Assert.Equal("none", RunningHeadFoot.ToId(RunningHeadMode.Hidden));

        Assert.Equal("full", RunningHeadFoot.ToId(RunningFootMode.PageAndProgress));
        Assert.Equal("page", RunningHeadFoot.ToId(RunningFootMode.PageOnly));
        Assert.Equal("progress", RunningHeadFoot.ToId(RunningFootMode.ProgressOnly));
        Assert.Equal("none", RunningHeadFoot.ToId(RunningFootMode.Hidden));

        Assert.True(RunningHeadFoot.TryParseHead("BookChapter", out var h));
        Assert.Equal(RunningHeadMode.BookAndChapter, h);
        Assert.True(RunningHeadFoot.TryParseFoot("PROGRESS", out var f));
        Assert.Equal(RunningFootMode.ProgressOnly, f);

        Assert.False(RunningHeadFoot.TryParseHead("unknown", out _));
        Assert.False(RunningHeadFoot.TryParseFoot("unknown", out _));
    }
}
