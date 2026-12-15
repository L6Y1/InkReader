namespace InkReader.Speech;

/// <summary>朗读失败的类别。界面据此选提示文案，不解析厂商错误码字符串。</summary>
public enum SpeechErrorKind
{
    /// <summary>没有配置密钥或地址。</summary>
    NotConfigured,

    /// <summary>密钥无效、签名不通过。</summary>
    Auth,

    /// <summary>余额不足、未开通服务。</summary>
    Quota,

    /// <summary>超出调用频率或并发限制。</summary>
    RateLimited,

    /// <summary>断网、超时、DNS 失败。</summary>
    Network,

    /// <summary>文本超过单次请求上限。</summary>
    TextTooLong,

    /// <summary>请求参数不合法。</summary>
    BadRequest,

    /// <summary>服务端错误。</summary>
    Server,

    /// <summary>文本分析失败（AI 返回不可用）。</summary>
    Analysis,
}

/// <summary>
/// 朗读链路的异常。<see cref="Exception.Message"/> 是可以直接展示给用户的中文文案，
/// 原始错误码放在 <see cref="Detail"/> 里，只用于崩溃日志。
/// </summary>
public sealed class SpeechException : Exception
{
    public SpeechException(SpeechErrorKind kind, string message, string? detail = null, Exception? inner = null)
        : base(message, inner)
    {
        Kind = kind;
        Detail = detail;
    }

    public SpeechErrorKind Kind { get; }

    /// <summary>厂商原始错误码或响应片段（不含密钥）。</summary>
    public string? Detail { get; }

    /// <summary>提示条上的「打开设置」按钮：配置类与额度类错误都可以直接去设置里改（换档位）。</summary>
    public bool CanOpenSettings => Kind is SpeechErrorKind.NotConfigured or SpeechErrorKind.Auth or SpeechErrorKind.Quota;

    /// <summary>提示条上的重试按钮：断网、限流与服务端错误值得重试；额度类在续购或换档后也允许重试。</summary>
    public bool CanRetry => Kind is SpeechErrorKind.Network or SpeechErrorKind.RateLimited or SpeechErrorKind.Server or SpeechErrorKind.Quota;
}
