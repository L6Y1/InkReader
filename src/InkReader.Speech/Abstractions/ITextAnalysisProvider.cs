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
        "少年" or "青少年" or "少年/少女" or "少女" or "teen" or "Teen" => AgeGroup.Teen,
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
/// 台词情感类别（规范「对白情感分析与合成参数」）：平台无关的枚举，
/// 具体云端取值（如腾讯云 <c>EmotionCategory</c>）由各平台实现自行映射。
/// <see cref="Unspecified"/> 与 <see cref="Neutral"/> 都表示不带情感参数。
/// </summary>
public enum SpeechEmotion
{
    Unspecified,
    Neutral,
    Happy,
    Sad,
    Angry,
    Fear,
    Disgusted,
    Surprised,
    Peaceful,
    Excited,
    Coquettish,
    Tsundere,
}

/// <summary>情感标签、解析与强度换算：模型输出中文类别与「轻 / 中 / 强」，这里集中翻译一处。</summary>
public static class Emotions
{
    public const int DefaultIntensity = 100;
    public const int MinIntensity = 50;
    public const int MaxIntensity = 200;

    /// <summary>模型输出的中文类别（也接受英文云端别名与常见同义词）。</summary>
    public static SpeechEmotion Parse(string? text) => text?.Trim() switch
    {
        "高兴" or "开心" or "快乐" or "happy" or "Happy" => SpeechEmotion.Happy,
        "悲伤" or "难过" or "伤心" or "sad" or "Sad" => SpeechEmotion.Sad,
        "生气" or "愤怒" or "angry" or "Angry" => SpeechEmotion.Angry,
        "恐惧" or "害怕" or "惊恐" or "fear" or "Fear" => SpeechEmotion.Fear,
        "厌恶" or "反感" or "disgusted" or "Disgusted" => SpeechEmotion.Disgusted,
        "惊讶" or "震惊" or "吃惊" or "amaze" or "surprised" or "Surprised" => SpeechEmotion.Surprised,
        "平静" or "peaceful" or "Peaceful" or "calm" => SpeechEmotion.Peaceful,
        "兴奋" or "激动" or "exciting" or "Excited" => SpeechEmotion.Excited,
        "撒娇" or "sajiao" or "Coquettish" => SpeechEmotion.Coquettish,
        "傲娇" or "aojiao" or "Tsundere" => SpeechEmotion.Tsundere,
        "中性" or "平淡" or "neutral" or "Neutral" => SpeechEmotion.Neutral,
        _ => SpeechEmotion.Unspecified,
    };

    /// <summary>提示词与诊断里用的中文标签；未标注返回空串。</summary>
    public static string Label(SpeechEmotion emotion) => emotion switch
    {
        SpeechEmotion.Neutral => "中性",
        SpeechEmotion.Happy => "高兴",
        SpeechEmotion.Sad => "悲伤",
        SpeechEmotion.Angry => "生气",
        SpeechEmotion.Fear => "恐惧",
        SpeechEmotion.Disgusted => "厌恶",
        SpeechEmotion.Surprised => "惊讶",
        SpeechEmotion.Peaceful => "平静",
        SpeechEmotion.Excited => "兴奋",
        SpeechEmotion.Coquettish => "撒娇",
        SpeechEmotion.Tsundere => "傲娇",
        _ => string.Empty,
    };

    /// <summary>合成时是否需要带情感参数：旁白与未标注（含中性）不带。</summary>
    public static bool IsExpressive(SpeechEmotion emotion)
        => emotion is not (SpeechEmotion.Unspecified or SpeechEmotion.Neutral);

    /// <summary>
    /// 模型输出的强度档位：轻 60 / 中 100 / 强 150；也接受数字字符串（夹到云端区间）。
    /// 缺失或无法识别按 100。
    /// </summary>
    public static int ParseIntensity(string? text)
    {
        string value = (text ?? string.Empty).Trim();
        if (value.Length == 0) return DefaultIntensity;
        if (int.TryParse(value, out int numeric))
            return ClampIntensity(numeric);
        return value switch
        {
            "轻" or "轻度" or "轻微" or "弱" or "light" or "Light" => 60,
            "强" or "强烈" or "重" or "strong" or "Strong" => 150,
            "中" or "中等" or "正常" or "medium" or "Medium" => DefaultIntensity,
            _ => DefaultIntensity,
        };
    }

    /// <summary>夹到云端允许的 [50, 200]；非正数回落默认 100。</summary>
    public static int ClampIntensity(int intensity)
        => intensity <= 0 ? DefaultIntensity : Math.Clamp(intensity, MinIntensity, MaxIntensity);
}

/// <summary>
/// 一段原文。<see cref="Speaker"/> 为 <see cref="SpeechScript.NarratorSpeaker"/> 时表示旁白。
/// <see cref="ChapterOffset"/> 是这段文字在章节正文中的起始位置，用于朗读时跟随翻页。
/// <see cref="Emotion"/> / <see cref="EmotionIntensity"/> 只对角色对白有意义，旁白保持未标注。
/// </summary>
public sealed record SpeechSegment(
    string Speaker,
    string Text,
    int ChapterOffset = -1,
    SpeechEmotion Emotion = SpeechEmotion.Unspecified,
    int EmotionIntensity = Emotions.DefaultIntensity);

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
