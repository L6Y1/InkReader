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

    // ---- 作者话折叠条（规范 §3.15 D：轻点切换不进入选择，热区至少 32 高） ----

    /// <summary>正文一行 + 折叠条 + 正文一行。行高 = 18 × 1.5 = 27，折叠条高由分页器同口径给出。</summary>
    private static PageView CreatePageWithNote(bool expanded = false)
    {
        VisualLine[] lines = expanded
            ?
            [
                new VisualLine("▾ 作者话 · 6 字 · 点按收起", -1, 0, Kind: VisualLineKind.NoteHeader, Note: 0),
                new VisualLine("PS：作者话", 0, 0, ParagraphEnd: true, Kind: VisualLineKind.NoteBody, Note: 0),
                new VisualLine("六七八九", 7, 0),
            ]
            :
            [
                new VisualLine("零一二三四五", 0, 0, ParagraphEnd: true),
                new VisualLine("▸ 作者话 · 6 字 · 点按展开", -1, 0, ParagraphEnd: true, Kind: VisualLineKind.NoteBar, Note: 0),
                new VisualLine("六七八九", 7, 0),
            ];
        var page = new PageView
        {
            FontSize = 18,
            LineSpacing = 1.5,
            ParagraphIndentMode = ParagraphIndentMode.Source,
            ParagraphGapEms = 0,
            LetterSpacingEms = 0,
            PagePadding = new Thickness(0, 0, 100, 0),
            MaxContentEms = 72,
            PageText = "零一二三四五PS：作者话六七八九",
            PageLines = lines,
        };
        page.Measure(new Size(400, 300));
        page.Arrange(new Rect(0, 0, 400, 300));
        page.UpdateLayout();
        return page;
    }

    [Fact]
    public void 折叠条可点按命中作者话_但不能被选作文本()
    {
        OnSta(() =>
        {
            var page = CreatePageWithNote(expanded: false);
            double lineHeight = 18 * 1.5;
            double barMidY = lineHeight + WpfTextPager.NoteBarHeightFor(lineHeight) / 2;

            Assert.True(page.TryHitNote(new Point(2, barMidY), out int note));
            Assert.Equal(0, note);
            Assert.False(page.TryHitText(new Point(2, barMidY), out _));

            // 正文行：不命中折叠条，仍可选中
            Assert.False(page.TryHitNote(new Point(2, 10), out _));
            Assert.True(page.TryHitText(new Point(2, 10), out _));
            // 折叠条之后的正文行仍可选中
            double afterBarY = lineHeight + WpfTextPager.NoteBarHeightFor(lineHeight) + 10;
            Assert.True(page.TryHitText(new Point(2, afterBarY), out int after));
            Assert.Equal(7, after);

            // 热区只在版心横向范围内
            Assert.False(page.TryHitNote(new Point(390, barMidY), out _));
            // 折叠条之外的正文区域不触发切换
            Assert.False(page.TryHitNote(new Point(2, afterBarY), out _));
        });
    }

    [Fact]
    public void 展开态_标题条可点按切换_作者话正文可选可读()
    {
        OnSta(() =>
        {
            var page = CreatePageWithNote(expanded: true);
            double lineHeight = 18 * 1.5;
            double headerMidY = WpfTextPager.NoteBarHeightFor(lineHeight) / 2;
            double bodyY = WpfTextPager.NoteBarHeightFor(lineHeight) + WpfTextPager.NoteBodyLineHeightFor(lineHeight) / 2;

            // 标题条：命中切换，不进入选择
            Assert.True(page.TryHitNote(new Point(2, headerMidY), out int note));
            Assert.Equal(0, note);
            Assert.False(page.TryHitText(new Point(2, headerMidY), out _));

            // 作者话正文：可选（小字号、按页内下标给出源位置），不触发切换
            Assert.True(page.TryHitText(new Point(2, bodyY), out int body));
            Assert.Equal(0, body);
            Assert.False(page.TryHitNote(new Point(2, bodyY), out _));
        });
    }
}
