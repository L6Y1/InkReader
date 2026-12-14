using System.Runtime.InteropServices;

namespace InkReader.App.Tests;

/// <summary>
/// 剪贴板与依赖打包：输入框的粘贴（Ctrl+V、右键粘贴）走 WPF 的 Clipboard，
/// 一旦输出目录里混进框架程序集的私有副本，粘贴就会抛异常。
/// 2026-12-14 粘贴腾讯云密钥时崩溃，原因是 Microsoft.Windows.Compatibility 元包
/// 带入的 System.Drawing.Common 附了一份 System.Private.Windows.Core.dll。
/// </summary>
public sealed class ClipboardTests
{
    [Fact]
    public void 输出目录不包含框架程序集的私有副本()
    {
        string dir = Path.GetDirectoryName(typeof(InkReader.App.App).Assembly.Location)!;
        string[] forbidden = ["System.Private.Windows.Core.dll", "System.Private.Windows.GdiPlus.dll"];

        var found = forbidden.Where(f => File.Exists(Path.Combine(dir, f))).ToList();

        Assert.True(found.Count == 0,
            "输出目录出现了框架程序集的私有副本：" + string.Join("、", found) +
            "。它们会盖掉 WPF 自带的同名程序集，导致剪贴板操作抛 FileNotFoundException。"
            + "检查是否又引用了 Microsoft.Windows.Compatibility 这类元包。");
    }

    [Fact]
    public void 可以写入并读回剪贴板文本()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                string? original = TryGetText();
                try
                {
                    Retry(() => System.Windows.Clipboard.SetText("inkreader-clipboard-test"));
                    Assert.Equal("inkreader-clipboard-test", System.Windows.Clipboard.GetText());
                    System.Windows.Clipboard.GetDataObject();
                }
                finally
                {
                    if (original is not null) Retry(() => System.Windows.Clipboard.SetText(original));
                }
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(error);
    }

    /// <summary>剪贴板可能被别的程序短暂占用，COM 调用会失败；重试几次即可。</summary>
    private static void Retry(Action action)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (COMException) when (attempt < 10)
            {
                Thread.Sleep(30);
            }
        }
    }

    private static string? TryGetText()
    {
        try
        {
            return System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null;
        }
        catch (COMException)
        {
            return null;
        }
    }
}
