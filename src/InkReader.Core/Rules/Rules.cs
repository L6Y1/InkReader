using System.Text.RegularExpressions;

namespace InkReader.Core.Rules;

/// <summary>规则归属：内置、本书学习（仅替换净化）或用户自建。</summary>
public enum RuleOrigin
{
    Builtin,
    Learned,
    Custom,
}

/// <summary>规则适用范围：全局规则（全部书籍）还是本书规则（仅当前书）。规则对象本身不保存范围，由所在配置决定。</summary>
public enum RuleScope
{
    Global,
    Book,
}

/// <summary>规则编辑界面测试区状态行的语义色。</summary>
public enum RuleTestState
{
    Info,
    Ok,
    Error,
}

/// <summary>
/// 两个规则库共用的正则安全口径：编译选项、单次匹配超时、整行锚定与统一错误文案。
/// 替换净化与目录规则都通过这里编译正则，避免两处超时 / 选项不一致。
/// </summary>
public static class RegexSafety
{
    /// <summary>单次正则匹配的时限（防止灾难性回溯卡住阅读）。</summary>
    public static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(200);

    public const RegexOptions Options = RegexOptions.CultureInvariant;

    /// <summary>把一条「描述整行」的正则包成整行锚定：引擎自动加 \A(?:…)\z，用户写不写 ^ $ 都可以。</summary>
    public static string WrapWholeLine(string pattern) => $@"\A(?:{pattern})\z";

    /// <summary>编译普通（行内 / 逐行）正则。失败时返回 false 并给出「正则表达式无效：…」文案。</summary>
    public static bool TryCompile(string? pattern, out Regex? regex, out string? error)
    {
        regex = null;
        error = null;
        if (string.IsNullOrEmpty(pattern))
        {
            error = "请填写匹配正则";
            return false;
        }
        try
        {
            regex = new Regex(pattern, Options, MatchTimeout);
            return true;
        }
        catch (ArgumentException ex)
        {
            error = "正则表达式无效：" + ex.Message;
            return false;
        }
    }

    /// <summary>编译整行锚定正则（目录规则使用）。失败时返回 false 并给出错误文案。</summary>
    public static bool TryCompileWholeLine(string? pattern, out Regex? regex, out string? error)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            regex = null;
            error = "请填写匹配正则";
            return false;
        }
        return TryCompile(WrapWholeLine(pattern), out regex, out error);
    }
}
