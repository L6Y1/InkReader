namespace InkReader.Speech;

/// <summary>
/// 一条待合成的朗读单位：一句原文 + 已解析好的音色 + 所属对白段的情感（旁白为未标注）。
/// </summary>
public sealed record SpokenLine(
    int Index,
    string Speaker,
    string VoiceId,
    string Text,
    int ChapterOffset,
    SpeechEmotion Emotion = SpeechEmotion.Unspecified,
    int EmotionIntensity = Emotions.DefaultIntensity)
{
    /// <summary>
    /// 这段文字在章节中的结束位置（右开）；<see cref="ChapterOffset"/> 未知时为 -1。
    /// 由调用方把脚本偏移映射回原文坐标时写入 <see cref="ChapterEndOffset"/>（含被删除 / 折叠的原文区间），
    /// 未写入时退回「起点 + 文本长度」。
    /// </summary>
    public int EndOffset => ChapterOffset < 0
        ? -1
        : ChapterEndOffset > ChapterOffset ? ChapterEndOffset : ChapterOffset + Text.Length;

    /// <summary>映射回原文坐标后的结束位置；-1 表示未映射。</summary>
    public int ChapterEndOffset { get; init; } = -1;
}

/// <summary>角色列表里的一项（朗读页签与设置里的默认音色都用它）。</summary>
public sealed record RoleVoice(string Speaker, RoleGender Gender, string VoiceId)
{
    public bool IsNarrator => Speaker == SpeechScript.NarratorSpeaker;
}
