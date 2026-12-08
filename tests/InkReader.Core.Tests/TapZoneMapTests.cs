using InkReader.Core.Settings;
using Xunit;

namespace InkReader.Core.Tests;

public class TapZoneMapTests
{
    [Fact]
    public void Default_LeftColumnPrev_RightColumnNext_CenterTogglesChrome()
    {
        var map = TapZoneMap.Default;

        for (int row = 0; row < TapZoneMap.Rows; row++)
        {
            Assert.Equal(TapAction.PrevPage, map.At(row, 0));
            Assert.Equal(TapAction.NextPage, map.At(row, 2));
        }

        Assert.Equal(TapAction.ToggleChrome, map.At(1, 1));
        Assert.Equal(TapAction.None, map.At(0, 1));
        Assert.Equal(TapAction.None, map.At(2, 1));
        Assert.Equal(TapZoneMap.CellCount, map.ToStorage().Length);
    }

    [Fact]
    public void With_ReplacesSingleCell_AndKeepsOriginalUntouched()
    {
        var map = TapZoneMap.Default;
        var changed = map.With(4, TapAction.AddBookmark);

        Assert.Equal(TapAction.AddBookmark, changed.At(1, 1));
        Assert.Equal(TapAction.ToggleChrome, map.At(1, 1));      // 不可变
        Assert.Equal(TapAction.PrevPage, changed.At(0, 0));
    }

    [Fact]
    public void Next_CyclesThroughAllActions_AndWraps()
    {
        var map = TapZoneMap.Default.With(0, TapAction.PrevPage);
        var seen = new List<TapAction>();

        for (int i = 0; i < 5; i++)
        {
            map = map.Next(0);
            seen.Add(map[0]);
        }

        Assert.Equal(
            [TapAction.NextPage, TapAction.ToggleChrome, TapAction.AddBookmark, TapAction.None, TapAction.PrevPage],
            seen);
    }

    [Fact]
    public void Storage_RoundTrips()
    {
        var map = TapZoneMap.Default
            .With(0, TapAction.AddBookmark)
            .With(8, TapAction.ToggleChrome)
            .With(4, TapAction.None);

        var restored = TapZoneMap.FromStorage(map.ToStorage());

        for (int i = 0; i < TapZoneMap.CellCount; i++)
            Assert.Equal(map[i], restored[i]);
    }

    [Fact]
    public void FromStorage_NullOrEmpty_FallsBackToDefault()
    {
        Assert.Equal(TapAction.PrevPage, TapZoneMap.FromStorage(null).At(0, 0));
        Assert.Equal(TapAction.ToggleChrome, TapZoneMap.FromStorage([]).At(1, 1));
        Assert.Equal(TapAction.NextPage, TapZoneMap.FromStorage([null, null]).At(0, 2));
    }

    [Fact]
    public void FromStorage_SkipsUnknownEntries_AndKeepsDefaultForThem()
    {
        var map = TapZoneMap.FromStorage(["bogus", "next", "nothing-here"]);

        Assert.Equal(TapAction.PrevPage, map.At(0, 0));   // 未知项保留默认
        Assert.Equal(TapAction.NextPage, map.At(0, 1));
        Assert.Equal(TapAction.NextPage, map.At(0, 2));   // 未知项保留默认
    }

    [Fact]
    public void FromStorage_IgnoresExtraEntries()
    {
        var raw = Enumerable.Repeat("bookmark", TapZoneMap.CellCount + 4).ToArray();
        var map = TapZoneMap.FromStorage(raw);

        Assert.All(Enumerable.Range(0, TapZoneMap.CellCount),
            i => Assert.Equal(TapAction.AddBookmark, map[i]));
    }

    [Fact]
    public void Ids_AreStableStrings()
    {
        Assert.Equal("prev", TapZoneMap.ToId(TapAction.PrevPage));
        Assert.Equal("next", TapZoneMap.ToId(TapAction.NextPage));
        Assert.Equal("chrome", TapZoneMap.ToId(TapAction.ToggleChrome));
        Assert.Equal("bookmark", TapZoneMap.ToId(TapAction.AddBookmark));
        Assert.Equal("none", TapZoneMap.ToId(TapAction.None));

        Assert.True(TapZoneMap.TryParseId("Chrome", out var a));   // 大小写不敏感
        Assert.Equal(TapAction.ToggleChrome, a);
        Assert.False(TapZoneMap.TryParseId("unknown", out _));
    }

    [Fact]
    public void Indexer_OutOfRange_ReturnsNone()
    {
        var map = TapZoneMap.Default;

        Assert.Equal(TapAction.None, map[-1]);
        Assert.Equal(TapAction.None, map[TapZoneMap.CellCount]);
        Assert.False(map.IsBound(1));
        Assert.True(map.IsBound(0));
    }
}
