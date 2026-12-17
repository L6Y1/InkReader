using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace InkReader.Speech.Doubao;

/// <summary>一次签名产出的请求头取值。</summary>
internal sealed record VolcSignature(string Authorization, string XDate, string XContentSha256);

/// <summary>
/// 火山引擎 OpenAPI HMAC-SHA256 V4 签名：CanonicalRequest → StringToSign → 派生密钥 → Signature。
/// 独立成类，便于用官方文档的固定向量回归。时间戳由参数传入，签名结果与系统时钟无关。
/// </summary>
internal static class VolcOpenApiSigner
{
    public const string Algorithm = "HMAC-SHA256";
    private const string Terminator = "request";

    /// <summary>生产请求签入的请求头（与 ListSpeakers 文档样例一致）。</summary>
    private static readonly string[] DefaultSignedHeaders = ["host", "x-content-sha256", "x-date"];

    public static VolcSignature Sign(
        string accessKey,
        string secretKey,
        string host,
        string service,
        string region,
        string method,
        string canonicalUri,
        string payload,
        IReadOnlyDictionary<string, string>? query,
        DateTimeOffset timestamp)
        => Sign(accessKey, secretKey, host, service, region, method, canonicalUri, payload, query, timestamp, DefaultSignedHeaders);

    /// <summary>可指定签入头集合的重载：用于按官方文档向量回归算法（如 billing 样例只签 host;x-date）。</summary>
    internal static VolcSignature Sign(
        string accessKey,
        string secretKey,
        string host,
        string service,
        string region,
        string method,
        string canonicalUri,
        string payload,
        IReadOnlyDictionary<string, string>? query,
        DateTimeOffset timestamp,
        IReadOnlyList<string> signedHeaders)
    {
        DateTime utc = timestamp.UtcDateTime;
        string xDate = utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        string date = utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string contentSha256 = Sha256Hex(payload);

        var headerValues = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = host,
            ["x-date"] = xDate,
            ["x-content-sha256"] = contentSha256,
        };
        string[] headers = signedHeaders
            .Select(h => h.Trim().ToLowerInvariant())
            .Where(h => h.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(h => h, StringComparer.Ordinal)
            .ToArray();

        var canonicalHeaders = new StringBuilder();
        foreach (string header in headers)
        {
            headerValues.TryGetValue(header, out string? value);
            canonicalHeaders.Append(header).Append(':').Append((value ?? string.Empty).Trim()).Append('\n');
        }

        // CanonicalHeaders 自带结尾换行，再拼一个分隔换行 → 规范里最后一条头与 SignedHeaders 之间的空行
        string signedHeaderNames = string.Join(';', headers);
        string canonicalRequest = string.Join('\n',
            method.ToUpperInvariant(),
            canonicalUri,
            BuildQueryString(query),
            canonicalHeaders.ToString(),
            signedHeaderNames,
            contentSha256);

        string credentialScope = $"{date}/{region}/{service}/{Terminator}";
        string stringToSign = string.Join('\n',
            Algorithm,
            xDate,
            credentialScope,
            Sha256Hex(canonicalRequest));

        byte[] kDate = HmacSha256(Encoding.UTF8.GetBytes(secretKey), date);
        byte[] kRegion = HmacSha256(kDate, region);
        byte[] kService = HmacSha256(kRegion, service);
        byte[] kSigning = HmacSha256(kService, Terminator);
        string signature = Convert.ToHexStringLower(HmacSha256(kSigning, stringToSign));

        string authorization =
            $"{Algorithm} Credential={accessKey}/{credentialScope}, SignedHeaders={signedHeaderNames}, Signature={signature}";
        return new VolcSignature(authorization, xDate, contentSha256);
    }

    /// <summary>按参数名 ASCII 排序并做 RFC 3986 编码，生成规范查询串（同时用于实际请求 URL）。</summary>
    internal static string BuildQueryString(IReadOnlyDictionary<string, string>? query)
    {
        if (query is null || query.Count == 0) return string.Empty;
        return string.Join('&', query
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{PercentEncode(pair.Key)}={PercentEncode(pair.Value)}"));
    }

    internal static string PercentEncode(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (byte b in Encoding.UTF8.GetBytes(value))
        {
            char c = (char)b;
            if (IsUnreserved(c)) builder.Append(c);
            else builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return builder.ToString();
    }

    private static bool IsUnreserved(char c)
        => c is >= 'A' and <= 'Z'
           || c is >= 'a' and <= 'z'
           || c is >= '0' and <= '9'
           || c is '-' or '_' or '.' or '~';

    private static string Sha256Hex(string text)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static byte[] HmacSha256(byte[] key, string text)
        => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text));
}
