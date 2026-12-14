using System.Security.Cryptography;
using System.Text;

namespace InkReader.App.Services.Speech;

/// <summary>
/// 密钥的落盘保护：DPAPI 按当前 Windows 用户加密，旁人拷走数据库也解不开。
/// 解出来的明文只在内存里，界面只显示末 4 位。
/// </summary>
public sealed class SecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("InkReader.Speech.v1");

    /// <summary>加密并转成 base64；空字符串按「没有」处理。</summary>
    public string? Protect(string? plain)
    {
        if (string.IsNullOrEmpty(plain)) return null;
        try
        {
            byte[] cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(cipher);
        }
        catch (CryptographicException)
        {
            return null;   // 用户配置目录异常时不阻塞启动，按未配置处理
        }
    }

    /// <summary>还原明文；解不开（换了 Windows 用户、密文损坏）返回 null。</summary>
    public string? Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return null;
        try
        {
            byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(stored), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }

    /// <summary>界面上的掩码文字：<c>已保存 · ****8f21</c>。未保存返回 null。</summary>
    public string? Describe(string? stored)
    {
        string? plain = Unprotect(stored);
        if (string.IsNullOrEmpty(plain)) return null;
        string tail = plain.Length <= 4 ? plain : plain[^4..];
        return $"已保存 · ****{tail}";
    }
}
