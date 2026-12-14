namespace InkReader.Speech;

/// <summary>角色的性别提示，用来给没有显式指定音色的角色挑默认音色。</summary>
public enum RoleGender
{
    Unknown,
    Male,
    Female,
}

/// <summary>分析出来的角色。</summary>
public sealed record SpeechRole(string Name, RoleGender Gender, string? AgeGroup = null);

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
