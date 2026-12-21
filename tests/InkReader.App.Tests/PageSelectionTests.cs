using System.Runtime.ExceptionServices;
using System.Windows;
using InkReader.App.Controls;
using InkReader.App.Text;
using InkReader.Core.Settings;

namespace InkReader.App.Tests;

/// <summary>
/// 正文选中（规范 v2.5 §3.10）：PageView 把指针位置换算成字符下标、给出选中文本，
/// 右键「从这里开始听」再靠这两个结果定位起点——所以这一层的换算必须和绘制同一套坐标。
/// </summary>
public sealed class PageSelectionTests
{
    /// <summary>WPF 控件要在 STA 线程上建：测试跑在 MTA，这里起一个单线程跑完再抛回结果。</summary>
    private static void OnSta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    /// <summary>两行、每行长度已知；段间距与字距取 0，行高 = 18 × 1.5 = 27。</summary>
    private static PageView CreatePage()
    {
        var page = new PageView
        {
            FontSize = 18,
            LineSpacing = 1.5,
            ParagraphIndentMode = ParagraphIndentMode.Source,
            ParagraphGapEms = 0,
            LetterSpacingEms = 0,
            PagePadding = new Thickness(0),
            MaxContentEms = 72,
            PageText = "零一二三四五六七八九",
            PageLines =
            [
                new VisualLine("零一二三四五", 0, 0, ParagraphEnd: true),
                new VisualLine("六七八九", 6, 0),
            ],
        };
        page.Measure(new Size(400, 300));
        page.Arrange(new Rect(0, 0, 400, 300));
        page.UpdateLayout();
        return page;
    }

    [Fact]
    public void 点击位置换算成字符下标()
    {
        OnSta(() =>
        {
            var page = CreatePage();
            double x = page.MeasureWidth("零一二三") + 2;   // 落到第 5 个字（下标 4）

            Assert.True(page.TryHitText(new Point(2, 10), out int first));
            Assert.Equal(0, first);

            Assert.True(page.TryHitText(new Point(x, 10), out int fifth));
            Assert.Equal(4, fifth);
        });
    }

    [Fact]
    public void 第二行的下标接着第一行算()
    {
        OnSta(() =>
        {
            var page = CreatePage();

            // 第一行高 27，段间距 0：第二行从 y=27 开始
            Assert.True(page.TryHitText(new Point(1, 27 + 10), out int index));
            Assert.Equal(6, index);
        });
    }

    [Fact]
    public void 正文之外不产生选中()
    {
        OnSta(() =>
        {
            var page = CreatePage();

            Assert.False(page.TryHitText(new Point(2, 27 * 2 + 10), out _));   // 行数之外
            Assert.False(page.TryHitText(new Point(2, -4), out _));            // 页外
        });
    }

    [Fact]
    public void 选中区给出文本与命中范围()
    {
        OnSta(() =>
        {
            var page = CreatePage();

            page.SetSelection(2, 3);

            Assert.True(page.HasSelection);
            Assert.Equal("二三四", page.SelectedText);
            Assert.True(page.IsInSelection(2));
            Assert.True(page.IsInSelection(4));
            Assert.False(page.IsInSelection(5));

            page.ClearSelection();

            Assert.False(page.HasSelection);
            Assert.Equal(string.Empty, page.SelectedText);
        });
    }
}
