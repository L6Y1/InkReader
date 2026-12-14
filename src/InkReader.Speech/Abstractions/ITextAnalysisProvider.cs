namespace InkReader.Speech;

/// <summary>角色的性别提示，用来给没有显式指定音色的角色挑默认音色。</summary>
public enum RoleGender
{
    Unknown,
    Male,
    Female,
}

/// <summary>
/// 年龄段：角色用它表达「听起来多大」，音色目录用它标注「适合演多大」。
/// 两边共用一个枚举，挑音色时才能直接比距离。
/// </summary>
public enum AgeGroup
{
    Unspecified,
    Child,
    Teen,
    Young,
    Middle,
    Senior,
}

/// <summary>年龄段的中文标签与解析。模型按「儿童 / 少年 / 青年 / 中年 / 老年」表达，这里集中翻译一处。</summary>
public static class AgeGroups
{
    public static AgeGroup Parse(string? text) => text?.Trim() switch
    {
        "儿童" or "童" or "孩子" or "孩童" or "child" or "Child" => AgeGroup.Child,
        "少年" or "青少年" or "teen" or "Teen" => AgeGroup.Teen,
        "青年" or "青年成年" or "成年" or "young" or "Young" => AgeGroup.Young,
        "中年" or "middle" or "Middle" => AgeGroup.Middle,
        "老年" or "老人" or "老者" or "senior" or "Senior" or "Elderly" => AgeGroup.Senior,
        _ => AgeGroup.Unspecified,
    };

    /// <summary>界面与提示里用的中文标签；未知返回空串。</summary>
    public static string Label(AgeGroup age) => age switch
    {
        AgeGroup.Child => "儿童",
        AgeGroup.Teen => "少年",
        AgeGroup.Young => "青年",
        AgeGroup.Middle => "中年",
        AgeGroup.Senior => "老年",
        _ => string.Empty,
    };

    /// <summary>从小到大排的序号，用于算年龄距离；未知按青年算，避免把没写年龄的角色配成童声或老年。</summary>
    public static int Rank(AgeGroup age) => age switch
    {
        AgeGroup.Child => 1,
        AgeGroup.Teen => 2,
        AgeGroup.Young => 3,
        AgeGroup.Middle => 4,
        AgeGroup.Senior => 5,
        _ => 3,
    };
}

/// <summary>分析出来的角色。</summary>
public sealed record SpeechRole(string Name, RoleGender Gender, AgeGroup Age = AgeGroup.Unspecified);

/// <summary>
/// 一段原文。<see cref="Speaker"/> 为 <see cref="SpeechScript.NarratorSpeaker"/> 时表示旁白。
/// <see cref="ChapterOffset"/> 是这段文字在章节正文中的起始位置，用于朗读时跟随翻页。
/// </summary>
public sealed record SpeechSegment(string Speaker, string Text, int ChapterOffset = -1);

/// <summary>一章的朗读脚本：角色表 + 按顺序排列的段。</summary>
public sealed record SpeechScript(IReadOnlyList<SpeechRole> Roles, IReadOnlyList<SpeechSegment> Segments)
{
    /// <summary>旁白的固定说话人名。</summary>
    public const string NarratorSpeaker = "旁白";

    public static SpeechScript NarrateOnly(string text) => new(
        [],
        text.Length == 0 ? [] : [new SpeechSegment(NarratorSpeaker, text, 0)]);
}

/// <summary>一次文本分析请求。<paramref name="KnownRoles"/> 是本书已经出现过的角色名，帮助模型保持同名。</summary>
public sealed record AnalysisRequest(string Text, IReadOnlyList<string> KnownRoles);

/// <summary>
/// 文本分析平台：分辨旁白与角色。与语音合成分开抽象，换模型不影响合成，换合成平台也不影响分析。
/// </summary>
public interface ITextAnalysisProvider
{
    /// <summary>稳定标识（含模型名），参与分析缓存键。</summary>
    string Id { get; }

    string DisplayName { get; }

    Task<SpeechScript> AnalyzeAsync(AnalysisRequest request, CancellationToken ct = default);
}
