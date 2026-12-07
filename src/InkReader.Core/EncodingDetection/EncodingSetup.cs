using System.Runtime.CompilerServices;
using System.Text;

namespace InkReader.Core.EncodingDetection;

/// <summary>注册 GB18030 / GBK 等扩展编码提供程序（程序集加载时自动执行）。</summary>
public static class EncodingSetup
{
    private static bool _registered;

#pragma warning disable CA2255 // 库需要在加载时确保 GB 系编码可用，属于合理的高级用法
    [ModuleInitializer]
    internal static void RegisterModule() => EnsureRegistered();
#pragma warning restore CA2255

    /// <summary>确保 CodePagesEncodingProvider 已注册（幂等，可安全重复调用）。</summary>
    public static void EnsureRegistered()
    {
        if (!_registered)
        {
            System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            _registered = true;
        }
    }
}
