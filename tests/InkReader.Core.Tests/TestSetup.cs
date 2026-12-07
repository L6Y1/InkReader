using System.Runtime.CompilerServices;
using System.Text;

namespace InkReader.Core.Tests;

internal static class TestSetup
{
    [ModuleInitializer]
    internal static void Register()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }
}

/// <summary>临时文件助手：写样张 → 测试 → 自动删除。</summary>
internal sealed class TempFile : IDisposable
{
    public string Path { get; }

    public TempFile()
    {
        Path = System.IO.Path.GetTempFileName();
    }

    public string WriteAllText(string text, Encoding enc)
    {
        File.WriteAllText(Path, text, enc);
        return Path;
    }

    public void Dispose()
    {
        try { File.Delete(Path); } catch { /* 忽略清理失败 */ }
    }
}
