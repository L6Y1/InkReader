using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace InkReader.Speech.Tencent;

/// <summary>腾讯云 API 3.0 签名（TC3-HMAC-SHA256）。独立成类，便于用固定输入回归。</summary>
internal static class TencentTc3Signer
{
    /// <summary>返回可直接放进 Authorization 头的完整取值。</summary>
    public static string Authorization(
        string secretId,
        string secretKey,
        string host,
        string service,
        string action,
        string payload,
        long timestamp,
        string contentType)
    {
        long date = timestamp;
        string dateText = DateTimeOffset.FromUnixTimeSeconds(date).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        string canonicalRequest = string.Join('\n',
            "POST",
            "/",
            string.Empty,
            $"content-type:{contentType}",
            $"host:{host}",
            string.Empty,
            "content-type;host",
            Sha256Hex(payload));

        string credentialScope = $"{dateText}/{service}/tc3_request";
        string stringToSign = string.Join('\n',
            "TC3-HMAC-SHA256",
            timestamp.ToString(CultureInfo.InvariantCulture),
            credentialScope,
            Sha256Hex(canonicalRequest));

        byte[] secretDate = HmacSha256(Encoding.UTF8.GetBytes("TC3" + secretKey), dateText);
        byte[] secretService = HmacSha256(secretDate, service);
        byte[] secretSigning = HmacSha256(secretService, "tc3_request");
        string signature = Convert.ToHexStringLower(HmacSha256(secretSigning, stringToSign));

        return $"TC3-HMAC-SHA256 Credential={secretId}/{credentialScope}, " +
               $"SignedHeaders=content-type;host, Signature={signature}";
    }

    private static string Sha256Hex(string text)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static byte[] HmacSha256(byte[] key, string text)
        => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text));
}
