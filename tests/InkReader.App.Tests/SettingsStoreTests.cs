using InkReader.App.Services;
using InkReader.Core.Settings;
using Xunit;

namespace InkReader.App.Tests;

/// <summary>设置的读入、一次性迁移和防抖保存。使用临时数据库。</summary>
public sealed class SettingsStoreTests : IDisposable
{
    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();
    private SettingsStore Store => _host.CreateStore();

    private Task<T?> ReadAsync<T>(string key) => _host.Library.GetSettingAsync<T>(key);

    [Fact]
    public async Task LoadAsync_FreshDatabase_ReturnsDefaultsAndWritesMigrationMarkers()
    {
        var values = await Store.LoadAsync();

        Assert.Null(values.Theme);
        Assert.Null(values.FontSize);
        Assert.Null(values.LineSpacing);
        Assert.Null(values.IndentChars);
        Assert.Null(values.FontFamily);
        Assert.Null(values.TtsRate);
        Assert.Null(values.TapZones);

        // 全新数据库没有旧数据可迁移：排版各项等于默认值，四个迁移标记都已写上
        var fresh = new Typography();
        Assert.Equal(fresh.BodyMt, values.Typo.BodyMt);
        Assert.Equal(fresh.BodyMb, values.Typo.BodyMb);
        Assert.Equal(fresh.BodyMl, values.Typo.BodyMl);
        Assert.Equal(fresh.BodyMr, values.Typo.BodyMr);
        Assert.Equal(fresh.HeadMt, values.Typo.HeadMt);
        Assert.Equal("1", await ReadAsync<string>(SettingsStore.KeyTypoMarginsMigrated));
        Assert.Equal("1", await ReadAsync<string>(SettingsStore.KeyTypoBodyMigrated));
        Assert.Equal("1", await ReadAsync<string>(SettingsStore.KeyTypoBodySideMigrated));
        Assert.Equal("1", await ReadAsync<string>(SettingsStore.KeyTypoDividerMigrated));
    }

    [Fact]
    public async Task LoadAsync_MigratesLegacyZeroBodyMargins_OnlyOnce()
    {
        // 旧版数据库：边距是 0，且没有任何迁移标记
        var legacy = new Typography { BodyMt = 0, BodyMb = 0, BodyMl = 0, BodyMr = 0 };
        await Store.SaveTypographyAsync(legacy);

        var first = await Store.LoadAsync();
        var fresh = new Typography();

        // 四个仍是旧默认 0 的项被换成新默认值
        Assert.Equal(fresh.BodyMt, first.Typo.BodyMt);
        Assert.Equal(fresh.BodyMb, first.Typo.BodyMb);
        Assert.Equal(fresh.BodyMl, first.Typo.BodyMl);
        Assert.Equal(fresh.BodyMr, first.Typo.BodyMr);

        // 迁移之后用户把正文上边距调成 33：再次读入不会被迁移改回去
        first.Typo.BodyMt = 33;
        await Store.SaveTypographyAsync(first.Typo);
        var second = await Store.LoadAsync();
        Assert.Equal(33, second.Typo.BodyMt);
    }

    [Fact]
    public async Task SaveAsync_RoundTripsTypedValues()
    {
        await Store.SaveAsync(SettingsStore.KeyTheme, "夜间");
        await Store.SaveAsync(SettingsStore.KeyFontSize, 21.5);
        await Store.SaveAsync(SettingsStore.KeyIndent, 0);
        await Store.SaveAsync(SettingsStore.KeyTtsRate, 3);
        await Store.SaveAsync(SettingsStore.KeyTapZones, new[] { "next", "prev", "menu", "none" });

        var values = await Store.LoadAsync();

        Assert.Equal("夜间", values.Theme);
        Assert.Equal(21.5, values.FontSize);
        Assert.Equal(0, values.IndentChars);
        Assert.Equal(3, values.TtsRate);
        Assert.Equal(new[] { "next", "prev", "menu", "none" }, values.TapZones);
    }

    [Fact]
    public async Task SaveAsync_UnsupportedType_Throws()
    {
        await Assert.ThrowsAsync<NotSupportedException>(
            () => Store.SaveAsync("reader.flag", true));
    }

    [Fact]
    public async Task SaveLater_WritesOnlyTheLatestValueOnFlush()
    {
        var store = Store;

        store.SaveLater(SettingsStore.KeyFontSize, 20.0);
        store.SaveLater(SettingsStore.KeyFontSize, 22.0);
        store.SaveLater(SettingsStore.KeyFontSize, 23.0);

        // 防抖期间还没有写库
        Assert.Equal(0, await ReadAsync<double>(SettingsStore.KeyFontSize));

        await store.FlushAsync();

        Assert.Equal(23.0, await ReadAsync<double>(SettingsStore.KeyFontSize));
        // 冲洗之后队列已清空：再次冲洗不会重复写入
        await store.FlushAsync();
        Assert.Equal(23.0, await ReadAsync<double>(SettingsStore.KeyFontSize));
    }

    [Fact]
    public async Task FlushAsync_WithNothingPending_DoesNotWrite()
    {
        await Store.FlushAsync();
        Assert.Equal(0, await ReadAsync<double>(SettingsStore.KeyFontSize));
    }

    [Theory]
    [InlineData(20, "20")]
    [InlineData(20.4, "20")]
    [InlineData(0, "0")]
    [InlineData(199, "199")]
    public void FormatWhole_DropsDecimals(double value, string expected)
    {
        Assert.Equal(expected, SettingsStore.FormatWhole(value));
    }

    [Theory]
    [InlineData(20, "20")]
    [InlineData(20.4, "20.4")]
    [InlineData(20.456, "20.46")]
    [InlineData(1.004, "1")]
    public void FormatDecimal_KeepsAtMostTwoDecimals(double value, string expected)
    {
        Assert.Equal(expected, SettingsStore.FormatDecimal(value));
    }

    public void Dispose() => _host.Dispose();
}
